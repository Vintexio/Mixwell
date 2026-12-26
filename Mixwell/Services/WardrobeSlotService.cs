using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;

namespace ModAtlas.Services;

/// <summary>散件衣橱一次只允许改写的 Glamourer/Penumbra 范围。</summary>
public enum WardrobeApplyScope
{
    OutfitSet, Head, Body, Hands, Legs, Feet, Accessories, Hair, Weapon,
}

/// <summary>一次成功的散件试穿记录（衣橱会话内用于 A/B 对比，最多保留 10 条）。</summary>
public sealed class WardrobeHistoryEntry
{
    public ModEntry Mod { get; init; } = new();
    public string ModDir { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public WardrobeApplyScope Scope { get; init; }
    public string? PreferredRaceCode { get; init; }
    public DateTime AppliedAtUtc { get; init; }
}

/// <summary>
/// 散件衣橱会话：Penumbra 临时层负责叠加，Glamourer 只穿/改指定部位；可正式写入合集或还原到试穿前。
/// 同时承载职业套装两层绑定解析、职业绑定武器与 OC 角色卡。
/// </summary>
public sealed class WardrobeSlotService : IDisposable
{
    private const int ReapplyDelayMs = 450;
    private const int MaxHistory = 10;
    private static readonly Regex HairSlotRegex = new(@"发型\s*#?(\d+)", RegexOptions.Compiled);

    private sealed class ModStateBackup
    {
        public bool Enabled { get; init; }
        public int Priority { get; init; }
        public Dictionary<string, List<string>> Settings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private enum PendingReapply { None, ModScoped, RestoreFull }

    private readonly record struct ScopedApplySummary(int AttemptedEquipment, int Equipped, bool HairAttempted, bool HairApplied)
    {
        public bool AnyAttempt => AttemptedEquipment > 0 || HairAttempted;
        public bool AllSucceeded => Equipped == AttemptedEquipment && (!HairAttempted || HairApplied);
    }

    private readonly Configuration _config;
    private readonly IModSourceAdapter _modSource;
    private readonly IAppearanceAdapter _appearance;
    private readonly ModIndexService _indexService;
    private readonly AutoCaptureService _autoCapture;
    private readonly IPluginLog _log;
    private readonly Action _saveConfig;
    private readonly PresetService? _presetService;
    private readonly IObjectTable? _objectTable;
    private readonly SimpleHeelsAdapter? _simpleHeels;
    private readonly CustomizePlusAdapter? _customizePlus;
    private Guid? _modAtlasEnabledCustomizeProfileId;
    private const int TargetBindingScanIntervalMs = 1500;
    private readonly Dictionary<ulong, string> _appliedTargetBindingKeys = new();
    private DateTime? _lastTargetBindingScanUtc;

    private readonly Dictionary<WardrobeApplyScope, string> _activeTempMods = new();
    private readonly Dictionary<string, ModStateBackup> _beforeWardrobeMods = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TemporaryBodyAdjustment> _temporaryBodyMods = new(StringComparer.OrdinalIgnoreCase);
    private sealed class TemporaryBodyAdjustment
    {
        public bool Enabled { get; init; }
        public int Priority { get; init; }
        public Dictionary<string, List<string>> Settings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }
    private readonly List<WardrobeHistoryEntry> _history = new();
    private string? _beforeWardrobeGlamourer;
    private bool _showingPrevious;
    private int _sessionDepth;
    // 切职业自动换装刚安排了 450ms 延迟补穿；随后叠加职业绑定武器时保留这套新套装自己的延迟补穿。
    private bool _preserveFreshPresetReapply;

    private PendingReapply _pendingReapply = PendingReapply.None;
    private DateTime _pendingReapplyAtUtc;
    private ModEntry? _pendingMod;
    private WardrobeApplyScope _pendingScope;
    private string? _pendingPreferredRaceCode;
    private List<VanillaItemRef>? _pendingActiveItems;
    private string? _pendingRestoreState;

    /// <summary>同步应用或等待 450ms 补穿期间都为 true，动态提权必须让路。</summary>
    public bool IsApplying => _sessionDepth > 0 || _pendingReapply != PendingReapply.None;

    public IReadOnlyList<WardrobeHistoryEntry> History => _history;
    public IReadOnlyDictionary<WardrobeApplyScope, string> ActiveTemporaryMods => _activeTempMods;
    public bool HasTemporaryOutfit => _activeTempMods.Count > 0;
    public bool HasSessionBackup => !string.IsNullOrWhiteSpace(_beforeWardrobeGlamourer) || _beforeWardrobeMods.Count > 0;

    /// <summary>当前正在试穿的脚部/整套 Mod，用于「👠 高跟」松手时记忆到对应鞋子。</summary>
    public string? ActiveHeelTargetModDir
    {
        get
        {
            if (_activeTempMods.TryGetValue(WardrobeApplyScope.Feet, out var feet) && !string.IsNullOrWhiteSpace(feet)) return feet;
            if (_activeTempMods.TryGetValue(WardrobeApplyScope.OutfitSet, out var outfit) && !string.IsNullOrWhiteSpace(outfit)) return outfit;
            return null;
        }
    }

    public WardrobeSlotService(
        Configuration config,
        IModSourceAdapter modSource,
        IAppearanceAdapter appearance,
        ModIndexService indexService,
        AutoCaptureService autoCapture,
        IPluginLog log,
        Action saveConfig,
        PresetService? presetService = null,
        IObjectTable? objectTable = null,
        SimpleHeelsAdapter? simpleHeels = null,
        CustomizePlusAdapter? customizePlus = null)
    {
        _config = config;
        _modSource = modSource;
        _appearance = appearance;
        _indexService = indexService;
        _autoCapture = autoCapture;
        _log = log;
        _saveConfig = saveConfig;
        _presetService = presetService;
        _objectTable = objectTable;
        _simpleHeels = simpleHeels;
        _customizePlus = customizePlus;

        _config.ShoeHeelHeights ??= new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        _config.ActiveSlotModDirs ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _config.JobWeaponBindings ??= new Dictionary<uint, string>();
        _config.CharacterCards ??= new List<CharacterCard>();
        _config.Presets ??= new List<ModPreset>();

        // 临时挂载可能跨插件重载残留：恢复可见记录；真正切换/还原时仍会先尝试移除。
        foreach (var (key, dir) in _config.ActiveSlotModDirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            if (Enum.TryParse<WardrobeApplyScope>(key, true, out var scope) && !_activeTempMods.ContainsKey(scope))
                _activeTempMods[scope] = dir;
        }
    }

    public static string GetScopeDisplayName(WardrobeApplyScope scope) => scope switch
    {
        WardrobeApplyScope.OutfitSet => "整套",
        WardrobeApplyScope.Head => "头部",
        WardrobeApplyScope.Body => "上衣",
        WardrobeApplyScope.Hands => "手部",
        WardrobeApplyScope.Legs => "下装",
        WardrobeApplyScope.Feet => "脚部",
        WardrobeApplyScope.Accessories => "饰品",
        WardrobeApplyScope.Hair => "发型",
        WardrobeApplyScope.Weapon => "武器",
        _ => scope.ToString(),
    };

    /// <summary>与 PreviewCacheService 的部位标签衔接，供 Stage 2 UI 优先选图。</summary>
    public static string GetScopeSlotTag(WardrobeApplyScope scope) => scope switch
    {
        WardrobeApplyScope.OutfitSet => PreviewCacheService.FullSlotTag,
        WardrobeApplyScope.Head => "met",
        WardrobeApplyScope.Body => "top",
        WardrobeApplyScope.Hands => "glv",
        WardrobeApplyScope.Legs => "dwn",
        WardrobeApplyScope.Feet => "sho",
        WardrobeApplyScope.Accessories => "accessories",
        WardrobeApplyScope.Hair => "hair",
        WardrobeApplyScope.Weapon => "wep",
        _ => PreviewCacheService.FullSlotTag,
    };

    // ===================== 散件试穿 / AB 对比 =====================

    /// <summary>临时挂载散件并只让 Glamourer 处理 scope 允许的部位；冲突只警告不阻断。</summary>
    public bool ApplyModInScope(ModEntry mod, WardrobeApplyScope scope, string? preferredRaceCode, out string feedback, out string? conflictWarning)
    {
        _sessionDepth++;
        try { return ApplyModInScopeCore(mod, scope, preferredRaceCode, out feedback, out conflictWarning, recordHistory: true); }
        finally { _sessionDepth--; }
    }

    private bool ApplyModInScopeCore(ModEntry mod, WardrobeApplyScope scope, string? preferredRaceCode, out string feedback, out string? conflictWarning, bool recordHistory)
    {
        conflictWarning = null;
        if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName)) { feedback = "找不到要试穿的 Mod。"; return false; }
        if (!_modSource.IsAvailable) { feedback = "Penumbra 未连接，无法挂载临时试穿层。"; return false; }
        if (!_appearance.IsAvailable) { feedback = "Glamourer 未连接，无法只穿指定部位。"; return false; }
        if (_autoCapture.IsRunning || _autoCapture.HideUiForCapture) { feedback = "正在自动拍图，请等这一轮结束后再试穿散件。"; return false; }

        if (!EnsureSessionBaseline(out feedback)) return false;
        var normalizedRace = string.IsNullOrWhiteSpace(preferredRaceCode) ? null : RaceCatalog.NormalizeRaceCode(preferredRaceCode);
        if (string.IsNullOrWhiteSpace(normalizedRace))
        {
            try { normalizedRace = RaceCatalog.GetCurrentRaceCode(_appearance, _objectTable); } catch { normalizedRace = null; }
            if (!string.IsNullOrWhiteSpace(normalizedRace)) normalizedRace = RaceCatalog.NormalizeRaceCode(normalizedRace);
        }

        // 只有本次真的替换/移除了衣橱整套临时层，才清理它附带的高跟覆盖；
        // 切职业套装的套装高跟由 PresetService 管理，随后叠加职业绑定武器不能误清。
        bool hadTemporaryOutfit = _activeTempMods.ContainsKey(WardrobeApplyScope.OutfitSet);
        if (!TryMountTemporary(mod, scope, normalizedRace, out var applyPlan, out feedback)) return false;

        _modSource.RedrawSelf();
        var activeItems = applyPlan.HasParsedActivePaths ? applyPlan.ActiveVanillaItems : null;
        var summary = ApplyScopedAppearance(mod, scope, normalizedRace, activeItems, out var detail);
        ScheduleReapply(mod, scope, normalizedRace, activeItems);
        ApplyAutoHeelAfterTryOn(mod, scope);
        // 单部位/武器盖过整套临时层后，整套施加的高跟覆盖也必须撤销，归还 SimpleHeels 原生规则。
        if (hadTemporaryOutfit && scope != WardrobeApplyScope.Feet && scope != WardrobeApplyScope.OutfitSet && !_activeTempMods.ContainsKey(WardrobeApplyScope.OutfitSet))
            _simpleHeels?.ClearOwnedOverride();
        _indexService.RefreshLivePenumbraStatesAndConflicts();

        var conflictParts = new List<string>();
        if (applyPlan.RaceSkippedSlots.Count > 0)
        {
            var raceName = string.IsNullOrWhiteSpace(normalizedRace) ? "当前种族" : RaceCatalog.GetRaceDisplayName(normalizedRace);
            conflictParts.Add($"种族冲突：{raceName}不支持「{string.Join("、", applyPlan.RaceSkippedSlots)}」，已跳过不穿戴");
        }
        var activeItemConflict = DetectActiveItemConflicts(mod);
        if (!string.IsNullOrWhiteSpace(activeItemConflict))
            conflictParts.Add(activeItemConflict!);
        conflictWarning = conflictParts.Count > 0 ? string.Join("；", conflictParts) : null;

        var scopeName = GetScopeDisplayName(scope);
        var modName = string.IsNullOrWhiteSpace(mod.DisplayName) ? mod.DirectoryName : mod.DisplayName;
        var warningText = summary.AnyAttempt && !summary.AllSucceeded ? "（部分部位未能自动穿好，请查看日志或手动穿戴原版底装）" : string.Empty;
        feedback = $"已在{scopeName}临时试穿「{modName}」：{detail}{warningText}。";
        if (conflictWarning != null) feedback += " 注意：" + conflictWarning;
        _log.Information($"[Mixwell] [衣橱散件] scope={scope} mod={mod.DirectoryName} tempLayers={_activeTempMods.Count} applied=[{detail}] conflict={(conflictWarning ?? "none")}");

        if (recordHistory)
        {
            _history.Add(new WardrobeHistoryEntry { Mod = mod, ModDir = mod.DirectoryName, DisplayName = modName, Scope = scope, PreferredRaceCode = normalizedRace, AppliedAtUtc = DateTime.UtcNow });
            while (_history.Count > MaxHistory) _history.RemoveAt(0);
            _showingPrevious = false;
        }
        return true;
    }

    /// <summary>
    /// 三级自动高跟：用户记忆 > Mod 名称/描述/当前选中子选项解析 > 注销我们的临时覆盖，交还 SimpleHeels 原生规则。
    /// 只对脚部/整套生效；IPC 不可用或自动开关关闭时不碰 SimpleHeels。
    /// </summary>
    private void ApplyAutoHeelAfterTryOn(ModEntry mod, WardrobeApplyScope scope)
    {
        if (scope != WardrobeApplyScope.Feet && scope != WardrobeApplyScope.OutfitSet) return;
        // 自动调高跟关闭：不再为这双鞋强制高度，同时撤回此前由 ModAtlas 施加的临时覆盖。
        if (!_config.AutoApplyHeelHeight)
        {
            _simpleHeels?.ClearOwnedOverride();
            return;
        }
        if (_simpleHeels?.IsAvailable != true) return;
        var modDir = mod.DirectoryName;
        if (_config.ShoeHeelHeights.TryGetValue(modDir, out var saved))
        {
            _simpleHeels.TrySetLocalHeelOffset(saved);
            return;
        }
        IEnumerable<string>? selectedOptions = null;
        var colId = _indexService.CurrentCollectionId;
        if (colId != Guid.Empty && _modSource.TryGetModSettings(colId, modDir, out _, out _, out var settings) && settings != null)
            selectedOptions = settings.Values.Where(v => v != null).SelectMany(v => v);
        if (_simpleHeels.TryParseHeightFromMod(mod, selectedOptions, out var parsed))
        {
            _simpleHeels.TrySetLocalHeelOffset(parsed);
            return;
        }
        _simpleHeels.TryClearLocalHeelOverride();
    }

    /// <summary>实时更新子选项：同步写入 Penumbra 合集与当前 Mixwell 临时层，并按新生效变体重穿，避免改完子选项被临时层盖回原样。</summary>
    public bool UpdateActiveTemporarySubOption(ModEntry mod, string groupName, string optionName, string? currentRaceCode, out string feedback)
    {
        if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName))
        {
            feedback = "找不到目标 Mod。";
            return false;
        }
        var colId = _modSource.GetCurrentCollection()?.Id ?? _indexService.CurrentCollectionId;
        if (colId == Guid.Empty)
        {
            feedback = "Penumbra 未连接，无法切换子选项。";
            return false;
        }

        // 1) 同步写入永久合集选项
        bool setOk = _modSource.TrySetModSetting(colId, mod.DirectoryName, groupName, optionName);

        // 2) 若该 Mod 当前正挂载在 Mixwell 临时层中，必须同步刷新临时层选项，否则 99999 优先级临时层会把画面盖回旧选项！
        WardrobeApplyScope? mountedScope = null;
        foreach (var (sc, dir) in _activeTempMods)
        {
            if (string.Equals(dir, mod.DirectoryName, StringComparison.OrdinalIgnoreCase))
            {
                mountedScope = sc;
                break;
            }
        }

        if (mountedScope.HasValue)
        {
            var liveSettings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (_modSource.TryGetModSettings(colId, mod.DirectoryName, out _, out _, out var cur) && cur != null)
                liveSettings = CloneSettings(cur);
            liveSettings[groupName] = new List<string> { optionName };

            var normRace = string.IsNullOrWhiteSpace(currentRaceCode) ? null : RaceCatalog.NormalizeRaceCode(currentRaceCode);
            var plan = ModActivePathResolver.Resolve(mod, _indexService.LuminaCatalog, liveSettings, normRace);
            plan.EffectiveSettings[groupName] = new List<string> { optionName };

            bool tempOk = _modSource.TrySetTemporaryModOnPlayer(mod.DirectoryName, true, ComputeTemporaryPriority(mod), plan.EffectiveSettings);
            _modSource.RedrawSelf();

            if (plan.HasParsedActivePaths && plan.ActiveVanillaItems.Count > 0)
            {
                ApplyScopedAppearance(mod, mountedScope.Value, normRace, plan.ActiveVanillaItems, out _);
                ScheduleReapply(mod, mountedScope.Value, normRace, plan.ActiveVanillaItems);
            }

            if (tempOk || setOk)
            {
                feedback = $"已实时切换子选项：{groupName} → {optionName}";
                return true;
            }
        }
        else if (setOk)
        {
            _modSource.RedrawSelf();
            feedback = $"已切换子选项：{groupName} → {optionName}";
            return true;
        }

        feedback = $"切换子选项失败：{groupName} → {optionName}";
        return false;
    }

    /// <summary>A/B 对比：在上一次与当前一次试穿之间来回切换。</summary>
    public bool RevertToPrevious(out string feedback)
    {
        _sessionDepth++;
        try
        {
            if (_history.Count < 2) { feedback = "还没有上一条试穿记录可供 A/B 对比。"; return false; }
            var current = _history[^1];
            var previous = _history[^2];
            var target = _showingPrevious ? current : previous;
            if (!ApplyModInScopeCore(target.Mod, target.Scope, target.PreferredRaceCode, out var applyFeedback, out _, recordHistory: false))
            { feedback = $"切换对比失败：{applyFeedback}"; return false; }
            _showingPrevious = !_showingPrevious;
            var side = _showingPrevious ? "上一条（A）" : "当前条（B）";
            feedback = $"已切到{side}「{target.DisplayName}」，再点一次可切回。 {applyFeedback}";
            _log.Information($"[Mixwell] [衣橱散件] A/B 对比 -> {side} scope={target.Scope} mod={target.ModDir}");
            return true;
        }
        finally { _sessionDepth--; }
    }

    public bool RevertToPrevious() => RevertToPrevious(out _);

    private bool EnsureSessionBaseline(out string feedback)
    {
        if (!string.IsNullOrWhiteSpace(_beforeWardrobeGlamourer)) { feedback = string.Empty; return true; }
        // 取消整套衣橱尚未触发的 450ms 回调，避免它把散件试穿覆盖回来。
        // 自动换装后紧接着叠加本职业绑定武器属于同一轮：保留新套装的延迟补穿（它只补非武器部位，不会盖掉武器）。
        if (!_preserveFreshPresetReapply) _presetService?.CancelPendingForWardrobe();
        var original = _autoCapture.SuspendTryOnForPreset();
        if (string.IsNullOrWhiteSpace(original)) { feedback = "没能备份开始散件试穿前的原外观，为安全起见没有应用。"; return false; }
        _beforeWardrobeGlamourer = original;
        _beforeWardrobeMods.Clear();
        _history.Clear();
        _showingPrevious = false;
        feedback = string.Empty;
        return true;
    }

    private bool TryMountTemporary(ModEntry mod, WardrobeApplyScope scope, string? currentRaceCode, out ModActivePathResolver.ResolvedModApplyPlan applyPlan, out string feedback)
    {
        var old = new Dictionary<WardrobeApplyScope, string>(_activeTempMods);
        var desired = new Dictionary<WardrobeApplyScope, string>(_activeTempMods);
        if (scope == WardrobeApplyScope.OutfitSet) desired.Clear(); // 整套接管，先清掉逐件叠加项
        else desired.Remove(WardrobeApplyScope.OutfitSet);          // 单部位盖过整套临时层，保留其他散件

        desired[scope] = mod.DirectoryName;
        var oldDirs = old.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var desiredDirs = desired.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var removedDirs = oldDirs.Where(d => !desiredDirs.Contains(d, StringComparer.OrdinalIgnoreCase)).ToList();

        var colId = _modSource.GetCurrentCollection()?.Id ?? Guid.Empty;
        foreach (var removed in removedDirs)
        {
            if (!_modSource.TryRemoveTemporaryModOnPlayer(removed)) _log.Warning($"[Mixwell] [衣橱散件] 清理旧临时项返回警告：{removed}");
            // 若该旧临时 Mod 是试穿时自动开启的，切走时立刻恢复其原关闭状态，不破坏用户原设置。
            if (colId != Guid.Empty && _beforeWardrobeMods.TryGetValue(removed, out var prevBackup) && !prevBackup.Enabled)
            {
                _modSource.TrySetModEnabled(colId, removed, false);
                _beforeWardrobeMods.Remove(removed);
            }
        }

        bool wasEnabled = false;
        int wasPriority = 0;
        var liveSettings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        bool hasLive = colId != Guid.Empty && _modSource.TryGetModSettings(colId, mod.DirectoryName, out wasEnabled, out wasPriority, out liveSettings) && liveSettings != null;
        if (!hasLive) liveSettings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        // 解析当前生效子选项（若原 Mod 子选项全关则自动启用默认/有效项），并提取精确 vXXXX 变体与种族兼容性。
        applyPlan = ModActivePathResolver.Resolve(mod, _indexService.LuminaCatalog, liveSettings, currentRaceCode);

        // 自动解决多体型/底模冲突：跨系单体型自动互斥启用同系底模，多体型服装自动匹配当前底模子选项。
        bool bodyChanged = EnsureBaseBodyMatches(mod, out var bodyNote, out var bodyRollback);
        FillBodyOptionGroups(mod, FindActiveBaseBody(colId), applyPlan.EffectiveSettings);

        // 若原 Mod 在 Penumbra 合集中本身未开启，先备份原状态再自动开启（取消/切走/还原时自动改回原状态不动原设置）。
        if (colId != Guid.Empty && !wasEnabled)
        {
            if (!_beforeWardrobeMods.ContainsKey(mod.DirectoryName))
            {
                _beforeWardrobeMods[mod.DirectoryName] = new ModStateBackup
                {
                    Enabled = false,
                    Priority = wasPriority,
                    Settings = CloneSettings(liveSettings),
                };
            }
            _modSource.TrySetModEnabled(colId, mod.DirectoryName, true);
        }

        int tempPriority = ComputeTemporaryPriority(mod);
        if (!_modSource.TrySetTemporaryModOnPlayer(mod.DirectoryName, true, tempPriority, applyPlan.EffectiveSettings))
        {
            RollbackTemporaryBodyAdjustments(bodyRollback);
            // 回滚旧临时层，保持之前的试穿外观。
            if (!oldDirs.Contains(mod.DirectoryName, StringComparer.OrdinalIgnoreCase)) _modSource.TryRemoveTemporaryModOnPlayer(mod.DirectoryName);
            if (colId != Guid.Empty && !wasEnabled && _beforeWardrobeMods.Remove(mod.DirectoryName))
                _modSource.TrySetModEnabled(colId, mod.DirectoryName, false);
            foreach (var removed in removedDirs)
            {
                var removedEntry = _indexService.FindByDir(removed) ?? _indexService.GetAllEntriesSnapshot()?.FirstOrDefault(m => string.Equals(m.DirectoryName, removed, StringComparison.OrdinalIgnoreCase));
                _modSource.TrySetTemporaryModOnPlayer(removed, true, ComputeTemporaryPriority(removedEntry), new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase));
            }
            feedback = $"Penumbra 未能挂载临时层「{mod.DirectoryName}」，已尝试恢复之前的临时试穿。";
            return false;
        }

        _activeTempMods.Clear();
        foreach (var (s, d) in desired) _activeTempMods[s] = d;
        if (bodyChanged) RematchActiveTemporaryClothingBodyOptions(mod.DirectoryName);
        SyncActiveSlotConfig();
        _saveConfig();
        feedback = bodyNote;
        return true;
    }

    private void SyncActiveSlotConfig()
    {
        _config.ActiveSlotModDirs ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _config.ActiveSlotModDirs.Clear();
        foreach (var (scope, dir) in _activeTempMods) _config.ActiveSlotModDirs[scope.ToString()] = dir;
    }

    private ScopedApplySummary ApplyScopedAppearance(ModEntry mod, WardrobeApplyScope scope, string? preferredRaceCode, IReadOnlyList<VanillaItemRef>? activeItemsOverride, out string detail)
    {
        int attemptedEquipment = 0, equipped = 0, failedEquipment = 0;
        if (!_appearance.IsAvailable) { detail = "Glamourer 不可用，仅有临时贴图生效"; return default; }

        var itemsToEquip = activeItemsOverride ?? (IReadOnlyList<VanillaItemRef>?)mod.VanillaItems;
        if (scope != WardrobeApplyScope.Hair && itemsToEquip != null)
        {
            var seenItems = new HashSet<(ulong ItemId, byte Slot)>();
            foreach (var item in itemsToEquip)
            {
                if (item == null || item.ItemId == 0) continue;
                if (!IsEquipmentSlotAllowed(scope, item.EquipSlotCategory)) continue;
                if (!seenItems.Add((item.ItemId, item.EquipSlotCategory))) continue;
                attemptedEquipment++;
                if (_appearance.EquipItemOnPlayer(item.ItemId, item.EquipSlotCategory)) equipped++;
                else failedEquipment++;
            }
        }

        bool hairAttempted = false, hairApplied = false;
        int hairId = 0;
        if (scope == WardrobeApplyScope.Hair || scope == WardrobeApplyScope.OutfitSet)
        {
            hairId = ResolveHairTargetId(mod, preferredRaceCode);
            if (hairId > 0)
            {
                hairAttempted = true;
                hairApplied = _appearance.SetHairStyleOnPlayer(hairId);
            }
        }

        var parts = new List<string>();
        if (attemptedEquipment > 0) parts.Add($"Glamourer 穿戴 {equipped}/{attemptedEquipment} 件该部位原版底装");
        if (hairAttempted) parts.Add(hairApplied ? $"切换发型 #{hairId}" : $"发型 #{hairId} 切换失败");
        if (parts.Count == 0) parts.Add("该部位没有可直接穿戴的原版物品映射，贴图临时生效");
        if (failedEquipment > 0) parts.Add($"{failedEquipment} 件穿戴失败");
        detail = string.Join("，", parts);
        return new ScopedApplySummary(attemptedEquipment, equipped, hairAttempted, hairApplied);
    }

    /// <summary>严格的 scope→装备槽白名单：scope 不允许的槽位即使出现在 VanillaItems 中也绝不交给 Glamourer。</summary>
    public static bool IsEquipmentSlotAllowed(WardrobeApplyScope scope, byte equipSlotCategory) => scope switch
    {
        WardrobeApplyScope.OutfitSet => equipSlotCategory is 1 or 2 or 3 or 4 or 5 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or 14,
        WardrobeApplyScope.Head => equipSlotCategory == 3,
        WardrobeApplyScope.Body => equipSlotCategory == 4,
        WardrobeApplyScope.Hands => equipSlotCategory == 5,
        WardrobeApplyScope.Legs => equipSlotCategory == 7,
        WardrobeApplyScope.Feet => equipSlotCategory == 8,
        WardrobeApplyScope.Accessories => equipSlotCategory is 9 or 10 or 11 or 12,
        WardrobeApplyScope.Weapon => equipSlotCategory is 1 or 2 or 13 or 14,
        _ => false,
    };

    private static int ResolveHairTargetId(ModEntry mod, string? preferredRaceCode)
    {
        if (!string.IsNullOrWhiteSpace(preferredRaceCode) && mod.HairIdsByRace != null)
        {
            var race = preferredRaceCode.StartsWith("c", StringComparison.OrdinalIgnoreCase) ? preferredRaceCode : "c" + preferredRaceCode;
            foreach (var (code, ids) in mod.HairIdsByRace)
            {
                if (!string.Equals(RaceCatalog.NormalizeRaceCode(code), RaceCatalog.NormalizeRaceCode(race), StringComparison.OrdinalIgnoreCase)) continue;
                var preferred = ids?.FirstOrDefault(id => id > 0) ?? 0;
                if (preferred > 0) return preferred;
            }
        }
        if (mod.HairIds is { Count: > 0 })
        {
            var first = mod.HairIds.FirstOrDefault(id => id > 0);
            if (first > 0) return first;
        }
        if (mod.Slots == null) return 0;
        foreach (var slot in mod.Slots)
        {
            var match = HairSlotRegex.Match(slot ?? string.Empty);
            if (match.Success && int.TryParse(match.Groups[1].Value, out var id) && id > 0) return id;
        }
        return 0;
    }

    private void ScheduleReapply(ModEntry mod, WardrobeApplyScope scope, string? preferredRaceCode, List<VanillaItemRef>? activeItems)
    {
        _pendingReapply = PendingReapply.ModScoped;
        _pendingReapplyAtUtc = DateTime.UtcNow.AddMilliseconds(ReapplyDelayMs);
        _pendingMod = mod;
        _pendingScope = scope;
        _pendingPreferredRaceCode = preferredRaceCode;
        _pendingActiveItems = activeItems;
        _pendingRestoreState = null;
    }

    private string? DetectActiveItemConflicts(ModEntry mod)
    {
        if (mod.VanillaItems == null || mod.VanillaItems.Count == 0) return null;
        var targetIds = mod.VanillaItems.Where(i => i != null && i.ItemId != 0).Select(i => i.ItemId).ToHashSet<ulong>();
        if (targetIds.Count == 0) return null;

        // 只检测「当前衣橱正在同时穿戴的临时层 Mod」之间是否真正撞了同一个原版底模；
        // 不再拿 Penumbra 后台已启用的海量常驻 Mod 刷假冲突（衣橱临时层本身拥有最高优先级，会自动压过后台 Mod）。
        var activeDirs = new HashSet<string>(_activeTempMods.Values, StringComparer.OrdinalIgnoreCase);
        activeDirs.Remove(mod.DirectoryName);
        if (activeDirs.Count == 0) return null;

        var conflictNames = new List<string>();
        var sharedIds = new SortedSet<ulong>();
        foreach (var other in _indexService.GetSnapshot())
        {
            if (other == null || string.IsNullOrWhiteSpace(other.DirectoryName) || !activeDirs.Contains(other.DirectoryName)) continue;
            if (other.VanillaItems == null || other.VanillaItems.Count == 0) continue;
            bool overlap = false;
            foreach (var item in other.VanillaItems)
            {
                if (item == null || !targetIds.Contains(item.ItemId)) continue;
                overlap = true;
                sharedIds.Add(item.ItemId);
            }
            if (overlap) conflictNames.Add(string.IsNullOrWhiteSpace(other.DisplayName) ? other.DirectoryName : other.DisplayName);
        }
        if (conflictNames.Count == 0) return null;
        var ids = string.Join(",", sharedIds.Take(8));
        if (sharedIds.Count > 8) ids += "…";
        return $"与当前同时穿戴的「{string.Join("、", conflictNames.Distinct())}」存在同部位冲突（原版 ID {ids}），可能互相覆盖。";
    }

    // ===================== 正式提交 / 还原 / 450ms 补穿 =====================

    /// <summary>把当前临时试穿正式写入当前 Penumbra 合集，再移除成功提交项的临时层。</summary>
    public bool CommitTemporaryOutfit(out string feedback)
    {
        _sessionDepth++;
        try
        {
            if (_activeTempMods.Count == 0) { feedback = "当前没有可写入合集的临时试穿。"; return false; }
            if (_autoCapture.IsRunning) { feedback = "正在自动拍图，请等结束后再提交试穿。"; return false; }
            _indexService.RefreshLivePenumbraStatesAndConflicts();
            var colId = _indexService.CurrentCollectionId;
            if (colId == Guid.Empty) { feedback = "Penumbra 未连接或当前没有可用合集，无法正式写入。"; return false; }

            int committed = 0, failed = 0;
            var committedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in _activeTempMods.Values.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                _modSource.TryGetModSettings(colId, dir, out var wasEnabled, out var wasPriority, out var wasSettings);
                if (!_beforeWardrobeMods.ContainsKey(dir))
                    _beforeWardrobeMods[dir] = new ModStateBackup { Enabled = wasEnabled, Priority = wasPriority, Settings = CloneSettings(wasSettings) };

                bool ok = _modSource.TrySetModEnabled(colId, dir, true);
                int targetPriority = ResolveCommittedPriority(dir, wasPriority);
                if (ok && targetPriority != wasPriority)
                    ok = _modSource.TrySetModPriority(colId, dir, targetPriority);
                if (!ok) { failed++; _log.Warning($"[Mixwell] [衣橱散件] 正式写入合集失败：{dir} col={colId}"); continue; }
                committedDirs.Add(dir);
                committed++;
            }

            foreach (var (scope, dir) in _activeTempMods.ToList())
            {
                if (!committedDirs.Contains(dir)) continue;
                if (!_modSource.TryRemoveTemporaryModOnPlayer(dir)) _log.Warning($"[Mixwell] [衣橱散件] 已写入合集但清理临时层返回警告：{dir}");
                _activeTempMods.Remove(scope);
            }
            SyncActiveSlotConfig();
            _saveConfig();
            _modSource.RedrawSelf();
            _indexService.RefreshLivePenumbraStatesAndConflicts();
            feedback = failed == 0
                ? $"已把 {committed} 个试穿项正式写入当前 Penumbra 合集并清除临时层。"
                : $"已正式写入 {committed} 项，另有 {failed} 项失败（失败项保留临时层，详见日志）。";
            _log.Information($"[Mixwell] [衣橱散件] CommitTemporaryOutfit col={colId} committed={committed} failed={failed}");
            return failed == 0;
        }
        finally { _sessionDepth--; }
    }

    /// <summary>
    /// 为「保留穿搭」计算写入正式合集的合理优先级：不再粗暴写死 99999 霸占其他 Mod，
    /// 而是仅在存在同物品冲突时轻提至「冲突最高优先级 + 1」（并与动态提权区间兼容）。
    /// </summary>
    private int ResolveCommittedPriority(string dir, int currentPriority)
    {
        const int AbnormalPinThreshold = 50000;
        const int DefaultNormalPriority = 10;

        var snapshot = _indexService.GetSnapshot();
        ModEntry? self = null;
        if (snapshot != null)
        {
            foreach (var m in snapshot)
            {
                if (m != null && string.Equals(m.DirectoryName, dir, StringComparison.OrdinalIgnoreCase))
                {
                    self = m;
                    break;
                }
            }
        }

        var myItemIds = new HashSet<ulong>();
        if (self?.VanillaItems != null)
        {
            foreach (var item in self.VanillaItems)
                if (item != null && item.ItemId != 0) myItemIds.Add(item.ItemId);
        }

        int maxConflict = int.MinValue;
        bool hasConflict = false;
        if (snapshot != null && myItemIds.Count > 0)
        {
            foreach (var other in snapshot)
            {
                if (other == null) continue;
                if (!other.IsEnabled || string.Equals(other.DirectoryName, dir, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (other.Priority >= AbnormalPinThreshold)
                    continue;
                if (other.VanillaItems == null || other.VanillaItems.Count == 0)
                    continue;
                bool overlaps = false;
                foreach (var item in other.VanillaItems)
                {
                    if (item != null && item.ItemId != 0 && myItemIds.Contains(item.ItemId))
                    {
                        overlaps = true;
                        break;
                    }
                }
                if (!overlaps) continue;
                hasConflict = true;
                if (other.Priority > maxConflict) maxConflict = other.Priority;
            }
        }

        if (hasConflict)
        {
            if (currentPriority <= maxConflict || currentPriority >= AbnormalPinThreshold)
                return Math.Max(DefaultNormalPriority, maxConflict + 1);
            return currentPriority;
        }

        return currentPriority >= AbnormalPinThreshold ? DefaultNormalPriority : currentPriority;
    }

    /// <summary>放弃衣橱会话：清除临时层、还原提交前备份的正式合集状态，并把外观还原到试穿前。</summary>
    public bool RestoreBeforeWardrobe(out string feedback)
    {
        _sessionDepth++;
        try
        {
            bool hasSession = _activeTempMods.Count > 0 || _beforeWardrobeMods.Count > 0 || !string.IsNullOrWhiteSpace(_beforeWardrobeGlamourer);
            if (!hasSession) { feedback = "当前没有进行中的散件试穿会话。"; return false; }
            if (_autoCapture.IsRunning) { feedback = "正在自动拍图，请等结束后再还原外观。"; return false; }

            _pendingReapply = PendingReapply.None;
            _pendingReapplyAtUtc = default;
            _pendingMod = null;
            _pendingRestoreState = null;
            _presetService?.CancelPendingForWardrobe();

            int removeWarnings = RemoveAllTemporaryLayers();
            int restoreFailures = 0;
            _indexService.RefreshLivePenumbraStatesAndConflicts();
            var colId = _indexService.CurrentCollectionId;
            if (colId != Guid.Empty)
            {
                foreach (var (dir, backup) in _beforeWardrobeMods)
                {
                    bool ok = _modSource.TrySetModEnabled(colId, dir, backup.Enabled);
                    if (ok) ok = _modSource.TrySetModPriority(colId, dir, backup.Priority);
                    if (!ok) restoreFailures++;
                    if (backup.Settings != null)
                    {
                        foreach (var (group, options) in backup.Settings)
                        {
                            if (options == null || options.Count == 0) continue;
                            if (!_modSource.TrySetModSettings(colId, dir, group, options)) restoreFailures++;
                        }
                    }
                }
            }
            else if (_beforeWardrobeMods.Count > 0) restoreFailures += _beforeWardrobeMods.Count;

            _modSource.RedrawSelf();
            bool appearanceOk = true;
            if (!string.IsNullOrWhiteSpace(_beforeWardrobeGlamourer))
            {
                appearanceOk = _appearance.ApplyPlayerStateBase64(_beforeWardrobeGlamourer);
                if (appearanceOk)
                {
                    _pendingReapply = PendingReapply.RestoreFull;
                    _pendingReapplyAtUtc = DateTime.UtcNow.AddMilliseconds(ReapplyDelayMs);
                    _pendingRestoreState = _beforeWardrobeGlamourer;
                }
            }
            if (appearanceOk)
            {
                // 还原散件前外观时，同时撤销 ModAtlas 施加的临时高跟；SimpleHeels 自己的原生规则仍保留。
                _simpleHeels?.ClearOwnedOverride();
                _beforeWardrobeGlamourer = null;
                _beforeWardrobeMods.Clear();
                _history.Clear();
                _showingPrevious = false;
            }
            _indexService.RefreshLivePenumbraStatesAndConflicts();
            if (appearanceOk && restoreFailures == 0)
                feedback = removeWarnings == 0 ? "已清除临时层并把外观还原到开始试穿前。" : $"已还原外观；{removeWarnings} 个临时层清理返回警告，详见日志。";
            else if (!appearanceOk) feedback = "临时层已清除，但 Glamourer 还原外观失败；原始备份仍保留，可稍后重试。";
            else feedback = $"临时层已清除，外观已还原；{restoreFailures} 项合集原状态未能完全写回，详见日志。";
            _log.Information($"[Mixwell] [衣橱散件] RestoreBeforeWardrobe tempWarnings={removeWarnings} restoreFailures={restoreFailures} appearanceOk={appearanceOk}");
            return appearanceOk && restoreFailures == 0;
        }
        finally { _sessionDepth--; }
    }

    private int RemoveAllTemporaryLayers()
    {
        int warnings = 0;
        foreach (var dir in _activeTempMods.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (!_modSource.IsAvailable) { warnings++; continue; }
            if (!_modSource.TryRemoveTemporaryModOnPlayer(dir)) warnings++;
        }
        _activeTempMods.Clear();
        warnings += RemoveTemporaryBodyAdjustments();
        SyncActiveSlotConfig();
        _saveConfig();
        return warnings;
    }

    // ===================== 多体型识别与底模自动防冲突 =====================

    private const string UnknownBodyFamily = "Unknown";
    private const string UniversalBodyFamily = "Universal";

    private static string NormalizeBodyFamily(string? family)
    {
        if (string.IsNullOrWhiteSpace(family)) return UnknownBodyFamily;
        var trimmed = family.Trim();
        if (trimmed.Equals("Universal", StringComparison.OrdinalIgnoreCase)) return UniversalBodyFamily;
        if (trimmed.Equals("Bibo", StringComparison.OrdinalIgnoreCase)) return "Bibo";
        if (trimmed.Equals("TRE", StringComparison.OrdinalIgnoreCase)) return "TRE";
        if (trimmed.Equals("Gen3", StringComparison.OrdinalIgnoreCase)) return "Gen3";
        if (trimmed.Equals("TBSE", StringComparison.OrdinalIgnoreCase)) return "TBSE";
        return UnknownBodyFamily;
    }

    private static bool IsExplicitBodyFamily(string normalizedFamily)
        => normalizedFamily == "Bibo" || normalizedFamily == "TRE" || normalizedFamily == "Gen3" || normalizedFamily == "TBSE";

    private Guid GetCurrentCollectionId() => _modSource.GetCurrentCollection()?.Id ?? Guid.Empty;

    /// <summary>只读：当前集合中已启用且优先级最高的底模家族；没有激活底模时返回 "Unknown"。</summary>
    public string GetCurrentActiveBodyFamily()
    {
        var active = FindActiveBaseBody(GetCurrentCollectionId());
        return NormalizeBodyFamily(active?.BodyFamily);
    }

    /// <summary>
    /// 只读：判断 Mod 是否与指定底模家族兼容。
    /// 没有体型关键词(Unknown)或已支持多家族(Universal)的 Mod 视为通用；目标家族未知/通用时不限制。
    /// </summary>
    public bool IsModCompatibleWithBodyFamily(ModEntry mod, string family)
    {
        if (mod == null) return false;
        var modFamily = NormalizeBodyFamily(mod.BodyFamily);
        if (modFamily == UnknownBodyFamily || modFamily == UniversalBodyFamily) return true;

        var targetFamily = NormalizeBodyFamily(family);
        if (targetFamily == UnknownBodyFamily || targetFamily == UniversalBodyFamily) return true;
        if (string.Equals(modFamily, targetFamily, StringComparison.OrdinalIgnoreCase)) return true;

        if (mod.OptionGroups != null)
        {
            foreach (var group in mod.OptionGroups)
            {
                if (group?.Options == null) continue;
                foreach (var option in group.Options)
                {
                    if (ModIndexService.TryDetectBodyInfo(option, out var optionFamily, out _) &&
                        string.Equals(optionFamily, targetFamily, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        return false;
    }

    private bool TryGetEffectiveModState(Guid colId, string dir, out bool enabled, out int priority, out Dictionary<string, List<string>>? settings)
    {
        if (_temporaryBodyMods.TryGetValue(dir, out var temp))
        {
            enabled = temp.Enabled;
            priority = temp.Priority;
            settings = temp.Settings;
            return true;
        }
        if (colId != Guid.Empty && _modSource.TryGetModSettings(colId, dir, out var liveEnabled, out var livePriority, out var liveSettings))
        {
            enabled = liveEnabled;
            priority = livePriority;
            settings = liveSettings;
            return true;
        }
        enabled = false;
        priority = 0;
        settings = null;
        return false;
    }

    private ModEntry? FindActiveBaseBody(Guid colId)
    {
        ModEntry? best = null;
        var bestPriority = int.MinValue;
        foreach (var entry in _indexService.GetAllEntriesSnapshot())
        {
            if (entry == null || !entry.IsBaseBodyMod || string.IsNullOrWhiteSpace(entry.DirectoryName)) continue;
            if (!TryGetEffectiveModState(colId, entry.DirectoryName, out var enabled, out var priority, out _)) continue;
            if (!enabled) continue;
            if (best == null || priority > bestPriority ||
                (priority == bestPriority && string.Compare(entry.DirectoryName, best.DirectoryName, StringComparison.OrdinalIgnoreCase) < 0))
            {
                best = entry;
                bestPriority = priority;
            }
        }
        return best;
    }

    private bool EnsureBaseBodyMatches(ModEntry mod, out string bodyNote, out List<(string Dir, TemporaryBodyAdjustment? Previous)> rollback)
    {
        bodyNote = string.Empty;
        rollback = new List<(string Dir, TemporaryBodyAdjustment? Previous)>();
        if (mod == null || mod.IsBaseBodyMod) return false;

        var family = NormalizeBodyFamily(mod.BodyFamily);
        if (!IsExplicitBodyFamily(family)) return false;

        var colId = GetCurrentCollectionId();
        var active = FindActiveBaseBody(colId);
        var activeFamily = NormalizeBodyFamily(active?.BodyFamily);
        if (active != null && string.Equals(activeFamily, family, StringComparison.OrdinalIgnoreCase))
            return false;

        var allBases = new List<(ModEntry Entry, bool Enabled, int Priority)>();
        var maxEnabledPriority = int.MinValue;
        foreach (var entry in _indexService.GetAllEntriesSnapshot())
        {
            if (entry == null || !entry.IsBaseBodyMod || string.IsNullOrWhiteSpace(entry.DirectoryName)) continue;
            TryGetEffectiveModState(colId, entry.DirectoryName, out var enabled, out var priority, out _);
            allBases.Add((entry, enabled, priority));
            if (enabled && priority > maxEnabledPriority) maxEnabledPriority = priority;
        }

        var candidates = allBases
            .Where(b => string.Equals(NormalizeBodyFamily(b.Entry.BodyFamily), family, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(b => b.Enabled)
            .ThenByDescending(b => b.Priority)
            .ThenBy(b => b.Entry.DisplayName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.Entry.DirectoryName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (candidates.Count == 0) return false;

        var target = candidates[0].Entry;
        var activationPriority = maxEnabledPriority == int.MinValue ? 1 : Math.Max(1, maxEnabledPriority + 1);

        var targetSettings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (colId != Guid.Empty && _modSource.TryGetModSettings(colId, target.DirectoryName, out _, out _, out var targetLive) && targetLive != null)
            targetSettings = CloneSettings(targetLive);

        if (!_modSource.TrySetTemporaryModOnPlayer(target.DirectoryName, true, activationPriority, targetSettings))
        {
            _log.Warning($"[Mixwell] [衣橱散件] 自动启用目标底模的临时层失败：{target.DirectoryName}");
            return false;
        }
        RecordTemporaryBodyAdjustment(target.DirectoryName, new TemporaryBodyAdjustment { Enabled = true, Priority = activationPriority, Settings = targetSettings }, rollback);

        var targetPaths = new HashSet<string>(target.ReplacedGamePaths ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        if (targetPaths.Count > 0)
        {
            foreach (var (other, enabled, priority) in allBases)
            {
                if (!enabled) continue;
                if (string.Equals(other.DirectoryName, target.DirectoryName, StringComparison.OrdinalIgnoreCase)) continue;
                if (other.ReplacedGamePaths == null || other.ReplacedGamePaths.Count == 0) continue;
                if (!other.ReplacedGamePaths.Any(p => !string.IsNullOrEmpty(p) && targetPaths.Contains(p))) continue;
                if (_activeTempMods.Values.Contains(other.DirectoryName, StringComparer.OrdinalIgnoreCase)) continue;

                var otherSettings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                if (colId != Guid.Empty && _modSource.TryGetModSettings(colId, other.DirectoryName, out _, out _, out var otherLive) && otherLive != null)
                    otherSettings = CloneSettings(otherLive);

                if (_modSource.TrySetTemporaryModOnPlayer(other.DirectoryName, false, priority, otherSettings))
                    RecordTemporaryBodyAdjustment(other.DirectoryName, new TemporaryBodyAdjustment { Enabled = false, Priority = priority, Settings = otherSettings }, rollback);
                else
                    _log.Warning($"[Mixwell] [衣橱散件] 临时禁用冲突底模失败：{other.DirectoryName}");
            }
        }

        var targetName = string.IsNullOrWhiteSpace(target.DisplayName) ? target.DirectoryName : target.DisplayName;
        bodyNote = $"已自动匹配底模：{targetName}。";
        _log.Information($"[Mixwell] [衣橱散件] 自动切换底模 -> {target.DirectoryName} family={family} priority={activationPriority} previous={active?.DirectoryName ?? "none"}");
        return true;
    }

    private void RecordTemporaryBodyAdjustment(string dir, TemporaryBodyAdjustment adjustment, List<(string Dir, TemporaryBodyAdjustment? Previous)> rollback)
    {
        if (!rollback.Any(r => string.Equals(r.Dir, dir, StringComparison.OrdinalIgnoreCase)))
        {
            _temporaryBodyMods.TryGetValue(dir, out var previous);
            rollback.Add((dir, previous));
        }
        _temporaryBodyMods[dir] = adjustment;
    }

    private void RollbackTemporaryBodyAdjustments(List<(string Dir, TemporaryBodyAdjustment? Previous)>? rollback)
    {
        if (rollback == null || rollback.Count == 0) return;
        for (var i = rollback.Count - 1; i >= 0; i--)
        {
            var (dir, previous) = rollback[i];
            if (previous == null)
            {
                _modSource.TryRemoveTemporaryModOnPlayer(dir);
                _temporaryBodyMods.Remove(dir);
                continue;
            }
            if (_modSource.TrySetTemporaryModOnPlayer(dir, previous.Enabled, previous.Priority, CloneSettings(previous.Settings)))
                _temporaryBodyMods[dir] = previous;
            else
                _log.Warning($"[Mixwell] [衣橱散件] 底模临时层回滚失败：{dir}");
        }
    }

    private int RemoveTemporaryBodyAdjustments()
    {
        var warnings = 0;
        if (_temporaryBodyMods.Count == 0) return warnings;
        var protectedDirs = new HashSet<string>(_activeTempMods.Values, StringComparer.OrdinalIgnoreCase);
        foreach (var dir in _temporaryBodyMods.Keys.ToList())
        {
            if (protectedDirs.Contains(dir)) continue;
            _temporaryBodyMods.Remove(dir);
            if (!_modSource.IsAvailable) { warnings++; continue; }
            if (!_modSource.TryRemoveTemporaryModOnPlayer(dir)) warnings++;
        }
        return warnings;
    }

    private static string GetDefaultBodySubType(string family) => family switch
    {
        "Bibo" => "Bibo+",
        "TRE" => "TitanFirm",
        "Gen3" => "Gen3",
        "TBSE" => "TBSE",
        _ => string.Empty,
    };

    private static bool FillBodyOptionGroups(ModEntry mod, ModEntry? activeBase, Dictionary<string, List<string>> settings)
    {
        if (mod == null || activeBase == null || settings == null) return false;
        if (mod.OptionGroups == null || mod.OptionGroups.Count == 0) return false;

        var activeFamily = NormalizeBodyFamily(activeBase.BodyFamily);
        if (activeFamily == UnknownBodyFamily) return false;
        var activeSubType = (activeBase.BodySubType ?? string.Empty).Trim();
        var filled = false;

        foreach (var group in mod.OptionGroups)
        {
            if (group?.Options == null || group.Options.Count == 0 || string.IsNullOrWhiteSpace(group.GroupName)) continue;

            var optionHits = new List<(string Option, string Family, string SubType)>();
            foreach (var option in group.Options)
            {
                if (string.IsNullOrWhiteSpace(option)) continue;
                if (ModIndexService.TryDetectBodyInfo(option, out var optionFamily, out var optionSubType))
                    optionHits.Add((option, optionFamily, optionSubType));
            }
            if (optionHits.Count == 0) continue;

            if (settings.TryGetValue(group.GroupName, out var existing) && existing != null && existing.Count > 0)
                continue;

            string? chosen = null;
            if (activeSubType.Length > 0)
            {
                foreach (var hit in optionHits)
                {
                    if (string.Equals(hit.SubType, activeSubType, StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = hit.Option;
                        break;
                    }
                }
            }
            if (chosen == null && IsExplicitBodyFamily(activeFamily))
            {
                var sameFamily = optionHits.Where(h => string.Equals(h.Family, activeFamily, StringComparison.OrdinalIgnoreCase)).ToList();
                if (sameFamily.Count > 0)
                {
                    var defaultSubType = GetDefaultBodySubType(activeFamily);
                    foreach (var hit in sameFamily)
                    {
                        if (string.Equals(hit.SubType, defaultSubType, StringComparison.OrdinalIgnoreCase))
                        {
                            chosen = hit.Option;
                            break;
                        }
                    }
                    chosen ??= sameFamily[0].Option;
                }
            }

            if (chosen == null) continue;
            settings[group.GroupName] = new List<string> { chosen };
            filled = true;
        }
        return filled;
    }

    private void RematchActiveTemporaryClothingBodyOptions(string? skipDir)
    {
        if (_activeTempMods.Count == 0) return;
        var colId = GetCurrentCollectionId();
        var activeBase = FindActiveBaseBody(colId);
        if (activeBase == null) return;

        var snapshot = _indexService.GetAllEntriesSnapshot();
        foreach (var dir in _activeTempMods.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (string.Equals(dir, skipDir, StringComparison.OrdinalIgnoreCase)) continue;
            ModEntry? entry = null;
            foreach (var candidate in snapshot)
            {
                if (candidate != null && string.Equals(candidate.DirectoryName, dir, StringComparison.OrdinalIgnoreCase))
                {
                    entry = candidate;
                    break;
                }
            }
            if (entry == null || entry.IsBaseBodyMod) continue;

            var settings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (colId != Guid.Empty && _modSource.TryGetModSettings(colId, dir, out _, out _, out var liveSettings) && liveSettings != null)
                settings = CloneSettings(liveSettings);

            if (!FillBodyOptionGroups(entry, activeBase, settings)) continue;
            if (_modSource.TrySetTemporaryModOnPlayer(dir, true, ComputeTemporaryPriority(entry), settings))
                _log.Information($"[Mixwell] [衣橱散件] 底模变化后重匹配临时服装体型选项：{dir} -> {activeBase.BodyFamily}/{activeBase.BodySubType}");
            else
                _log.Warning($"[Mixwell] [衣橱散件] 底模变化后重匹配临时服装体型选项失败：{dir}");
        }
    }

    /// <summary>
    /// 仅针对当前真正冲突的已启用/临时试穿 Mod 计算最小够用的临时优先级（maxConflict + 1）；
    /// 无冲突时保留原优先级不动，不再硬编码 99999 大数字；撤掉临时层后原优先级完整还原。
    /// </summary>
    private int ComputeTemporaryPriority(ModEntry? mod)
    {
        if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName)) return 1;
        int basePriority = mod.Priority;
        int maxConflict = int.MinValue;
        try
        {
            var all = _indexService.GetAllEntriesSnapshot();
            if (all != null)
            {
                var tempSet = new HashSet<string>(_activeTempMods.Values, StringComparer.OrdinalIgnoreCase);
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
                    bool otherActive = other.IsEnabled || tempSet.Contains(other.DirectoryName);
                    if (!otherActive) continue;

                    bool isConflict = conflictSet.Contains(other.DirectoryName)
                                      || (itemIds.Count > 0 && other.VanillaItems != null && other.VanillaItems.Any(i => i != null && itemIds.Contains(i.ItemId)));
                    if (!isConflict) continue;

                    int otherPrio = other.Priority;
                    if (otherPrio > maxConflict) maxConflict = otherPrio;
                }
            }
        }
        catch { /* 忽略快照异常，回退原优先级 */ }

        if (maxConflict == int.MinValue || basePriority > maxConflict)
            return basePriority;
        long needed = (long)maxConflict + 1L;
        if (needed > int.MaxValue - 10) needed = int.MaxValue - 10;
        return (int)needed;
    }

    private static Dictionary<string, List<string>> CloneSettings(Dictionary<string, List<string>>? settings)
    {
        var clone = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (settings == null) return clone;
        foreach (var (group, options) in settings) clone[group] = options != null ? new List<string>(options) : new List<string>();
        return clone;
    }

    /// <summary>每帧由插件驱动：处理 450ms 后的 Glamourer 补穿/还原，以及目标持久绑定守护（最多每 1.5 秒扫描一次）。</summary>
    public void Tick()
    {
        if (_pendingReapply != PendingReapply.None && DateTime.UtcNow >= _pendingReapplyAtUtc)
        {
            var kind = _pendingReapply;
            var mod = _pendingMod;
            var scope = _pendingScope;
            var race = _pendingPreferredRaceCode;
            var activeItems = _pendingActiveItems;
            var restoreState = _pendingRestoreState;
            _pendingReapply = PendingReapply.None;
            _pendingReapplyAtUtc = default;
            _pendingMod = null;
            _pendingActiveItems = null;
            _pendingRestoreState = null;

            if (kind == PendingReapply.ModScoped && mod != null)
            {
                var summary = ApplyScopedAppearance(mod, scope, race, activeItems, out var detail);
                _log.Information($"[Mixwell] [衣橱散件] 450ms 补穿 scope={scope} mod={mod.DirectoryName} ok={summary.AllSucceeded} detail=[{detail}]");
            }
            else if (kind == PendingReapply.RestoreFull && !string.IsNullOrWhiteSpace(restoreState))
            {
                var ok = _appearance.ApplyPlayerStateBase64(restoreState);
                _log.Information($"[Mixwell] [衣橱散件] 450ms 补还原 Glamourer 外观：{ok}");
            }
        }

        TickTargetBindings();
    }

    // ===================== 目标持久绑定自动守护 =====================

    private static string BuildTargetBindingKey(TargetAppearanceBinding binding)
        => $"{binding.Id ?? string.Empty}|{binding.BoundPresetId ?? string.Empty}|{binding.BoundCardId ?? string.Empty}";

    private void ForgetAppliedTargetBinding(string? bindingId)
    {
        if (string.IsNullOrEmpty(bindingId) || _appliedTargetBindingKeys.Count == 0) return;
        var prefix = bindingId + "|";
        foreach (var entityId in _appliedTargetBindingKeys.Where(kv => kv.Value != null && kv.Value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList())
            _appliedTargetBindingKeys.Remove(entityId);
    }

    private static string ReadTargetObjectName(IGameObject obj)
    {
        try { return obj.Name?.TextValue?.Trim() ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static bool IsTargetObjectValid(IGameObject obj)
    {
        try { return obj.IsValid(); }
        catch { return false; }
    }

    /// <summary>
    /// 轻量守护：仅当存在已启用绑定时，最多每 1.5 秒遍历一次对象表（跳过索引 0 本地玩家）。
    /// 以 EntityId 记录 BindingId|BoundPresetId|BoundCardId，同一目标在视野内只应用一次；离开视野后清理，重新出现时再次生效。
    /// </summary>
    private void TickTargetBindings()
    {
        if (_objectTable == null) return;
        if (!_appearance.IsAvailable) return;
        var bindings = _config.TargetBindings;
        if (bindings == null || !bindings.Any(b => b != null && b.Enabled)) return;
        var now = DateTime.UtcNow;
        if (_lastTargetBindingScanUtc.HasValue && (now - _lastTargetBindingScanUtc.Value).TotalMilliseconds < TargetBindingScanIntervalMs) return;
        _lastTargetBindingScanUtc = now;

        int length;
        try { length = _objectTable.Length; }
        catch { return; }

        var visibleEntityIds = new HashSet<ulong>();
        for (int i = 1; i < length; i++)
        {
            IGameObject? obj;
            try { obj = _objectTable[i]; }
            catch { continue; }
            if (obj == null || obj.ObjectIndex == 0) continue;
            if (!IsTargetObjectValid(obj)) continue;
            var entityId = obj.EntityId;
            visibleEntityIds.Add(entityId);

            var name = ReadTargetObjectName(obj);
            if (name.Length == 0) continue;

            TargetAppearanceBinding? matched = null;
            foreach (var b in bindings)
            {
                if (b == null || !b.Enabled) continue;
                var targetName = (b.TargetName ?? string.Empty).Trim();
                if (targetName.Length == 0) continue;
                if (string.Equals(targetName, name, StringComparison.OrdinalIgnoreCase)) { matched = b; break; }
            }
            if (matched == null) continue;

            var key = BuildTargetBindingKey(matched);
            if (_appliedTargetBindingKeys.TryGetValue(entityId, out var appliedKey) && string.Equals(appliedKey, key, StringComparison.Ordinal))
                continue; // 同一目标在视野内只应用一次，绝不反复刷 Glamourer IPC

            var objectIndex = obj.ObjectIndex;
            ApplyTargetBindingToObject(matched, objectIndex, out var detail);
            // 无论本次成功与否都记下指纹：目标留在视野内时不重试刷屏；离开再出现或绑定变更后才再次应用。
            _appliedTargetBindingKeys[entityId] = key;
            _log.Information($"[Mixwell] [目标绑定] 自动守护 entity={entityId} object={objectIndex} binding={matched.Id} detail=[{detail}]");
        }

        // 对象离开视野（或失效）后清理记录：下次重新出现时自动再次生效。
        if (_appliedTargetBindingKeys.Count > 0)
        {
            foreach (var entityId in _appliedTargetBindingKeys.Keys.Where(id => !visibleEntityIds.Contains(id)).ToList())
                _appliedTargetBindingKeys.Remove(entityId);
        }
    }

    /// <summary>按目标名新增或覆盖持久绑定；applyNow=true 时立即对当前视野内的同名目标尝试应用一次。</summary>
    public bool AddOrUpdateTargetBinding(string targetName, string targetKind, string? presetId, string? cardId, bool applyNow, out string feedback)
    {
        _config.TargetBindings ??= new List<TargetAppearanceBinding>();
        var name = (targetName ?? string.Empty).Trim();
        if (name.Length == 0) { feedback = "目标名字不能为空。"; return false; }
        var preset = string.IsNullOrWhiteSpace(presetId) ? null : presetId.Trim();
        var card = string.IsNullOrWhiteSpace(cardId) ? null : cardId.Trim();
        if (preset == null && card == null) { feedback = $"请为「{name}」至少绑定一套搭配或一张角色卡。"; return false; }

        var existing = _config.TargetBindings.FirstOrDefault(b => b != null && string.Equals((b.TargetName ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase));
        bool created = existing == null;
        var binding = existing ?? new TargetAppearanceBinding { Id = Guid.NewGuid().ToString("N"), TargetName = name };
        binding.TargetName = name;
        binding.TargetKind = string.IsNullOrWhiteSpace(targetKind) ? "Player" : targetKind.Trim();
        if (preset != null) binding.BoundPresetId = preset;
        if (card != null) binding.BoundCardId = card;
        binding.Enabled = true;
        if (created) _config.TargetBindings.Add(binding);
        _saveConfig();
        // 绑定内容变化后清掉旧的应用指纹：视野内的目标会按新绑定重新应用一次。
        ForgetAppliedTargetBinding(binding.Id);
        _log.Information($"[Mixwell] [目标绑定] {(created ? "新增" : "更新")} binding={binding.Id} target={binding.TargetName} kind={binding.TargetKind} preset={binding.BoundPresetId ?? "-"} card={binding.BoundCardId ?? "-"}");

        feedback = $"已{(created ? "新增" : "更新")}目标「{binding.TargetName}」的持久绑定。";
        if (!applyNow) return true;
        var ok = ReapplyTargetBindingNow(binding, out var applyFeedback);
        if (!string.IsNullOrWhiteSpace(applyFeedback)) feedback += applyFeedback;
        return ok;
    }

    /// <summary>删除指定 Id 的持久绑定；已经应用到目标身上的外观不会回滚。</summary>
    public bool RemoveTargetBinding(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        _config.TargetBindings ??= new List<TargetAppearanceBinding>();
        var key = id.Trim();
        var binding = _config.TargetBindings.FirstOrDefault(b => b != null && string.Equals(b.Id, key, StringComparison.OrdinalIgnoreCase));
        if (binding == null) return false;
        _config.TargetBindings.Remove(binding);
        ForgetAppliedTargetBinding(binding.Id);
        _saveConfig();
        _log.Information($"[Mixwell] [目标绑定] 移除 binding={binding.Id} target={binding.TargetName}");
        return true;
    }

    /// <summary>启用/停用指定持久绑定；停用会清掉应用指纹，重新启用后视野内目标会再次自动生效。</summary>
    public bool ToggleTargetBinding(string id, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        _config.TargetBindings ??= new List<TargetAppearanceBinding>();
        var key = id.Trim();
        var binding = _config.TargetBindings.FirstOrDefault(b => b != null && string.Equals(b.Id, key, StringComparison.OrdinalIgnoreCase));
        if (binding == null) return false;
        if (binding.Enabled == enabled) return true;
        binding.Enabled = enabled;
        ForgetAppliedTargetBinding(binding.Id);
        _saveConfig();
        _log.Information($"[Mixwell] [目标绑定] {(enabled ? "启用" : "停用")} binding={binding.Id} target={binding.TargetName}");
        return true;
    }

    /// <summary>立即对当前视野内名字匹配的所有对象应用一次绑定（先角色卡 Customize，再套装外观）。</summary>
    public bool ReapplyTargetBindingNow(TargetAppearanceBinding binding, out string feedback)
    {
        if (binding == null) { feedback = "找不到要应用的目标绑定。"; return false; }
        var name = (binding.TargetName ?? string.Empty).Trim();
        if (name.Length == 0) { feedback = "目标绑定没有填写目标名字。"; return false; }
        if (string.IsNullOrWhiteSpace(binding.BoundPresetId) && string.IsNullOrWhiteSpace(binding.BoundCardId))
        { feedback = $"目标「{name}」还没有绑定搭配或角色卡。"; return false; }
        if (_objectTable == null) { feedback = "对象列表不可用，无法立即应用目标绑定。"; return false; }

        var matched = new List<(int ObjectIndex, ulong EntityId)>();
        int length;
        try { length = _objectTable.Length; }
        catch { feedback = "读取对象列表失败，无法立即应用目标绑定。"; return false; }
        for (int i = 1; i < length; i++)
        {
            try
            {
                var obj = _objectTable[i];
                if (obj == null || obj.ObjectIndex == 0) continue;
                if (!IsTargetObjectValid(obj)) continue;
                if (!string.Equals(ReadTargetObjectName(obj), name, StringComparison.OrdinalIgnoreCase)) continue;
                matched.Add((obj.ObjectIndex, obj.EntityId));
            }
            catch { continue; }
        }
        if (matched.Count == 0)
        {
            feedback = $"当前视野没有找到「{name}」，进入视野后会自动应用。";
            return false;
        }

        var key = BuildTargetBindingKey(binding);
        var details = new List<string>();
        int succeeded = 0;
        foreach (var (objectIndex, entityId) in matched)
        {
            var ok = ApplyTargetBindingToObject(binding, objectIndex, out var detail);
            if (ok) { _appliedTargetBindingKeys[entityId] = key; succeeded++; }
            details.Add(detail);
        }
        feedback = matched.Count == 1
            ? details[0]
            : (succeeded == matched.Count ? $"已对 {matched.Count} 个匹配目标应用绑定：" : $"已对 {matched.Count} 个匹配目标尝试应用绑定，成功 {succeeded} 个：") + string.Join(" ", details);
        return succeeded == matched.Count;
    }

    /// <summary>把一条绑定的两部分按顺序应用到指定目标：先 BoundCardId 的 Customize，再 BoundPresetId 的套装外观。</summary>
    private bool ApplyTargetBindingToObject(TargetAppearanceBinding binding, int objectIndex, out string feedback)
    {
        var targetName = string.IsNullOrWhiteSpace(binding.TargetName) ? $"目标 #{objectIndex}" : binding.TargetName.Trim();
        var applied = new List<string>();
        var failed = new List<string>();
        bool attempted = false;
        try
        {
            // 先应用角色卡 Customize（含/不含发型由角色卡自身决定）；不经过 ApplyCharacterCard，避免改写本机玩家的 ActiveCharacterCardId 与反复保存配置。
            var cardId = binding.BoundCardId?.Trim();
            if (!string.IsNullOrEmpty(cardId))
            {
                attempted = true;
                var card = _config.CharacterCards?.FirstOrDefault(c => c != null && string.Equals(c.Id, cardId, StringComparison.OrdinalIgnoreCase));
                if (card == null) failed.Add($"角色卡「{cardId}」不存在");
                else if (string.IsNullOrWhiteSpace(card.CustomizeJson)) failed.Add($"角色卡「{card.Name}」没有 Customize 数据");
                else if (!_appearance.IsAvailable) failed.Add("Glamourer 未连接，角色卡未应用");
                else
                {
                    var ok = _appearance.ApplyCustomizeJson(card.CustomizeJson, card.IncludeHair, objectIndex);
                    if (ok) applied.Add($"角色卡「{card.Name}」"); else failed.Add($"角色卡「{card.Name}」应用失败");
                    _log.Information($"[Mixwell] [目标绑定] card binding={binding.Id} card={card.Id} object={objectIndex} ok={ok}");
                }
            }

            // 再应用套装外观（Glamourer 快照，只作用于目标 objectIndex）。
            var presetId = binding.BoundPresetId?.Trim();
            if (!string.IsNullOrEmpty(presetId))
            {
                attempted = true;
                var preset = _config.Presets?.FirstOrDefault(p => p != null && string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
                if (preset == null) failed.Add($"搭配「{presetId}」不存在");
                else if (ApplyPresetToObject(preset, objectIndex, out var presetFeedback)) applied.Add($"搭配「{preset.Name}」");
                else failed.Add($"搭配「{preset.Name}」应用失败" + (string.IsNullOrWhiteSpace(presetFeedback) ? string.Empty : $"（{presetFeedback}）"));
            }
        }
        catch (Exception ex)
        {
            failed.Add("异常：" + ex.Message);
            _log.Warning($"[Mixwell] [目标绑定] 应用异常 binding={binding.Id} object={objectIndex}: {ex.Message}");
        }

        if (!attempted) { feedback = $"目标「{targetName}」还没有绑定搭配或角色卡，未应用。"; return false; }
        if (failed.Count == 0)
        {
            feedback = $"已向「{targetName}」（#{objectIndex}）应用：{string.Join(" + ", applied)}。";
            return true;
        }
        var parts = new List<string>();
        if (applied.Count > 0) parts.Add("成功：" + string.Join(" + ", applied));
        parts.Add("未成功：" + string.Join("；", failed));
        feedback = $"向「{targetName}」（#{objectIndex}）应用绑定时出现问题（{string.Join("；", parts)}）。";
        return false;
    }

    // ===================== 两层职业套装绑定 / 武器 =====================

    /// <summary>严格 单独绑定(BoundJobIds) > 职能组(BoundRoleGroups) > 全职业("All")；同级取配置顺序第一套。</summary>
    public ModPreset? ResolvePresetForJob(uint jobId)
    {
        if (jobId == 0) return null;
        var presets = _config.Presets ?? new List<ModPreset>();
        foreach (var preset in presets)
            if (preset?.BoundJobIds != null && preset.BoundJobIds.Contains(jobId)) return preset;
        var role = _indexService.Jobs?.GetRoleGroup(jobId);
        if (!string.IsNullOrWhiteSpace(role) && !string.Equals(role, JobCatalog.UnknownRoleGroup, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var preset in presets)
                if (preset?.BoundRoleGroups != null && preset.BoundRoleGroups.Any(g => string.Equals(g, role, StringComparison.OrdinalIgnoreCase))) return preset;
        }
        foreach (var preset in presets)
            if (preset?.BoundRoleGroups != null && preset.BoundRoleGroups.Any(g => string.Equals(g, JobCatalog.AllRoleGroup, StringComparison.OrdinalIgnoreCase))) return preset;
        return null;
    }

    public bool BindWeaponToJob(uint jobId, string modDir, out string feedback)
    {
        if (jobId == 0) { feedback = "无效的职业 ID。"; return false; }
        var jobs = _indexService.Jobs;
        if (jobs != null && !jobs.IsValidJob(jobId)) { feedback = $"职业 ID {jobId} 不在当前 33 个有效职业目录中。"; return false; }
        if (string.IsNullOrWhiteSpace(modDir)) { feedback = "请选择一个武器 Mod 再绑定。"; return false; }
        var key = modDir.Trim();
        ModEntry? found = null;
        foreach (var entry in _indexService.GetAllEntriesSnapshot())
        {
            if (string.Equals(entry.DirectoryName, key, StringComparison.OrdinalIgnoreCase) || string.Equals(entry.FullPath, key, StringComparison.OrdinalIgnoreCase)) { found = entry; break; }
        }
        if (found == null) { feedback = $"找不到 Mod「{key}」，请先刷新图库索引。"; return false; }

        _config.JobWeaponBindings ??= new Dictionary<uint, string>();
        _config.JobWeaponBindings[jobId] = found.DirectoryName;
        _saveConfig();
        var jobName = jobs?.GetJobName(jobId) ?? jobId.ToString();
        var display = string.IsNullOrWhiteSpace(found.DisplayName) ? found.DirectoryName : found.DisplayName;
        feedback = $"已将武器「{display}」绑定到 {jobName}。";
        _log.Information($"[Mixwell] [衣橱散件] BindWeaponToJob job={jobId} mod={found.DirectoryName}");
        return true;
    }

    public bool BindWeaponToJob(uint jobId, string modDir) => BindWeaponToJob(jobId, modDir, out _);

    public bool UnbindWeaponForJob(uint jobId, out string feedback)
    {
        _config.JobWeaponBindings ??= new Dictionary<uint, string>();
        if (!_config.JobWeaponBindings.Remove(jobId)) { feedback = $"职业 ID {jobId} 当前没有绑定武器。"; return false; }
        _saveConfig();
        var jobName = _indexService.Jobs?.GetJobName(jobId) ?? jobId.ToString();
        feedback = $"已解除 {jobName} 的武器绑定（不影响已挂载的外观）。";
        _log.Information($"[Mixwell] [衣橱散件] UnbindWeaponForJob job={jobId}");
        return true;
    }

    public bool UnbindWeaponForJob(uint jobId) => UnbindWeaponForJob(jobId, out _);

    /// <summary>取当前职业绑定的武器 Mod 并叠加到 Weapon 临时槽位；切职业自动换装与 UI 都走这里。</summary>
    public bool ApplyBoundWeaponForJob(uint jobId, out string feedback)
    {
        _config.JobWeaponBindings ??= new Dictionary<uint, string>();
        if (!_config.JobWeaponBindings.TryGetValue(jobId, out var dir) || string.IsNullOrWhiteSpace(dir)) { feedback = "当前职业没有绑定武器。"; return false; }
        ModEntry? mod = null;
        foreach (var entry in _indexService.GetAllEntriesSnapshot())
            if (string.Equals(entry.DirectoryName, dir, StringComparison.OrdinalIgnoreCase)) { mod = entry; break; }
        if (mod == null) { feedback = $"当前职业绑定的武器 Mod「{dir}」已不在图库索引中。"; return false; }
        bool previous = _preserveFreshPresetReapply;
        _preserveFreshPresetReapply = true;
        bool ok;
        string applyFeedback;
        string? conflict;
        try { ok = ApplyModInScope(mod, WardrobeApplyScope.Weapon, null, out applyFeedback, out conflict); }
        finally { _preserveFreshPresetReapply = previous; }
        feedback = applyFeedback + (conflict != null ? " 注意：" + conflict : string.Empty);
        return ok;
    }

    // ===================== OC 角色卡 / 预设套用到目标 =====================

    public CharacterCard? SaveCurrentCharacterCard(string name, string? note, out string feedback)
        => SaveCurrentCharacterCard(name, note, true, null, out feedback);

    public CharacterCard? SaveCurrentCharacterCard(string name, string? note, bool includeHair, out string feedback)
        => SaveCurrentCharacterCard(name, note, includeHair, null, out feedback);

    /// <summary>保存当前角色的 Customize（肤色/瞳色/发色/唇色/妆色等）为 OC 角色卡；不改动原外观。</summary>
    public CharacterCard? SaveCurrentCharacterCard(string name, string? note, bool includeHair, string? coverImagePath, out string feedback, string? customizePlusProfileId = null, string? customizePlusProfileName = null)
    {
        name = (name ?? string.Empty).Trim();
        if (name.Length == 0) { feedback = "请先给这张角色卡起个名字。"; return null; }
        if (name.Length > 40) name = name[..40];
        if (!_appearance.IsAvailable) { feedback = "Glamourer 未连接，无法读取当前角色外观。"; return null; }
        var customize = _appearance.CaptureCustomizeJson(0);
        if (string.IsNullOrWhiteSpace(customize)) { feedback = "没能读取当前角色的 Customize，请确认已登录角色。"; return null; }

        string raceCode;
        string raceName;
        if (RaceCatalog.TryGetRaceCodeFromCustomizeJson(customize, out var parsed) && RaceCatalog.TryGetRaceName(parsed, out raceName))
        {
            raceCode = RaceCatalog.NormalizeRaceCode(parsed);
        }
        else
        {
            var fallbackCode = RaceCatalog.GetCurrentRaceCode(_objectTable);
            if (!string.IsNullOrWhiteSpace(fallbackCode) && fallbackCode != RaceCatalog.UnknownRaceName && RaceCatalog.TryGetRaceName(fallbackCode, out raceName))
                raceCode = RaceCatalog.NormalizeRaceCode(fallbackCode);
            else
            {
                raceCode = string.Empty;
                raceName = RaceCatalog.UnknownRaceName;
            }
        }

        var card = new CharacterCard
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Note = (note ?? string.Empty).Trim(),
            RaceCode = raceCode,
            RaceDisplayName = raceName,
            CustomizeJson = customize,
            IncludeHair = includeHair,
            CoverImagePath = string.IsNullOrWhiteSpace(coverImagePath) ? string.Empty : coverImagePath.Trim(),
            IsFavorite = false,
            CreatedAtUtc = DateTime.UtcNow,
            CustomizePlusProfileId = (customizePlusProfileId ?? string.Empty).Trim(),
            CustomizePlusProfileName = (customizePlusProfileName ?? string.Empty).Trim(),
        };
        _config.CharacterCards ??= new List<CharacterCard>();
        _config.CharacterCards.Insert(0, card);
        _saveConfig();
        feedback = $"已保存 OC 角色卡「{card.Name}」（{card.RaceDisplayName}）。";
        _log.Information($"[Mixwell] [衣橱散件] SaveCurrentCharacterCard id={card.Id} race={card.RaceCode} includeHair={includeHair}");
        return card;
    }

    /// <summary>仅在应用到自身时联动绑定身材；只关闭 ModAtlas 自己启用的旧预设，不误伤用户手动/其他插件的身材。</summary>
    private string ApplyBoundCustomizeProfile(CharacterCard card)
    {
        if (string.IsNullOrWhiteSpace(card.CustomizePlusProfileId))
        {
            if (!_modAtlasEnabledCustomizeProfileId.HasValue) return string.Empty;
            if (_customizePlus?.IsAvailable != true)
                return " Customize+ 未启用，上一张角色卡的 Customize+ 身材未关闭。";
            if (!_customizePlus.TryDisableProfile(_modAtlasEnabledCustomizeProfileId.Value))
                return " 上一张角色卡的 Customize+ 身材未能关闭，请手动检查。";
            _modAtlasEnabledCustomizeProfileId = null;
            return " 已关闭上一张角色卡的 Customize+ 身材。";
        }
        if (_customizePlus?.IsAvailable != true) return " Customize+ 未启用，身材未切换。";
        if (!Guid.TryParse(card.CustomizePlusProfileId.Trim(), out var newId) || newId == Guid.Empty)
            return " 绑定的 Customize+ 身材 ID 无效，未切换身材。";

        var previous = _modAtlasEnabledCustomizeProfileId;
        if (previous.HasValue && previous.Value != newId)
        {
            if (!_customizePlus.TryDisableProfile(previous.Value))
                return " 上一个 Customize+ 身材未能关闭，为避免叠加未启用新身材。";
            _modAtlasEnabledCustomizeProfileId = null;
        }
        if (!_customizePlus.TryEnableProfile(newId))
        {
            if (previous.HasValue && previous.Value != newId) _modAtlasEnabledCustomizeProfileId = null;
            return " Customize+ 身材预设启用失败。";
        }
        _modAtlasEnabledCustomizeProfileId = newId;
        var name = string.IsNullOrWhiteSpace(card.CustomizePlusProfileName) ? newId.ToString("D") : card.CustomizePlusProfileName;
        return $" 已联动 Customize+ 身材「{name}」。";
    }

    public bool ApplyCharacterCard(CharacterCard card, int objectIndex, out string feedback)
    {
        if (card == null || string.IsNullOrWhiteSpace(card.Id)) { feedback = "找不到这张角色卡。"; return false; }
        if (string.IsNullOrWhiteSpace(card.CustomizeJson)) { feedback = "这张旧角色卡没有 Customize 数据，无法应用。"; return false; }
        if (objectIndex < 0) { feedback = "无效的目标对象索引。"; return false; }
        if (!_appearance.IsAvailable) { feedback = "Glamourer 未连接，无法应用角色卡。"; return false; }
        var ok = _appearance.ApplyCustomizeJson(card.CustomizeJson, card.IncludeHair, objectIndex);
        if (!ok) { feedback = $"应用 OC 角色卡「{card.Name}」失败，详见日志。"; return false; }
        if (objectIndex == 0)
        {
            _config.ActiveCharacterCardId = card.Id;
            _saveConfig();
        }
        var cplusNote = objectIndex == 0 ? ApplyBoundCustomizeProfile(card) : string.Empty;
        feedback = objectIndex == 0
            ? $"已应用 OC 角色卡「{card.Name}」" + (card.IncludeHair ? "（含发型）。" : "（保留当前发型）。") + cplusNote
            : $"已把 OC 角色卡「{card.Name}」应用到目标 #{objectIndex}。";
        _log.Information($"[Mixwell] [衣橱散件] ApplyCharacterCard id={card.Id} object={objectIndex} includeHair={card.IncludeHair}");
        return true;
    }

    public bool ApplyCharacterCard(CharacterCard card, out string feedback) => ApplyCharacterCard(card, 0, out feedback);

    public bool DeleteCharacterCard(CharacterCard card, out string feedback) => DeleteCharacterCard(card?.Id ?? string.Empty, out feedback);

    public bool DeleteCharacterCard(string cardId, out string feedback)
    {
        _config.CharacterCards ??= new List<CharacterCard>();
        var found = _config.CharacterCards.FirstOrDefault(c => string.Equals(c.Id, cardId, StringComparison.OrdinalIgnoreCase));
        if (found == null) { feedback = "找不到要删除的角色卡。"; return false; }
        _config.CharacterCards.Remove(found);
        if (string.Equals(_config.ActiveCharacterCardId, found.Id, StringComparison.OrdinalIgnoreCase)) _config.ActiveCharacterCardId = string.Empty;
        _saveConfig();
        feedback = $"已删除 OC 角色卡「{found.Name}」，当前角色外观未改动。";
        return true;
    }

    /// <summary>把整套搭配的 Glamourer 外观快照应用到指定目标（ObjectIndex=0 时等同整套一键换装）。</summary>
    public bool ApplyPresetToObject(ModPreset preset, int objectIndex, out string feedback)
    {
        if (preset == null || string.IsNullOrWhiteSpace(preset.Id)) { feedback = "找不到这套搭配。"; return false; }
        if (objectIndex < 0) { feedback = "无效的目标对象索引。"; return false; }
        if (objectIndex == 0 && _presetService != null) return _presetService.ApplyPreset(preset, out feedback);
        if (string.IsNullOrWhiteSpace(preset.GlamourerStateBase64)) { feedback = "这套旧记录没有完整外观快照，无法应用到目标。"; return false; }
        if (!_appearance.IsAvailable) { feedback = "Glamourer 未连接，无法把搭配外观应用到目标。"; return false; }
        var ok = _appearance.ApplyPlayerStateBase64Partial(preset.GlamourerStateBase64, preset.IncludeWeapon, objectIndex);
        feedback = ok
            ? $"已把「{preset.Name}」的外观应用到目标 #{objectIndex}" + (preset.IncludeWeapon ? "（含武器）。" : "（保留目标当前武器）。")
            : $"把「{preset.Name}」应用到目标 #{objectIndex} 失败，详见日志。";
        _log.Information($"[Mixwell] [衣橱散件] ApplyPresetToObject preset={preset.Id} object={objectIndex} includeWeapon={preset.IncludeWeapon} ok={ok}");
        return ok;
    }

    /// <summary>被动身体/空调排查结果（用于试穿或切预设后暖黄提示与一键修复）。</summary>
    public sealed class PassiveCheckIssue
    {
        public string Message { get; init; } = string.Empty;
        public string FixLabel { get; init; } = string.Empty;
        public string? SuggestedModDir { get; init; }
        public bool NeedsEnableDynamicPriority { get; init; }
    }

    public PassiveCheckIssue? DiagnosePassiveIssuesForMod(ModEntry? mod, WardrobeApplyScope scope)
    {
        if (mod == null || scope == WardrobeApplyScope.Hair || scope == WardrobeApplyScope.Weapon)
            return null;
        return DiagnosePassiveIssuesCore(new[] { mod });
    }

    public PassiveCheckIssue? DiagnoseCurrentEnabledClothingIssues()
    {
        var snapshot = _indexService.GetAllEntriesSnapshot();
        if (snapshot == null || snapshot.Count == 0) return null;
        var activeTempDirs = new HashSet<string>(_activeTempMods.Values, StringComparer.OrdinalIgnoreCase);
        var enabledClothing = snapshot
            .Where(m => m != null && !m.IsBaseBodyMod && IsClothingRelatedMod(m)
                        && (m.IsEnabled || activeTempDirs.Contains(m.DirectoryName)))
            .ToList();
        return DiagnosePassiveIssuesCore(enabledClothing);
    }

    public PassiveCheckIssue? DiagnosePassiveIssuesForPreset(ModPreset? preset)
    {
        if (preset == null) return null;
        var snapshot = _indexService.GetAllEntriesSnapshot();
        if (snapshot == null || snapshot.Count == 0) return null;

        var targetMods = new List<ModEntry>();
        if (preset.EnabledMods is { Count: > 0 })
        {
            var byDir = snapshot
                .Where(m => m != null && !string.IsNullOrWhiteSpace(m.DirectoryName))
                .ToDictionary(m => m.DirectoryName, StringComparer.OrdinalIgnoreCase);
            foreach (var item in preset.EnabledMods)
            {
                if (item != null && item.Enabled && !string.IsNullOrWhiteSpace(item.ModDir) && byDir.TryGetValue(item.ModDir, out var m))
                    targetMods.Add(m);
            }
        }
        else
        {
            // 纯 Glamourer 预设：检查当前集合中处于启用状态的服装 Mod
            foreach (var m in snapshot)
            {
                if (m != null && m.IsEnabled && !m.IsBaseBodyMod && IsClothingRelatedMod(m))
                    targetMods.Add(m);
            }
        }
        return DiagnosePassiveIssuesCore(targetMods);
    }

    public bool TryApplyPassiveIssueFix(PassiveCheckIssue? issue, out string feedback)
    {
        if (issue == null) { feedback = "当前没有需要修复的问题。"; return false; }

        if (!string.IsNullOrWhiteSpace(issue.SuggestedModDir))
        {
            if (!_modSource.IsAvailable) { feedback = "Penumbra 未连接，无法自动启用素体。"; return false; }
            var colId = _indexService.CurrentCollectionId;
            if (colId == Guid.Empty) { feedback = "当前没有可用的 Penumbra 合集。"; return false; }
            if (!_modSource.TrySetModEnabled(colId, issue.SuggestedModDir, true))
            {
                feedback = $"自动启用「{issue.SuggestedModDir}」失败，请前往 Penumbra 手动启用。";
                return false;
            }
            _modSource.RedrawSelf();
            _indexService.RefreshLivePenumbraStatesAndConflicts();
            feedback = $"已自动启用基础素体「{issue.SuggestedModDir}」并刷新人物。";
            _log.Information($"[Mixwell] [被动排查] {feedback}");
            return true;
        }

        if (issue.NeedsEnableDynamicPriority)
        {
            _config.DynamicPriority.Enabled = true;
            _saveConfig();
            _modSource.RedrawSelf();
            _indexService.RefreshLivePenumbraStatesAndConflicts();
            feedback = "已开启「动态提权」，后续试穿或换装将自动处理覆盖冲突。";
            _log.Information($"[Mixwell] [被动排查] {feedback}");
            return true;
        }

        feedback = "请按提示前往 Penumbra 检查对应 Mod。";
        return false;
    }

    private PassiveCheckIssue? DiagnosePassiveIssuesCore(IEnumerable<ModEntry> targetMods)
    {
        // 必须读取全库快照（包含纯底层素体 Mod），不能受「仅收录可试穿」显示开关过滤！
        var snapshot = _indexService.GetAllEntriesSnapshot();
        if (snapshot == null || snapshot.Count == 0) return null;

        var activeTempDirs = new HashSet<string>(_activeTempMods.Values, StringComparer.OrdinalIgnoreCase);
        var activeBaseBodies = new List<ModEntry>();
        var activeBodyFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in snapshot)
        {
            if (m == null || string.IsNullOrWhiteSpace(m.BodyFamily)) continue;
            if (string.Equals(m.BodyFamily, "Unknown", StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.BodyFamily, "Universal", StringComparison.OrdinalIgnoreCase))
                continue;
            bool isActive = m.IsEnabled || activeTempDirs.Contains(m.DirectoryName);
            if (!isActive) continue;
            if (m.IsBaseBodyMod)
            {
                activeBaseBodies.Add(m);
                activeBodyFamilies.Add(m.BodyFamily);
            }
            else if (ProvidesBodyResource(m))
            {
                // 兼容官方 Bibo+ / YAB / Rue 等带贴图或内衣的完整素体包（虽非“纯底模”，但已实际提供该族素体）
                activeBodyFamilies.Add(m.BodyFamily);
            }
        }

        // 1. 检查：服装要求的素体族在当前集合里是否有对应启用中的基础素体
        foreach (var m in targetMods)
        {
            if (m == null || m.IsBaseBodyMod || !IsClothingRelatedMod(m)) continue;
            if (string.IsNullOrWhiteSpace(m.BodyFamily)
                || string.Equals(m.BodyFamily, "Unknown", StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.BodyFamily, "Universal", StringComparison.OrdinalIgnoreCase))
                continue;

            // 衣服本身自带身体模型/材质或当前集合已有任意启用中的同族素体包，均不误报
            if (ProvidesBodyResource(m) || activeBodyFamilies.Contains(m.BodyFamily))
                continue;

            // 先找严格 IsBaseBodyMod，找不到再兜底找含该素体族名且含 body/base/素体关键词的 Mod
            var candidate = snapshot
                .Where(b => b != null
                            && string.Equals(b.BodyFamily, m.BodyFamily, StringComparison.OrdinalIgnoreCase)
                            && (b.IsBaseBodyMod || LooksLikeBodyPack(b)))
                .OrderByDescending(b => b.IsBaseBodyMod ? 1 : 0)
                .ThenByDescending(b => b.DisplayName.Contains("Base", StringComparison.OrdinalIgnoreCase)
                                     || b.DisplayName.Contains("Body", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenByDescending(b => b.Priority)
                .FirstOrDefault();

            string modLabel = string.IsNullOrWhiteSpace(m.DisplayName) ? m.DirectoryName : m.DisplayName;
            string candLabel = candidate == null ? string.Empty
                : (string.IsNullOrWhiteSpace(candidate.DisplayName) ? candidate.DirectoryName : candidate.DisplayName);
            return new PassiveCheckIssue
            {
                Message = candidate != null
                    ? $"「{modLabel}」需要 {m.BodyFamily} 素体，但当前集合未启用 {m.BodyFamily} 基础素体（可能导致身体消失）。"
                    : $"「{modLabel}」需要 {m.BodyFamily} 素体，但 Mod 库中未找到 {m.BodyFamily} 基础素体（可能导致身体消失）。",
                FixLabel = candidate != null ? $"一键启用 {candLabel}" : string.Empty,
                SuggestedModDir = candidate?.DirectoryName,
            };
        }

        // 2. 检查：未开启「动态提权」，且同时启用了多个素体底座或目标 Mod 被覆盖
        if (!_config.DynamicPriority.Enabled)
        {
            int distinctBodyFamilies = activeBaseBodies
                .Select(b => b.BodyFamily)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            bool hasShadowed = targetMods.Any(m => m != null && m.IsShadowedByConflict)
                               || activeBaseBodies.Any(b => b.IsShadowedByConflict);
            if (distinctBodyFamilies >= 2 || hasShadowed)
            {
                return new PassiveCheckIssue
                {
                    Message = "未开启「动态提权」，且当前集合存在多素体或 Mod 覆盖冲突（可能导致身体消失或效果不生效）。",
                    FixLabel = "一键开启动态提权",
                    NeedsEnableDynamicPriority = true,
                };
            }
        }

        return null;
    }

    private static bool ProvidesBodyResource(ModEntry mod)
    {
        if (LooksLikeBodyPack(mod)) return true;
        if (mod.ReplacedGamePaths != null)
        {
            foreach (var p in mod.ReplacedGamePaths)
            {
                if (string.IsNullOrEmpty(p)) continue;
                if (p.Contains("/obj/body/", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("_bibo.", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("bibo", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    private static bool LooksLikeBodyPack(ModEntry mod)
    {
        string text = $"{mod.DisplayName} {mod.DirectoryName}";
        if (text.Contains("body", StringComparison.OrdinalIgnoreCase)
            || text.Contains("base", StringComparison.OrdinalIgnoreCase)
            || text.Contains("素体", StringComparison.Ordinal)
            || text.Contains("底座", StringComparison.Ordinal))
            return true;
        if (mod.ReplacedGamePaths != null)
        {
            foreach (var p in mod.ReplacedGamePaths)
            {
                if (!string.IsNullOrEmpty(p) && p.Contains("/obj/body/", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    private static bool IsClothingRelatedMod(ModEntry mod)
    {
        if (mod.Categories == null || mod.Categories.Count == 0) return false;
        foreach (var cat in mod.Categories)
        {
            if (cat is "上衣" or "下装" or "套装" or "手部" or "脚部" or "头部" or "饰品")
                return true;
        }
        return false;
    }

    public void Dispose()
    {
        _pendingReapply = PendingReapply.None;
        _appliedTargetBindingKeys.Clear();
        if (_activeTempMods.Count > 0 || _beforeWardrobeMods.Count > 0 || !string.IsNullOrWhiteSpace(_beforeWardrobeGlamourer))
        {
            try { RestoreBeforeWardrobe(out _); }
            catch (Exception ex) { _log.Debug($"[Mixwell] [衣橱散件] Dispose 还原警告：{ex.Message}"); }
        }
        // 即便 Glamourer 还原失败，也撤销我们注册的高跟覆盖，不把临时偏移留给其他插件。
        _simpleHeels?.ClearOwnedOverride();
        // 即便 Glamourer 还原失败，也尽最大努力不把 ModAtlas 的临时层留在游戏里。
        if (_activeTempMods.Count > 0 && _modSource.IsAvailable)
        {
            foreach (var dir in _activeTempMods.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList()) _modSource.TryRemoveTemporaryModOnPlayer(dir);
            _activeTempMods.Clear();
            RemoveTemporaryBodyAdjustments();
            SyncActiveSlotConfig();
        }
    }
}
