using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;

namespace ModAtlas.Services;

/// <summary>
/// 二级全自动封面生成队列 + Glamourer 一键整套试穿状态机：
/// 备份状态 → 隐藏 UI → Penumbra 启用 → Glamourer 穿整套原装 → 等待重绘 → 自动截屏落盘 → 断点续拍/自动还原。
/// Stage 3：支持按分类（部位）连拍；武器按职业分组自动切职业 → 拔刀 → 抓拍 → 结束后切回初始职业；发型仅拍当前种族可戴的；可选自动隐藏/恢复 HUD。
/// </summary>
public sealed class AutoCaptureService : IDisposable
{
    private enum Phase
    {
        Idle,
        ApplyNextMod,
        WaitBeforeEquip,
        EquipForCapture,
        WaitRedraw,
        WaitAfterJobSwitch,
        TriggerDrawWeapon,
        WaitWeaponDrawn,
        CaptureFrame,
        FinishAndRestore
    }

    /// <summary>一个待拍条目：SwitchJobId != 0 表示拍摄前需要先切到该职业。</summary>
    private readonly record struct CaptureWork(ModEntry Mod, uint SwitchJobId);

    private readonly Configuration _config;
    private readonly IModSourceAdapter _modSource;
    private readonly IAppearanceAdapter _appearance;
    private readonly ModIndexService _indexService;
    private readonly PreviewCacheService _previewCache;
    private readonly IPluginLog _log;
    private readonly Action _saveConfig;
    private readonly GearsetSwitcherService _gearset;
    private readonly IObjectTable _objectTable;

    private static readonly Regex HairSlotRegex = new(@"发型 #(\d+)", RegexOptions.Compiled);

    private readonly record struct AppearanceApplyResult(int Equipped, int HairTargetId, bool HairApplied);

    private Phase _phase = Phase.Idle;
    private readonly Queue<CaptureWork> _queue = new();
    private ModEntry? _currentMod;
    private bool _currentPrevEnabled;
    private int _currentPrevPriority;
    private string? _savedGlamourerBase64;
    private DateTime _waitUntilUtc;
    private bool _cancelRequested;
    private bool _isSingleCapture;
    private bool _singleCaptureAlreadyWearing;

    // —— Stage 3：按分类拍图 + 武器切职业 + 拔刀 + HUD ——
    /// <summary>本次连拍的目标分类（null = 整套/全身，兼容旧的「批量拍封面」入口）。</summary>
    private WardrobeApplyScope? _batchScope;
    private string _batchSlotTag = PreviewCacheService.FullSlotTag;
    private uint _currentTargetJobId;
    private uint _initialJobId;
    private bool _jobSwitchAttempted;
    private DateTime _jobSwitchDeadlineUtc;
    private DateTime _afterJobSwitchAtUtc;
    private bool _restoreJobAttempted;
    private DateTime _restoreJobDeadlineUtc;
    private int _weaponDrawAttempts;
    private int _skippedCount;
    private string? _tempBaseBodyDir;
    private bool _tempBaseBodyPrevEnabled;
    private int _tempBaseBodyPrevPriority;

    // 拍图结束后的延迟还原回调（防止 Penumbra Redraw 后被 Glamourer AutoDesigns 覆盖）
    private string? _pendingRestoreGlamourer;
    private DateTime _pendingRestoreAtUtc;

    public bool IsRunning => _phase != Phase.Idle;
    public bool HideUiForCapture => _phase == Phase.WaitRedraw || _phase == Phase.TriggerDrawWeapon || _phase == Phase.WaitWeaponDrawn || _phase == Phase.CaptureFrame;
    /// <summary>是否处于正在抓帧瞬间（悬浮迷你进度条须在此时刻自动避让隐藏）。</summary>
    public bool IsCapturingFrame => _phase == Phase.CaptureFrame;
    public string CurrentModDisplayName => _currentMod?.DisplayName ?? string.Empty;
    public DateTime BatchStartedAtUtc { get; private set; }
    public int CompletedCount { get; private set; }
    public int TotalCount { get; private set; }
    public string StatusText { get; private set; } = "空闲";

    /// <summary>根据已完成平均耗时估算剩余秒数（仅批量连拍且 TotalCount > 1 时提供）。</summary>
    public double? EstimatedRemainingSeconds
    {
        get
        {
            if (!IsRunning || _isSingleCapture || TotalCount <= 1) return null;
            int remaining = Math.Max(0, TotalCount - CompletedCount);
            if (remaining == 0) return 0;
            double perItemSec;
            if (CompletedCount > 0 && BatchStartedAtUtc != default)
            {
                double elapsed = (DateTime.UtcNow - BatchStartedAtUtc).TotalSeconds;
                perItemSec = Math.Clamp(elapsed / CompletedCount, 0.6, 30.0);
            }
            else
            {
                perItemSec = Math.Clamp((_config.CaptureRedrawDelayMs + 700) / 1000.0, 1.0, 15.0);
            }
            return remaining * perItemSec;
        }
    }

    public AutoCaptureService(
        Configuration config,
        IModSourceAdapter modSource,
        IAppearanceAdapter appearance,
        ModIndexService indexService,
        PreviewCacheService previewCache,
        IPluginLog log,
        Action saveConfig,
        GearsetSwitcherService gearset,
        IObjectTable objectTable)
    {
        _config = config;
        _modSource = modSource;
        _appearance = appearance;
        _indexService = indexService;
        _previewCache = previewCache;
        _log = log;
        _saveConfig = saveConfig;
        _gearset = gearset;
        _objectTable = objectTable;
    }

    /// <summary>
    /// 通过 Glamourer 应用拍图外观：穿戴全部原版装备，并切换到该 Mod 替换的发型（取第一个发型编号）。
    /// </summary>
    private AppearanceApplyResult ApplyModAppearance(ModEntry mod)
    {
        if (!_appearance.IsAvailable) return default;

        int equipped = 0;
        foreach (var item in mod.VanillaItems)
        {
            if (_appearance.EquipItemOnPlayer(item.ItemId, item.EquipSlotCategory))
                equipped++;
        }

        int hairTargetId = ResolveHairTargetId(mod);
        bool hairApplied = hairTargetId > 0 && _appearance.SetHairStyleOnPlayer(hairTargetId);
        return new AppearanceApplyResult(equipped, hairTargetId, hairApplied);
    }

    /// <summary>
    /// 优先取 HairIds[0]；旧缓存或手工构造的条目缺少 HairIds 时，从 Slots 的 "发型 #123" 回退解析。
    /// </summary>
    private static int ResolveHairTargetId(ModEntry mod)
    {
        if (mod.HairIds is { Count: > 0 })
            return mod.HairIds[0];
        if (mod.Slots == null) return 0;

        foreach (var slot in mod.Slots)
        {
            var match = HairSlotRegex.Match(slot ?? string.Empty);
            if (match.Success && int.TryParse(match.Groups[1].Value, out var hairId))
                return hairId;
        }
        return 0;
    }

    /// <summary>取消拍图收尾残留的延迟还原回调，不影响当前正在运行的拍图队列。</summary>
    public void CancelPendingAppearanceCallbacks()
    {
        _pendingRestoreGlamourer = null;
        _pendingRestoreAtUtc = default;
    }

    // ==================== Stage 3：分类拍图目标筛选 ====================

    private static string SlotTagForScope(WardrobeApplyScope? scope)
        => scope.HasValue ? WardrobeSlotService.GetScopeSlotTag(scope.Value) : PreviewCacheService.FullSlotTag;

    /// <summary>发型是否适用于指定（已规范化）种族；无种族发型数据视为通用（不跳过）。</summary>
    private static bool HairSupportsRace(ModEntry mod, string normalizedRace)
    {
        if (mod.HairIdsByRace == null || mod.HairIdsByRace.Count == 0) return true;
        foreach (var kv in mod.HairIdsByRace)
        {
            if (kv.Value == null || kv.Value.Count == 0) continue;
            if (string.Equals(RaceCatalog.NormalizeRaceCode(kv.Key), normalizedRace, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 构建连拍队列（不含任何副作用）：
    /// - 普通分类：缺该部位封面的 SupportsAutoCapture Mod，SwitchJobId = 0；
    /// - 发型：额外只保留当前角色种族（RaceCatalog.GetCurrentRaceCode）能戴的；
    /// - 武器：先取当前职业可用的，其余按 WeaponJobIds 升序分组，每组取第一个拥有装备套装的职业作为切职目标，
    ///   没有可用套装的 Mod 直接跳过。
    /// </summary>
    private List<CaptureWork> BuildBatchTargets(IEnumerable<ModEntry> candidates, WardrobeApplyScope? scope)
    {
        var slotTag = SlotTagForScope(scope);
        var result = new List<CaptureWork>();

        if (scope == WardrobeApplyScope.Weapon)
        {
            uint currentJob = _gearset.CurrentJobId;
            var currentGroup = new List<CaptureWork>();
            var otherGroups = new SortedDictionary<uint, List<CaptureWork>>();
            foreach (var m in candidates)
            {
                if (m == null || !m.SupportsAutoCapture) continue;
                if (_previewCache.HasPreviewForSlot(m.DirectoryName, slotTag)) continue;

                var jobs = (m.WeaponJobIds ?? new List<uint>()).Where(j => j != 0).Distinct().OrderBy(j => j).ToList();
                bool usableByCurrent = currentJob != 0 && (jobs.Count == 0 || jobs.Contains(currentJob));
                if (usableByCurrent)
                {
                    currentGroup.Add(new CaptureWork(m, 0));
                    continue;
                }

                uint chosenJob = 0;
                foreach (var j in jobs)
                {
                    if (_gearset.HasGearsetForJob(j)) { chosenJob = j; break; }
                }
                if (chosenJob == 0) continue; // 没有任何可用套装：无法切职业拍它，安全跳过

                if (!otherGroups.TryGetValue(chosenJob, out var group))
                {
                    group = new List<CaptureWork>();
                    otherGroups[chosenJob] = group;
                }
                group.Add(new CaptureWork(m, chosenJob));
            }

            result.AddRange(currentGroup);
            foreach (var kv in otherGroups) result.AddRange(kv.Value);
            return result;
        }

        string raceCode = string.Empty;
        if (scope == WardrobeApplyScope.Hair)
        {
            try { raceCode = RaceCatalog.NormalizeRaceCode(RaceCatalog.GetCurrentRaceCode(_appearance, _objectTable)); }
            catch { raceCode = string.Empty; }
        }

        foreach (var m in candidates)
        {
            if (m == null || !m.SupportsAutoCapture) continue;
            if (scope == WardrobeApplyScope.Hair && (raceCode.Length == 0 || !HairSupportsRace(m, raceCode))) continue;
            if (_previewCache.HasPreviewForSlot(m.DirectoryName, slotTag)) continue;
            result.Add(new CaptureWork(m, 0));
        }
        return result;
    }

    /// <summary>衣橱 UI 用：当前筛选结果里、按指定分类还需要补拍多少个（与服务端 BuildBatchTargets 一致）。</summary>
    public int CountPendingBatch(IEnumerable<ModEntry> candidates, WardrobeApplyScope? scope = null)
        => BuildBatchTargets(candidates, scope).Count;

    private void EnsureHudHiddenIfConfigured()
    {
        try
        {
            if (!_config.AutoHideGameHudOnCapture) return;
            if (_gearset.IsHudHiddenByMe) return;
            _gearset.EnsureHudHidden();
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] EnsureHudHiddenIfConfigured 异常: {ex.Message}");
        }
    }

    // ==================== 单张 / 批量入口 ====================

    /// <summary>
    /// 单张自动拍封面：
    /// - 如果正在试穿当前 Mod，直接隐藏窗口抓拍并保持试穿（不脱衣服）；
    /// - 否则自动穿上该 Mod 拍完后保留试穿状态，方便调整角度重拍（随时可点「结束试穿」还原）。
    /// - scope 非空时把封面记到对应部位标签（不覆盖全身封面）；武器会先拔刀再拍；可选隐藏 HUD 并在拍完恢复。
    /// </summary>
    /// <summary>
    /// 单张封面抓拍：统一使用冲突避让优先级（不再硬编码 99999），不维护独立双轨试穿状态；
    /// 若调用方已在衣橱试穿该 Mod（alreadyWearing=true），直接隐藏界面等待 120ms 抓拍，不改动当前穿搭。
    /// </summary>
    public bool StartSingleCapture(ModEntry mod, out string feedback, WardrobeApplyScope? scope = null, bool alreadyWearing = false)
    {
        if (IsRunning)
        {
            feedback = "拍图正在运行中，请稍候。";
            return false;
        }

        if (_indexService.CurrentCollectionId == Guid.Empty)
        {
            feedback = "Penumbra 未连接，无法拍图。";
            return false;
        }

        _pendingRestoreGlamourer = null;

        _queue.Clear();
        _queue.Enqueue(new CaptureWork(mod, 0));
        CompletedCount = 0;
        TotalCount = 1;
        BatchStartedAtUtc = DateTime.UtcNow;
        _skippedCount = 0;
        _cancelRequested = false;
        _isSingleCapture = true;
        _singleCaptureAlreadyWearing = alreadyWearing;
        _savedGlamourerBase64 = alreadyWearing ? null : (_appearance.IsAvailable ? _appearance.CapturePlayerStateBase64() : null);
        _batchScope = scope;
        _batchSlotTag = SlotTagForScope(scope);
        _currentTargetJobId = 0;
        _initialJobId = _gearset.CurrentJobId;
        _jobSwitchAttempted = false;
        _restoreJobAttempted = false;
        _weaponDrawAttempts = 0;

        EnsureHudHiddenIfConfigured();

        if (alreadyWearing)
        {
            // 已经穿着这件衣服了：只需隐藏 UI 等 120ms 让窗口完全消失再截图
            _currentMod = _queue.Dequeue().Mod;
            _waitUntilUtc = DateTime.UtcNow.AddMilliseconds(120);
            _phase = Phase.WaitRedraw;
            StatusText = $"正在为「{mod.DisplayName}」抓拍封面...";
            feedback = StatusText;
            return true;
        }

        _phase = Phase.ApplyNextMod;
        StatusText = $"正在自动试穿并拍摄「{mod.DisplayName}」...";
        feedback = StatusText;
        return true;
    }

    /// <summary>
    /// 批量连拍入口。scope 为空 = 旧行为（整套全身封面）；指定分类时只补拍该部位缺失的封面并打对应 slotTag。
    /// </summary>
    public bool StartBatch(IEnumerable<ModEntry> candidates, out string feedback, WardrobeApplyScope? scope = null)
    {
        if (IsRunning)
        {
            feedback = "批量拍图已在运行中。";
            return false;
        }

        if (_indexService.CurrentCollectionId == Guid.Empty)
        {
            feedback = "Penumbra 未连接，无法启动自动出图队列。";
            return false;
        }

        var slotTag = SlotTagForScope(scope);
        var targets = BuildBatchTargets(candidates, scope);

        if (targets.Count == 0)
        {
            var slotName = scope.HasValue ? WardrobeSlotService.GetScopeDisplayName(scope.Value) : "全身";
            feedback = scope == WardrobeApplyScope.Hair
                ? "当前角色种族下没有需要补拍的缺封面发型 Mod。"
                : $"当前筛选范围内没有需要自动拍【{slotName}】封面的 Mod（已有该部位封面、无可用套装或条件不满足）。";
            return false;
        }

        var baselineGlamourer = _appearance.IsAvailable ? _appearance.CapturePlayerStateBase64() : null;
        _pendingRestoreGlamourer = null;

        _queue.Clear();
        foreach (var t in targets)
            _queue.Enqueue(t);

        CompletedCount = 0;
        TotalCount = targets.Count;
        BatchStartedAtUtc = DateTime.UtcNow;
        _skippedCount = 0;
        _cancelRequested = false;
        _isSingleCapture = false;
        _singleCaptureAlreadyWearing = false;
        _savedGlamourerBase64 = baselineGlamourer;
        _batchScope = scope;
        _batchSlotTag = slotTag;
        _currentTargetJobId = 0;
        _initialJobId = _gearset.CurrentJobId;
        _jobSwitchAttempted = false;
        _restoreJobAttempted = false;
        _weaponDrawAttempts = 0;

        EnsureHudHiddenIfConfigured();

        _phase = Phase.ApplyNextMod;
        StatusText = $"准备自动拍摄 {TotalCount} 个 Mod（{SlotTagForScope(scope)}）...";
        feedback = scope == WardrobeApplyScope.Weapon
            ? $"开始按职业连拍 {TotalCount} 把武器：自动切职业 → 拔刀 → 抓拍，完成后自动切回初始职业。"
            : StatusText;
        return true;
    }

    public void RequestPause()
    {
        if (!IsRunning) return;
        _cancelRequested = true;
        StatusText = "正在暂停并还原原外观（已拍封面已安全保存）...";
        try { _gearset.RestoreHud(); } catch { }
    }

    /// <summary>进入「启用 → 重绘 → 等待」的常规拍前流程（切职业完成或无需切职时调用）。</summary>
    private void BeginEquipCurrentMod(Guid colId)
    {
        if (_currentMod == null) return;
        _currentPrevEnabled = _currentMod.IsEnabled;
        _currentPrevPriority = _currentMod.Priority;

        StatusText = $"[{CompletedCount + 1}/{TotalCount}] 正在试穿：{_currentMod.DisplayName}";
        EnsureTempBaseBodyForCapture(colId, _currentMod);
        _modSource.TrySetModEnabled(colId, _currentMod.DirectoryName, true);
        _modSource.TrySetModPriority(colId, _currentMod.DirectoryName, ComputeCapturePriority(_currentMod));

        // 先重绘让 Penumbra 加载新启用的 Mod，再在重绘后调用 Glamourer 穿装备避免被 AutoDesigns 覆盖
        _modSource.RedrawSelf();
        _waitUntilUtc = DateTime.UtcNow.AddMilliseconds(400);
        _phase = Phase.WaitBeforeEquip;
    }

    private int ComputeCapturePriority(ModEntry mod)
    {
        int basePriority = mod.Priority;
        int maxConflict = int.MinValue;
        try
        {
            var all = _indexService.GetAllEntriesSnapshot();
            if (all != null)
            {
                var conflictSet = mod.ConflictingModDirs != null
                    ? new HashSet<string>(mod.ConflictingModDirs, StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var itemIds = mod.VanillaItems != null
                    ? mod.VanillaItems.Where(i => i != null && i.ItemId != 0).Select(i => i.ItemId).ToHashSet()
                    : new HashSet<ulong>();

                foreach (var other in all)
                {
                    if (other == null || string.IsNullOrWhiteSpace(other.DirectoryName)) continue;
                    if (string.Equals(other.DirectoryName, mod.DirectoryName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!other.IsEnabled) continue;

                    bool isConflict = conflictSet.Contains(other.DirectoryName)
                        || (itemIds.Count > 0 && other.VanillaItems != null && other.VanillaItems.Any(i => i != null && itemIds.Contains(i.ItemId)));
                    if (isConflict && other.Priority > maxConflict)
                        maxConflict = other.Priority;
                }
            }
        }
        catch { }
        return maxConflict != int.MinValue && maxConflict >= basePriority ? maxConflict + 1 : basePriority;
    }

    private void EnsureTempBaseBodyForCapture(Guid colId, ModEntry mod)
    {
        RestoreTempBaseBodyForCapture(colId);
        if (mod.IsBaseBodyMod) return;
        var reqFamily = mod.BodyFamily;
        if (string.IsNullOrWhiteSpace(reqFamily)
            || string.Equals(reqFamily, "Unknown", StringComparison.OrdinalIgnoreCase)
            || string.Equals(reqFamily, "Universal", StringComparison.OrdinalIgnoreCase))
            return;

        var all = _indexService.GetAllEntriesSnapshot();
        if (all == null || all.Count == 0) return;

        bool alreadyActive = all.Any(m => m is { IsEnabled: true, IsBaseBodyMod: true }
            && string.Equals(m.BodyFamily, reqFamily, StringComparison.OrdinalIgnoreCase));
        if (alreadyActive) return;

        var candidate = all
            .Where(m => m is { IsBaseBodyMod: true }
                && string.Equals(m.BodyFamily, reqFamily, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.Priority)
            .FirstOrDefault();
        if (candidate == null || string.IsNullOrWhiteSpace(candidate.DirectoryName)) return;

        _tempBaseBodyDir = candidate.DirectoryName;
        _tempBaseBodyPrevEnabled = candidate.IsEnabled;
        _tempBaseBodyPrevPriority = candidate.Priority;
        _modSource.TrySetModEnabled(colId, candidate.DirectoryName, true);
        _modSource.TrySetModPriority(colId, candidate.DirectoryName, ComputeCapturePriority(candidate));
    }

    private void RestoreTempBaseBodyForCapture(Guid colId)
    {
        if (string.IsNullOrWhiteSpace(_tempBaseBodyDir)) return;
        if (colId != Guid.Empty)
        {
            _modSource.TrySetModEnabled(colId, _tempBaseBodyDir, _tempBaseBodyPrevEnabled);
            _modSource.TrySetModPriority(colId, _tempBaseBodyDir, _tempBaseBodyPrevPriority);
        }
        _tempBaseBodyDir = null;
    }

    private void HideUnrelatedSlotsForScope(WardrobeApplyScope scope)
    {
        if (!_appearance.IsAvailable) return;
        EquipSlot[] toHide = scope switch
        {
            WardrobeApplyScope.Head => new[] { EquipSlot.Body, EquipSlot.Hands, EquipSlot.Legs, EquipSlot.Feet, EquipSlot.Neck, EquipSlot.Ears, EquipSlot.Wrists, EquipSlot.RFinger, EquipSlot.LFinger },
            WardrobeApplyScope.Body => new[] { EquipSlot.Head, EquipSlot.Hands, EquipSlot.Legs, EquipSlot.Feet, EquipSlot.Neck, EquipSlot.Ears, EquipSlot.Wrists, EquipSlot.RFinger, EquipSlot.LFinger },
            WardrobeApplyScope.Hands => new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Legs, EquipSlot.Feet, EquipSlot.Neck, EquipSlot.Ears, EquipSlot.Wrists, EquipSlot.RFinger, EquipSlot.LFinger },
            WardrobeApplyScope.Legs => new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Hands, EquipSlot.Feet, EquipSlot.Neck, EquipSlot.Ears, EquipSlot.Wrists, EquipSlot.RFinger, EquipSlot.LFinger },
            WardrobeApplyScope.Feet => new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Hands, EquipSlot.Legs, EquipSlot.Neck, EquipSlot.Ears, EquipSlot.Wrists, EquipSlot.RFinger, EquipSlot.LFinger },
            WardrobeApplyScope.Accessories => new[] { EquipSlot.Head, EquipSlot.Body, EquipSlot.Hands, EquipSlot.Legs, EquipSlot.Feet },
            WardrobeApplyScope.Hair => new[] { EquipSlot.Head },
            _ => Array.Empty<EquipSlot>(),
        };
        foreach (var slot in toHide)
            _appearance.TryHideEquipmentSlot(slot);
    }

    /// <summary>跳过当前条目（切职失败/超时等），继续队列里的下一个；不触碰游戏状态。</summary>
    private void SkipCurrentWork(string reason)
    {
        var name = _currentMod?.DisplayName ?? "?";
        _skippedCount++;
        _log.Warning($"[Mixwell] 跳过拍摄「{name}」：{reason}");
        _currentMod = null;
        _currentTargetJobId = 0;
        _weaponDrawAttempts = 0;
        _phase = _cancelRequested || _queue.Count == 0 ? Phase.FinishAndRestore : Phase.ApplyNextMod;
    }

    /// <summary>
    /// 在 Dalamud IFramework.Update 主循环中非阻塞推进状态机。
    /// </summary>
    public void Tick()
    {
        if (_pendingRestoreGlamourer != null && DateTime.UtcNow >= _pendingRestoreAtUtc)
        {
            var state = _pendingRestoreGlamourer;
            _pendingRestoreGlamourer = null;
            _appearance.ApplyPlayerStateBase64(state);
        }

        if (_phase == Phase.Idle) return;

        var colId = _indexService.CurrentCollectionId;
        if (colId == Guid.Empty)
        {
            _phase = Phase.FinishAndRestore;
        }

        switch (_phase)
        {
            case Phase.ApplyNextMod:
                if (_cancelRequested || _queue.Count == 0)
                {
                    _phase = Phase.FinishAndRestore;
                    return;
                }

                {
                    var work = _queue.Dequeue();
                    _currentMod = work.Mod;
                    _currentTargetJobId = 0;
                    _weaponDrawAttempts = 0;
                    EnsureHudHiddenIfConfigured();

                    // 武器：需要先切到目标职业，等 LocalPlayer.ClassJob.RowId 实际变化后再继续（3 秒超时安全跳过）。
                    if (_batchScope == WardrobeApplyScope.Weapon && work.SwitchJobId != 0 && _gearset.CurrentJobId != work.SwitchJobId)
                    {
                        var jobName = GearsetSwitcherService.GetJobName(work.SwitchJobId);
                        if (!_gearset.TrySwitchToJob(work.SwitchJobId, out var switchFb))
                        {
                            SkipCurrentWork(switchFb);
                            return;
                        }
                        _currentTargetJobId = work.SwitchJobId;
                        _jobSwitchAttempted = true;
                        _jobSwitchDeadlineUtc = DateTime.UtcNow.AddSeconds(3);
                        StatusText = $"[{CompletedCount + 1}/{TotalCount}] 正在切换到【{jobName}】以拍摄「{work.Mod.DisplayName}」…";
                        _log.Information($"[Mixwell] AutoCapture switch job → {work.SwitchJobId} for {work.Mod.DirectoryName}: {switchFb}");
                        _phase = Phase.WaitAfterJobSwitch;
                        _afterJobSwitchAtUtc = DateTime.MaxValue;
                        return;
                    }

                    BeginEquipCurrentMod(colId);
                }
                break;

            case Phase.WaitAfterJobSwitch:
                if (_currentTargetJobId != 0)
                {
                    if (_cancelRequested)
                    {
                        _currentTargetJobId = 0;
                        _currentMod = null;
                        _phase = Phase.FinishAndRestore;
                        return;
                    }
                    if (_gearset.CurrentJobId == _currentTargetJobId)
                    {
                        // 职业已实际变化：再给游戏 ~600ms 让装备/模型稳定后再启用 Mod 并重绘。
                        _currentTargetJobId = 0;
                        _afterJobSwitchAtUtc = DateTime.UtcNow.AddMilliseconds(600);
                        return;
                    }
                    if (DateTime.UtcNow >= _jobSwitchDeadlineUtc)
                        SkipCurrentWork("切换职业超时（3 秒内职业未变化）");
                    return;
                }

                if (DateTime.UtcNow < _afterJobSwitchAtUtc) return;
                if (_cancelRequested)
                {
                    _currentMod = null;
                    _phase = Phase.FinishAndRestore;
                    return;
                }
                if (_currentMod == null)
                {
                    _phase = _queue.Count == 0 ? Phase.FinishAndRestore : Phase.ApplyNextMod;
                    return;
                }
                if (_gearset.CurrentJobId == 0)
                {
                    SkipCurrentWork("切换职业后未读取到角色职业");
                    return;
                }
                BeginEquipCurrentMod(colId);
                break;

            case Phase.WaitBeforeEquip:
                if (_cancelRequested)
                {
                    _phase = Phase.FinishAndRestore;
                    return;
                }
                if (DateTime.UtcNow >= _waitUntilUtc)
                    _phase = Phase.EquipForCapture;
                break;

            case Phase.EquipForCapture:
                if (_currentMod != null)
                {
                    if (!_isSingleCapture && _config.CaptureHideUnrelatedSlots && _batchScope.HasValue)
                        HideUnrelatedSlotsForScope(_batchScope.Value);
                    var applied = ApplyModAppearance(_currentMod);
                    _log.Information($"[Mixwell] AutoCapture Apply: {_currentMod.DirectoryName} | equipped={applied.Equipped}/{_currentMod.VanillaItems.Count} hairTarget={applied.HairTargetId} hairApplied={applied.HairApplied}");
                }

                _waitUntilUtc = DateTime.UtcNow.AddMilliseconds(Math.Clamp(_config.CaptureRedrawDelayMs, 400, 5000));
                _weaponDrawAttempts = 0;
                _phase = Phase.WaitRedraw;
                break;

            case Phase.WaitRedraw:
                if (DateTime.UtcNow >= _waitUntilUtc)
                {
                    if (_batchScope == WardrobeApplyScope.Weapon)
                        _phase = Phase.TriggerDrawWeapon;
                    else
                        _phase = Phase.CaptureFrame;
                }
                break;

            case Phase.TriggerDrawWeapon:
                // 武器分类：先尝试拔出武器再拍；已经在拔刀状态或触发失败都安全继续（不阻塞、不崩溃）。
                if (_batchScope != WardrobeApplyScope.Weapon)
                {
                    _phase = Phase.CaptureFrame;
                    break;
                }
                if (!_gearset.IsWeaponDrawn)
                {
                    _weaponDrawAttempts++;
                    bool sent = _gearset.TriggerDrawWeapon(_config.CaptureDrawWeaponKey);
                    _log.Information($"[Mixwell] AutoCapture 拔刀触发: sent={sent} key={_config.CaptureDrawWeaponKey} job={_gearset.CurrentJobId}");
                }
                _waitUntilUtc = DateTime.UtcNow.AddMilliseconds(700);
                _phase = Phase.WaitWeaponDrawn;
                break;

            case Phase.WaitWeaponDrawn:
                if (DateTime.UtcNow < _waitUntilUtc) break;
                if (_gearset.IsWeaponDrawn || _weaponDrawAttempts >= 2 || _cancelRequested)
                {
                    _phase = Phase.CaptureFrame;
                    break;
                }
                // 还没拔出来：再补发一次拔刀按键，等 500ms 后无论是否成功都进入抓拍（安全跳过）。
                _weaponDrawAttempts++;
                _gearset.TriggerDrawWeapon(_config.CaptureDrawWeaponKey);
                _waitUntilUtc = DateTime.UtcNow.AddMilliseconds(500);
                break;

            case Phase.CaptureFrame:
                if (_currentMod != null)
                {
                    bool captured = _previewCache.TryCaptureGameWindowCenter(_currentMod.DirectoryName, out _, _batchSlotTag, out var captureFailure);
                    if (captured)
                    {
                        lock (_config.NewImportedModsLock)
                            _config.NewImportedMods.Remove(_currentMod.DirectoryName);
                        _saveConfig();
                        CompletedCount++;
                    }
                    else
                    {
                        _skippedCount++;
                        string reason = string.IsNullOrWhiteSpace(captureFailure) ? "未知原因" : captureFailure;
                        StatusText = $"[{CompletedCount}/{TotalCount}] 抓拍跳过（{_currentMod.DisplayName}）：{reason}";
                        _log.Warning($"[Mixwell] AutoCapture 抓拍失败: {_currentMod.DirectoryName} slot={_batchSlotTag} reason={reason}");
                    }

                    // 若非「已在衣橱穿着」的单张抓拍，立刻还原单个 Mod 与临时素体的 Penumbra 状态，避免相互污染
                    if (!(_isSingleCapture && _singleCaptureAlreadyWearing))
                    {
                        _modSource.TrySetModEnabled(colId, _currentMod.DirectoryName, _currentPrevEnabled);
                        _modSource.TrySetModPriority(colId, _currentMod.DirectoryName, _currentPrevPriority);
                        RestoreTempBaseBodyForCapture(colId);
                    }
                }

                _currentMod = null;
                _currentTargetJobId = 0;
                _weaponDrawAttempts = 0;
                _phase = _cancelRequested || _queue.Count == 0 ? Phase.FinishAndRestore : Phase.ApplyNextMod;
                break;

            case Phase.FinishAndRestore:
                if (_isSingleCapture)
                {
                    try { _gearset.RestoreHud(); } catch { }
                    if (!_singleCaptureAlreadyWearing)
                    {
                        RestoreTempBaseBodyForCapture(colId);
                        _modSource.RedrawSelf();
                        if (!string.IsNullOrEmpty(_savedGlamourerBase64))
                        {
                            _appearance.ApplyPlayerStateBase64(_savedGlamourerBase64);
                            _pendingRestoreGlamourer = _savedGlamourerBase64;
                            _pendingRestoreAtUtc = DateTime.UtcNow.AddMilliseconds(450);
                        }
                        _indexService.RefreshLivePenumbraStatesAndConflicts();
                    }
                    StatusText = _singleCaptureAlreadyWearing
                        ? "单张封面拍摄完成（已保持当前穿搭）。"
                        : "单张封面拍摄完成并已还原原外观。";
                    _log.Information($"[Mixwell] {StatusText}");
                    _savedGlamourerBase64 = null;
                    _isSingleCapture = false;
                    _singleCaptureAlreadyWearing = false;
                    _batchScope = null;
                    _batchSlotTag = PreviewCacheService.FullSlotTag;
                    _phase = Phase.Idle;
                    break;
                }

                // 连拍结束/暂停：先把职业切回初始职业（等待实际变化，最多 3 秒），再还原外观。
                if (_jobSwitchAttempted && _initialJobId != 0 && _gearset.CurrentJobId != _initialJobId)
                {
                    if (!_restoreJobAttempted)
                    {
                        _restoreJobAttempted = true;
                        var initName = GearsetSwitcherService.GetJobName(_initialJobId);
                        if (_gearset.TrySwitchToJob(_initialJobId, out var backFb))
                        {
                            _restoreJobDeadlineUtc = DateTime.UtcNow.AddSeconds(3);
                            StatusText = $"正在切回初始职业【{initName}】…";
                            _log.Information($"[Mixwell] AutoCapture 切回初始职业 → {_initialJobId}: {backFb}");
                            break;
                        }
                        _log.Warning($"[Mixwell] AutoCapture 切回初始职业失败：{backFb}");
                    }
                    else if (DateTime.UtcNow < _restoreJobDeadlineUtc)
                    {
                        break; // 等待职业变化（或超时）
                    }
                }
                if (_restoreJobAttempted && _gearset.CurrentJobId != _initialJobId)
                    _log.Warning($"[Mixwell] AutoCapture 切回初始职业超时，继续还原外观。");

                try { _gearset.RestoreHud(); } catch { }
                if (_currentMod != null && !_isSingleCapture && colId != Guid.Empty)
                {
                    _modSource.TrySetModEnabled(colId, _currentMod.DirectoryName, _currentPrevEnabled);
                    _modSource.TrySetModPriority(colId, _currentMod.DirectoryName, _currentPrevPriority);
                    _currentMod = null;
                }
                RestoreTempBaseBodyForCapture(colId);

                _modSource.RedrawSelf();
                if (!string.IsNullOrEmpty(_savedGlamourerBase64))
                {
                    _appearance.ApplyPlayerStateBase64(_savedGlamourerBase64);
                    _pendingRestoreGlamourer = _savedGlamourerBase64;
                    _pendingRestoreAtUtc = DateTime.UtcNow.AddMilliseconds(450);
                }

                _indexService.RefreshLivePenumbraStatesAndConflicts();
                _savedGlamourerBase64 = null;
                var skippedNote = _skippedCount > 0 ? $"（跳过 {_skippedCount} 个）" : string.Empty;
                StatusText = _cancelRequested
                    ? $"已暂停：本次已完成 {CompletedCount}/{TotalCount} 张并还原原外观{skippedNote}。"
                    : $"批量拍图完成：共自动生成 {CompletedCount} 张封面并还原原外观{skippedNote}！";
                _log.Information($"[Mixwell] {StatusText}");
                _jobSwitchAttempted = false;
                _restoreJobAttempted = false;
                _batchScope = null;
                _batchSlotTag = PreviewCacheService.FullSlotTag;
                _phase = Phase.Idle;
                break;
        }
    }

    public void Dispose()
    {
        try { _gearset.RestoreHud(); } catch { }
        try
        {
            // 异常退出/重载时也尽量把职业切回初始职业；失败则安全忽略。
            if (_jobSwitchAttempted && _initialJobId != 0 && _gearset.CurrentJobId != _initialJobId)
                _gearset.TrySwitchToJob(_initialJobId, out _);
        }
        catch { }
        _queue.Clear();
        _currentMod = null;
        _jobSwitchAttempted = false;
        _restoreJobAttempted = false;
        _batchScope = null;
        _batchSlotTag = PreviewCacheService.FullSlotTag;
        _phase = Phase.Idle;
    }
}
