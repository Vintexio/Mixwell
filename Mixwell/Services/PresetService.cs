using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;

namespace ModAtlas.Services;

/// <summary>
/// 整套搭配衣橱：保存/穿搭由本服务统一调度 Penumbra 与 Glamourer，散件试穿开始或结束时交还会话。
/// Glamourer 在 Penumbra 重绘后 450ms 补穿，避开 AutoDesigns 的回写窗口。
/// </summary>
public sealed class PresetService : IDisposable
{
    private const int GlamourerReapplyDelayMs = 450;
    private readonly Configuration _config;
    private readonly IModSourceAdapter _modSource;
    private readonly IAppearanceAdapter _appearance;
    private readonly ModIndexService _indexService;
    private readonly PreviewCacheService _previewCache;
    private readonly AutoCaptureService _autoCapture;
    private readonly IPluginLog _log;
    private readonly Action _saveConfig;
    private WardrobeSlotService? _wardrobe;
    public void AttachWardrobe(WardrobeSlotService wardrobe) => _wardrobe = wardrobe;

    private sealed class ModStateBackup
    {
        public bool Enabled { get; init; }
        public int Priority { get; init; }
        public Dictionary<string, List<string>> Settings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, ModStateBackup> _originalMods = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _outfitCategories = new(StringComparer.OrdinalIgnoreCase)
        { "服装", "套装", "发型", "饰品", "武器", "体型/皮肤", "捏脸/妆容" };

    private string? _originalGlamourerBase64;
    private string? _activePresetId;
    private string? _pendingApplyBase64;
    private DateTime _pendingApplyAtUtc;
    private bool _pendingIncludeWeapon;
    private int _pendingApplyObjectIndex;
    private string? _pendingRestoreBase64;
    private DateTime _pendingRestoreAtUtc;
    private string? _capturePresetId;
    private string? _latestActiveTweakBase64;
    private DateTime _lastTweakCaptureUtc = DateTime.MinValue;
    private string? _unsavedTweakDraftBase64;
    private string? _unsavedTweakDraftPresetName;
    private DateTime _captureAfterUtc;

    // 切职业自动换装：首次登录只记基线，变更后 600ms 防抖再应用。
    private const int JobSwitchDebounceMs = 600;
    private readonly IObjectTable? _objectTable;
    private uint _lastObservedJobId;
    private uint _pendingJobSwitchId;
    private DateTime? _pendingJobSwitchAtUtc;
    private DateTime _lastAutomationReapplyUtc = DateTime.MinValue;
    private readonly Queue<DateTime> _automationReapplyHistory = new();
    public bool IsGlaOutfitImportPreviewing { get; private set; }
    private string? _preOutfitImportBase64;
    private readonly List<string> _outfitImportTempMods = new();

    /// <summary>自动换装完成后由组合根叠加当前职业绑定的武器（不参与手动整套还原）。</summary>
    public Action<uint>? AfterAutoPresetApplied { get; set; }

    public string? ActivePresetId => _activePresetId;
    public bool HasActiveOutfit => _activePresetId != null;
    public bool HasActivePresetTweak { get; private set; }
    public bool HasUnsavedTweakDraft => !string.IsNullOrWhiteSpace(_unsavedTweakDraftBase64);
    public string? UnsavedTweakDraftPresetName => _unsavedTweakDraftPresetName;
    public bool HasOriginalBackup => !string.IsNullOrWhiteSpace(_originalGlamourerBase64);
    private int _temporaryOutfitDepth;

    /// <summary>
    /// 正在同步切换 Penumbra/Glamourer，或已切完 Penumbra、正在等待 450ms 补穿 Glamourer。
    /// 同步阶段必须也算「占用中」，自动提权才会在整套换装/还原/交还会话时让路。
    /// </summary>
    public bool IsApplying => _temporaryOutfitDepth > 0 || _pendingApplyBase64 != null;
    public bool HideUiForCapture => _capturePresetId != null;
    public string? CapturingPresetId => _capturePresetId;
    public string NoticeMessage { get; private set; } = string.Empty;
    public bool NoticeIsWarning { get; private set; }
    public int NoticeVersion { get; private set; }

    private readonly SimpleHeelsAdapter? _simpleHeels;
    private readonly GearsetSwitcherService? _gearset;
    private bool _captureHidHud;

    public PresetService(
        Configuration config,
        IModSourceAdapter modSource,
        IAppearanceAdapter appearance,
        ModIndexService indexService,
        PreviewCacheService previewCache,
        AutoCaptureService autoCapture,
        IPluginLog log,
        Action saveConfig,
        IObjectTable? objectTable = null,
        SimpleHeelsAdapter? simpleHeels = null,
        GearsetSwitcherService? gearset = null)
    {
        _config = config;
        _modSource = modSource;
        _appearance = appearance;
        _indexService = indexService;
        _previewCache = previewCache;
        _autoCapture = autoCapture;
        _log = log;
        _saveConfig = saveConfig;
        _objectTable = objectTable;
        _simpleHeels = simpleHeels;
        _gearset = gearset;
    }

    private void EnsureCaptureHudHidden()
    {
        if (!_config.AutoHideGameHudOnCapture || _gearset == null || _captureHidHud) return;
        try { _captureHidHud = _gearset.EnsureHudHidden(); } catch { _captureHidHud = false; }
    }

    private void RestoreCaptureHudIfNeeded()
    {
        if (!_captureHidHud) return;
        try { _gearset?.RestoreHud(); } catch { }
        _captureHidHud = false;
    }

    public bool IsWearingPreset(string id) => _activePresetId != null && string.Equals(_activePresetId, id, StringComparison.OrdinalIgnoreCase);

    private void Notify(string message, bool warning)
    {
        NoticeMessage = message;
        NoticeIsWarning = warning;
        NoticeVersion++;
        _log.Information($"[Mixwell] [衣橱] {message}");
    }

    private static string PreviewKey(string id) => $"preset_{id}";

    /// <summary>捕获当前外观、实时 Penumbra 状态并保存；随后由 Tick 无干扰抓拍全身封面。</summary>
    public ModPreset? SaveCurrentOutfit(string name, out string feedback) => SaveCurrentOutfit(name, true, out feedback);

    public ModPreset? SaveCurrentOutfit(string name, bool includeHair, out string feedback)
    {
        name = (name ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            feedback = "请先给这套搭配起个名字。";
            return null;
        }
        if (name.Length > 40) name = name[..40];
        if (_autoCapture.IsRunning)
        {
            feedback = "正在自动拍图，请等这一轮结束后再保存当前穿搭。";
            return null;
        }
        if (!_appearance.IsAvailable)
        {
            feedback = "Glamourer 未连接，无法捕获全身与捏脸外观。";
            return null;
        }
        var state = _appearance.CapturePlayerStateBase64();
        if (string.IsNullOrWhiteSpace(state))
        {
            feedback = "没能读取角色当前外观，请确认角色已登录后再试。";
            return null;
        }

        _indexService.RefreshLivePenumbraStatesAndConflicts();
        var colId = _indexService.CurrentCollectionId;
        if (colId == Guid.Empty)
        {
            feedback = "Penumbra 未连接，无法记录当前合集里的 Mod 状态。";
            return null;
        }

        var preset = new ModPreset
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            CollectionName = _indexService.CurrentCollectionName,
            GlamourerStateBase64 = state,
            CreatedAtUtc = DateTime.UtcNow,
            IsFavorite = false,
            HeelOffset = CaptureCurrentHeelOffset(),
            IsolatedSlotMounts = _wardrobe?.GetActiveIsolatedSlotsSnapshot()?.ToList(),
        };
        foreach (var mod in _indexService.GetSnapshot())
        {
            if (!mod.IsEnabled || !IsOutfitMod(mod)) continue;
            if (!_modSource.TryGetModSettings(colId, mod.DirectoryName, out var enabled, out var priority, out var settings)) continue;
            if (!enabled) continue;
            preset.EnabledMods.Add(new PresetModState
            {
                ModDir = mod.DirectoryName,
                DisplayName = mod.DisplayName,
                Enabled = true,
                Priority = priority,
                Settings = CloneSettings(settings),
            });
        }

        _config.Presets ??= new List<ModPreset>();
        _config.Presets.Insert(0, preset);
        _saveConfig();

        // 200ms 隐藏窗口与游戏 HUD 再截图，避免把衣橱按钮与热键栏拍进封面。
        EnsureCaptureHudHidden();
        _capturePresetId = preset.Id;
        _captureAfterUtc = DateTime.UtcNow.AddMilliseconds(200);
        feedback = $"已保存「{preset.Name}」（{preset.EnabledMods.Count} 个关键 Mod），正在准备拍全身封面…";
        Notify(feedback, false);
        return preset;
    }

    public bool RephotoPreset(ModPreset preset, out string feedback)
    {
        if (preset == null || string.IsNullOrWhiteSpace(preset.Id)) { feedback = "找不到这套搭配。"; return false; }
        if (_autoCapture.IsRunning) { feedback = "正在自动拍图，请稍后再重拍整套封面。"; return false; }
        EnsureCaptureHudHidden();
        _capturePresetId = preset.Id;
        _captureAfterUtc = DateTime.UtcNow.AddMilliseconds(200);
        _previewCache.ClearMemoryCache();
        feedback = $"正在为「{preset.Name}」重拍全身封面…";
        Notify(feedback, false);
        return true;
    }

    public bool TryPastePresetCover(ModPreset preset, out string feedback)
    {
        if (preset == null || string.IsNullOrWhiteSpace(preset.Id)) { feedback = "找不到这套搭配。"; return false; }
        var key = PreviewKey(preset.Id);
        if (!_previewCache.TryPasteFromClipboard(key, out var message)) { feedback = message; return false; }
        var paths = _previewCache.GetPreviewPaths(key);
        if (paths.Count == 0) { feedback = "贴图已保存，但未能定位新封面文件。"; return false; }
        preset.CoverImagePath = paths[0];
        _previewCache.ClearMemoryCache();
        _saveConfig();
        feedback = $"已为「{preset.Name}」更新封面。";
        Notify(feedback, false);
        return true;
    }

    /// <summary>
    /// 为 Glamourer 导入的预设反查匹配的 Penumbra Mod（按穿戴装备 ItemId 与发型 ID），
    /// 自动启用并赋予高于当前合集最高优先级的提权值。
    /// </summary>
    public int PopulateEnabledModsFromGlamourerDesign(ModPreset preset)
    {
        if (preset == null || string.IsNullOrWhiteSpace(preset.GlamourerStateBase64)) return 0;
        var colId = _indexService.CurrentCollectionId;
        var resolved = ResolvePresetModsFromGlamourerDesign(preset.Name, preset.GlamourerStateBase64, colId, strictHighConfidence: false, out _);
        if (resolved.Count == 0) return 0;
        preset.EnabledMods = resolved;
        return resolved.Count;
    }

    public sealed class GlamourerAmbiguousSlot
    {
        public string SlotLabel { get; init; } = string.Empty;
        public List<ModEntry> Candidates { get; init; } = new();
    }

    public sealed class GlamourerPendingChoice
    {
        public string PresetId { get; init; } = string.Empty;
        public string PresetName { get; init; } = string.Empty;
        public List<PresetModState> ResolvedTargets { get; init; } = new();
        public List<GlamourerAmbiguousSlot> AmbiguousSlots { get; init; } = new();
    }

    public GlamourerPendingChoice? PendingGlamourerChoice { get; private set; }

    public void DismissPendingGlamourerChoice() => PendingGlamourerChoice = null;

    public bool IsGlamourerImportedPreset(ModPreset? preset)
        => preset != null && (preset.IsGlamourerImport
            || (string.IsNullOrWhiteSpace(preset.CollectionName) && _appearance.IsGlamourerDesignBase64(preset.GlamourerStateBase64)));

    public bool BeginRepickGlamourerPreset(ModPreset preset, out string feedback)
    {
        if (!IsGlamourerImportedPreset(preset))
        {
            feedback = "这套不是从 Glamourer 导入的预设。";
            return false;
        }
        var colId = _indexService.CurrentCollectionId;
        var resolved = ResolvePresetModsFromGlamourerDesign(preset.Name, preset.GlamourerStateBase64, colId, strictHighConfidence: true, out var ambiguous, forceAllMultiCandidates: true);
        if (ambiguous.Count == 0)
        {
            feedback = $"「{preset.Name}」没有存在多个同编号撞车的部位，无需挑选。";
            return false;
        }
        PendingGlamourerChoice = new GlamourerPendingChoice
        {
            PresetId = preset.Id,
            PresetName = preset.Name,
            ResolvedTargets = resolved,
            AmbiguousSlots = ambiguous,
        };
        feedback = $"已打开「{preset.Name}」的 Mod 挑选窗口（{ambiguous.Count} 个部位）。";
        return true;
    }

    public bool PreviewGlamourerCandidate(string presetId, ModEntry candidate, ModEntry? previousInSlot, IReadOnlyList<ModEntry>? slotCandidates = null)
    {
        var colId = _indexService.CurrentCollectionId;
        if (colId == Guid.Empty) return false;

        // 先把同槽位其他候选（含上次试穿的或先前预设开启的）恢复/关闭，确保对比清晰不叠层。
        if (slotCandidates != null)
        {
            foreach (var other in slotCandidates)
            {
                if (other == null || string.IsNullOrWhiteSpace(other.DirectoryName)) continue;
                if (string.Equals(other.DirectoryName, candidate.DirectoryName, StringComparison.OrdinalIgnoreCase)) continue;
                if (_originalMods.TryGetValue(other.DirectoryName, out var backup))
                {
                    _modSource.TrySetModEnabled(colId, other.DirectoryName, backup.Enabled);
                    _modSource.TrySetModPriority(colId, other.DirectoryName, backup.Priority);
                }
                else if (other.IsEnabled)
                {
                    _originalMods[other.DirectoryName] = new ModStateBackup { Enabled = true, Priority = other.Priority };
                    _modSource.TrySetModEnabled(colId, other.DirectoryName, false);
                }
            }
        }
        else if (previousInSlot != null && !string.Equals(previousInSlot.DirectoryName, candidate.DirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            if (_originalMods.TryGetValue(previousInSlot.DirectoryName, out var prevBackup))
            {
                _modSource.TrySetModEnabled(colId, previousInSlot.DirectoryName, prevBackup.Enabled);
                _modSource.TrySetModPriority(colId, previousInSlot.DirectoryName, prevBackup.Priority);
            }
            else
            {
                _modSource.TrySetModEnabled(colId, previousInSlot.DirectoryName, false);
            }
        }

        var liveSettings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        bool hasLive = _modSource.TryGetModSettings(colId, candidate.DirectoryName, out var en, out var pr, out var rawSettings);
        if (hasLive && rawSettings != null) liveSettings = CloneSettings(rawSettings);
        if (hasLive && !_originalMods.ContainsKey(candidate.DirectoryName))
            _originalMods[candidate.DirectoryName] = new ModStateBackup { Enabled = en, Priority = pr, Settings = CloneSettings(liveSettings) };

        // 若候选 Mod 的子选项全空/未配置，自动补全默认有效选项，避免启用后仍显示原版。
        string? raceCode = null;
        try { raceCode = RaceCatalog.GetCurrentRaceCode(_appearance, _objectTable); } catch { }
        var plan = ModActivePathResolver.Resolve(candidate, _indexService.LuminaCatalog, liveSettings, raceCode);

        int maxPriority = 0;
        foreach (var m in _indexService.GetSnapshot())
        {
            if (m != null && m.IsEnabled && m.Priority > maxPriority)
                maxPriority = m.Priority;
        }
        if (slotCandidates != null)
        {
            foreach (var c in slotCandidates)
            {
                if (c != null && c.Priority > maxPriority)
                    maxPriority = c.Priority;
            }
        }
        int elevated = Math.Max(100, Math.Max(candidate.Priority, maxPriority + 20));
        bool ok = _modSource.TrySetModEnabled(colId, candidate.DirectoryName, true);
        if (!_modSource.TrySetModPriority(colId, candidate.DirectoryName, elevated)) ok = false;
        foreach (var (group, options) in plan.EffectiveSettings)
        {
            if (options != null && options.Count > 0)
                _modSource.TrySetModSettings(colId, candidate.DirectoryName, group, options);
        }

        _modSource.RedrawSelf();
        _indexService.RefreshLivePenumbraStatesAndConflicts();

        var preset = _config.Presets?.FirstOrDefault(p => p != null && string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset != null && !string.IsNullOrWhiteSpace(preset.GlamourerStateBase64))
        {
            _pendingApplyBase64 = preset.GlamourerStateBase64;
            _pendingApplyAtUtc = DateTime.UtcNow.AddMilliseconds(GlamourerReapplyDelayMs);
            _pendingIncludeWeapon = preset.IncludeWeapon;
            _pendingApplyObjectIndex = 0;
        }
        return ok;
    }

    public bool ConfirmGlamourerChoice(string presetId, IReadOnlyList<ModEntry> selectedMods, out string feedback)
    {
        var preset = _config.Presets?.FirstOrDefault(p => p != null && string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset == null)
        {
            feedback = "找不到对应的预设，写入失败。";
            return false;
        }

        var colId = _indexService.CurrentCollectionId;
        int maxPriority = 0;
        foreach (var m in _indexService.GetSnapshot())
        {
            if (m != null && m.IsEnabled && m.Priority > maxPriority)
                maxPriority = m.Priority;
        }
        int elevatedPriority = Math.Max(100, maxPriority + 20);

        var finalMods = new List<PresetModState>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (PendingGlamourerChoice != null && string.Equals(PendingGlamourerChoice.PresetId, preset.Id, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var r in PendingGlamourerChoice.ResolvedTargets)
            {
                if (r != null && !string.IsNullOrWhiteSpace(r.ModDir) && seen.Add(r.ModDir))
                    finalMods.Add(r);
            }
        }

        foreach (var mod in selectedMods)
        {
            if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName)) continue;
            if (!seen.Add(mod.DirectoryName)) continue;

            Dictionary<string, List<string>> settings = new(StringComparer.OrdinalIgnoreCase);
            if (colId != Guid.Empty && _modSource.TryGetModSettings(colId, mod.DirectoryName, out _, out _, out var liveSettings) && liveSettings != null)
                settings = CloneSettings(liveSettings);

            finalMods.Add(new PresetModState
            {
                ModDir = mod.DirectoryName,
                DisplayName = mod.DisplayName ?? string.Empty,
                Enabled = true,
                Priority = Math.Max(mod.Priority, elevatedPriority),
                Settings = settings,
            });
        }

        preset.EnabledMods = finalMods;
        preset.IsGlamourerImport = true;
        preset.IsUserConfirmedMods = true;
        PendingGlamourerChoice = null;
        _saveConfig();

        feedback = $"已将 {finalMods.Count} 个精确 Mod 写入「{preset.Name}」，下次切装直接生效。";
        Notify(feedback, false);
        return true;
    }

    private List<PresetModState> ResolvePresetModsFromGlamourerDesign(
        string? presetName,
        string? stateBase64,
        Guid colId,
        bool strictHighConfidence,
        out List<GlamourerAmbiguousSlot> ambiguousSlots,
        bool forceAllMultiCandidates = false)
    {
        var result = new List<PresetModState>();
        ambiguousSlots = new List<GlamourerAmbiguousSlot>();
        if (!_appearance.TryExtractDesignRequirements(stateBase64, out var itemIds, out var hairId, out var raceCode))
            return result;

        var allMods = _indexService.GetSnapshot();
        if (allMods == null || allMods.Count == 0) return result;

        int maxPriority = 0;
        foreach (var m in allMods)
        {
            if (m != null && m.IsEnabled && m.Priority > maxPriority)
                maxPriority = m.Priority;
        }
        int elevatedPriority = Math.Max(100, maxPriority + 20);
        var chosenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool MatchesPresetName(ModEntry m, string? pName)
        {
            if (string.IsNullOrWhiteSpace(pName)) return false;
            var dn = (m.DisplayName ?? string.Empty).Trim();
            if (dn.Length >= 2 && (pName.Contains(dn, StringComparison.OrdinalIgnoreCase) || dn.Contains(pName, StringComparison.OrdinalIgnoreCase)))
                return true;
            var note = _config.ModNotes != null && _config.ModNotes.TryGetValue(m.DirectoryName, out var n) ? (n ?? string.Empty).Trim() : string.Empty;
            return note.Length >= 2 && (pName.Contains(note, StringComparison.OrdinalIgnoreCase) || note.Contains(pName, StringComparison.OrdinalIgnoreCase));
        }

        ModEntry? PickHighConfidenceCandidate(IReadOnlyList<ModEntry> candidates, string slotLabel, List<GlamourerAmbiguousSlot> ambiguousOut)
        {
            if (candidates.Count == 0) return null;

            if (forceAllMultiCandidates && candidates.Count > 1)
            {
                var allSorted = candidates.OrderByDescending(m => m.IsEnabled ? 1 : 0).ThenByDescending(m => m.Priority).ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).Take(25).ToList();
                ambiguousOut.Add(new GlamourerAmbiguousSlot { SlotLabel = slotLabel, Candidates = allSorted });
                return null;
            }

            var enabledMatch = candidates.Where(m => m.IsEnabled).OrderByDescending(m => m.Priority).FirstOrDefault();
            if (enabledMatch != null) return enabledMatch;

            var nameMatch = candidates.Where(m => MatchesPresetName(m, presetName)).OrderByDescending(m => m.Priority).FirstOrDefault();
            if (nameMatch != null) return nameMatch;

            if (candidates.Count == 1) return candidates[0];

            if (!strictHighConfidence)
                return candidates.OrderByDescending(m => m.Priority).FirstOrDefault();

            var sorted = candidates.OrderByDescending(m => m.Priority).ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).Take(25).ToList();
            if (sorted.Count > 0)
                ambiguousOut.Add(new GlamourerAmbiguousSlot { SlotLabel = slotLabel, Candidates = sorted });
            return null;
        }

        void AddModIfNew(ModEntry? mod)
        {
            if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName)) return;
            if (!chosenDirs.Add(mod.DirectoryName)) return;

            Dictionary<string, List<string>> settings = new(StringComparer.OrdinalIgnoreCase);
            if (colId != Guid.Empty && _modSource.TryGetModSettings(colId, mod.DirectoryName, out _, out _, out var liveSettings) && liveSettings != null)
                settings = CloneSettings(liveSettings);

            result.Add(new PresetModState
            {
                ModDir = mod.DirectoryName,
                DisplayName = mod.DisplayName ?? string.Empty,
                Enabled = true,
                Priority = Math.Max(mod.Priority, elevatedPriority),
                Settings = settings,
            });
        }

        if (hairId > 0)
        {
            var normRace = string.IsNullOrWhiteSpace(raceCode) ? string.Empty : RaceCatalog.NormalizeRaceCode(raceCode);
            var hairCandidates = allMods.Where(m =>
            {
                if (m == null) return false;
                if (normRace.Length > 0 && m.HairIdsByRace is { Count: > 0 })
                {
                    foreach (var kv in m.HairIdsByRace)
                    {
                        if (string.Equals(RaceCatalog.NormalizeRaceCode(kv.Key), normRace, StringComparison.OrdinalIgnoreCase)
                            && kv.Value != null && kv.Value.Contains(hairId))
                            return true;
                    }
                }
                return m.HairIds != null && m.HairIds.Contains(hairId);
            }).ToList();
            AddModIfNew(PickHighConfidenceCandidate(hairCandidates, $"发型 #{hairId}", ambiguousSlots));
        }

        foreach (var itemId in itemIds)
        {
            var equipCandidates = allMods.Where(m =>
                m != null && m.VanillaItems != null && m.VanillaItems.Any(v => v != null && v.ItemId == itemId)).ToList();
            var sampleItem = equipCandidates
                .SelectMany(m => m.VanillaItems ?? Enumerable.Empty<VanillaItemRef>())
                .FirstOrDefault(v => v != null && v.ItemId == itemId);
            string slotLabel = sampleItem != null && !string.IsNullOrWhiteSpace(sampleItem.SlotName)
                ? $"{sampleItem.SlotName}（编号 {itemId}）"
                : $"装备编号 {itemId}";
            AddModIfNew(PickHighConfidenceCandidate(equipCandidates, slotLabel, ambiguousSlots));
        }

        return result;
    }

    private static Dictionary<string, List<string>> CloneSettings(IDictionary<string, List<string>>? source)
    {
        var copy = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (source == null) return copy;
        foreach (var (key, values) in source)
            copy[key] = values == null ? new List<string>() : new List<string>(values);
        return copy;
    }

    private bool IsOutfitMod(ModEntry mod)
    {
        if (mod.Categories == null || mod.Categories.Count == 0) return false;
        foreach (var category in mod.Categories)
            if (_outfitCategories.Contains(category)) return true;
        return false;
    }

    public void BeginGlamourerOutfitImportPreview()
    {
        _preOutfitImportBase64 = _appearance.CapturePlayerStateBase64();
        _outfitImportTempMods.Clear();
        IsGlaOutfitImportPreviewing = true;
    }

    public List<ModEntry> GetCandidateModsForOutfitSlot(ulong itemId)
    {
        _indexService.RefreshLivePenumbraStatesAndConflicts();
        return _indexService.GetAllEntriesSnapshot().Where(m => m != null && IsOutfitMod(m) && m.VanillaItems != null && m.VanillaItems.Any(v => v.ItemId == itemId))
            .OrderByDescending(m => m.IsEnabled).ThenByDescending(m => m.Priority).ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public Dictionary<string, string?> BuildDefaultSlotModSelections(GlamourerOutfitDesignInspectResult inspect)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in inspect.EquippedSlots)
        {
            var associated = inspect.AssociatedMods.FirstOrDefault(a => _indexService.FindByDir(a.ModDir) is ModEntry m && IsOutfitMod(m) && m.VanillaItems?.Any(v => v.ItemId == slot.ItemId) == true);
            var candidate = associated != null ? associated.ModDir : GetCandidateModsForOutfitSlot(slot.ItemId).FirstOrDefault(m => m.IsEnabled)?.DirectoryName;
            result[slot.SlotKey] = candidate;
        }
        return result;
    }

    public (bool Applied, int ActiveModCount, List<string> MissingAssocMods) PreviewGlamourerOutfitDesign(GlamourerOutfitDesignInspectResult inspect, Dictionary<string, string?> slotModOverrides)
    {
        foreach (var dir in _outfitImportTempMods) _modSource.TryRemoveTemporaryModOnPlayer(dir);
        _outfitImportTempMods.Clear();
        var missing = new List<string>();
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assoc in inspect.AssociatedMods.Where(a => a.Enabled))
        {
            var mod = _indexService.FindByDir(assoc.ModDir);
            if (mod == null) { missing.Add(assoc.ModDir); continue; }
            selected.Add(assoc.ModDir);
        }
        foreach (var dir in slotModOverrides.Values.Where(v => !string.IsNullOrWhiteSpace(v)).Cast<string>()) selected.Add(dir);
        foreach (var dir in selected)
        {
            var settings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (_indexService.CurrentCollectionId != Guid.Empty) _modSource.TryGetModSettings(_indexService.CurrentCollectionId, dir, out _, out _, out settings);
            if (_modSource.TrySetTemporaryModOnPlayer(dir, true, 750, settings)) _outfitImportTempMods.Add(dir);
        }
        var applied = (_appearance as GlamourerAdapter)?.ApplyGlamourerDesignEquipment(inspect.DesignId, inspect.StateBase64, false) ?? false;
        _modSource.RedrawSelf();
        return (applied, _outfitImportTempMods.Count, missing);
    }

    public ModPreset? ConfirmImportGlamourerOutfit(GlamourerOutfitDesignInspectResult inspect, string name, Dictionary<string, string?> slotModOverrides, out string feedback)
    {
        var state = _appearance.CapturePlayerStateBase64();
        if (string.IsNullOrWhiteSpace(state)) { feedback = "没能读取当前预览外观。"; return null; }
        var dirs = new HashSet<string>(slotModOverrides.Values.Where(v => !string.IsNullOrWhiteSpace(v)).Cast<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var assoc in inspect.AssociatedMods.Where(a => a.Enabled)) if (_indexService.FindByDir(assoc.ModDir) != null) dirs.Add(assoc.ModDir);
        var selected = new List<PresetModState>();
        foreach (var dir in dirs)
        {
            var mod = _indexService.FindByDir(dir); if (mod == null) continue;
            var settings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase); int priority = 0; bool enabled = true;
            _modSource.TryGetModSettings(_indexService.CurrentCollectionId, dir, out enabled, out priority, out settings);
            selected.Add(new PresetModState { ModDir = dir, DisplayName = mod.DisplayName, Enabled = true, Priority = priority, Settings = CloneSettings(settings) });
        }
        var preset = new ModPreset { Id = Guid.NewGuid().ToString("N"), Name = string.IsNullOrWhiteSpace(name) ? inspect.DisplayName : name.Trim(), IncludeWeapon = false, GlamourerStateBase64 = state, EnabledMods = selected, CollectionName = _indexService.CurrentCollectionName, IsGlamourerImport = true, IsUserConfirmedMods = true, CreatedAtUtc = DateTime.UtcNow };
        (_config.Presets ??= new List<ModPreset>()).Insert(0, preset); _saveConfig();
        EndGlamourerOutfitImportPreview(true); ApplyPreset(preset, out feedback); feedback = $"已导入搭配「{preset.Name}」。"; return preset;
    }

    public void EndGlamourerOutfitImportPreview(bool keepChanges)
    {
        foreach (var dir in _outfitImportTempMods) _modSource.TryRemoveTemporaryModOnPlayer(dir);
        if (!keepChanges && !string.IsNullOrWhiteSpace(_preOutfitImportBase64)) { _appearance.ApplyPlayerStateBase64Partial(_preOutfitImportBase64, true, 0); _modSource.RedrawSelf(); }
        _outfitImportTempMods.Clear(); _preOutfitImportBase64 = null; IsGlaOutfitImportPreviewing = false;
    }

    /// <summary>单击整套卡片的入口：先换上 Penumbra 组合并 Redraw，450ms 后再补穿完整 Glamourer 外观。</summary>
    public bool ApplyPreset(ModPreset preset, out string feedback)
    {
        PreserveUnsavedTweakDraftIfNeeded();
        _temporaryOutfitDepth++;
        try
        {
            return ApplyPresetCore(preset, out feedback);
        }
        finally
        {
            _temporaryOutfitDepth--;
        }
    }

    /// <summary>
    /// 把套装的 Glamourer 快照直接应用到当前选中的其他目标（他人 / 宠物 / NPC）。
    /// 只写入目标的外观，不改动自己的 Mod 开关、当前穿搭与备份。
    /// </summary>
    public bool ApplyPresetToObject(ModPreset preset, int objectIndex, out string feedback)
    {
        if (preset == null) { feedback = "找不到这套搭配。"; return false; }
        if (string.IsNullOrWhiteSpace(preset.GlamourerStateBase64)) { feedback = "这套旧记录没有完整外观快照，无法应用到目标。"; return false; }
        if (objectIndex < 0) { feedback = "目标无效：请先在游戏里选中要换装的玩家 / 宠物。"; return false; }
        if (_autoCapture.IsRunning) { feedback = "正在拍图或散件试穿，请稍候再应用。"; return false; }
        if (_capturePresetId != null) { feedback = "正在给新搭配拍全身封面，拍完再应用。"; return false; }
        if (!_appearance.IsAvailable) { feedback = "Glamourer 未连接，无法应用整套外观。"; return false; }
        if (objectIndex == 0)
        {
            _wardrobe?.ClearIsolatedSlots();
            _wardrobe?.ClearAllSlotLocks();
            if (preset.IsolatedSlotMounts is { Count: > 0 }) _wardrobe?.RestoreIsolatedSlots(preset.IsolatedSlotMounts);
        }
        bool ok = _appearance.ApplyPlayerStateBase64(preset.GlamourerStateBase64, objectIndex);
        feedback = ok ? string.Empty : "Glamourer 拒绝了这次目标应用（目标可能已离开或不受支持）";
        _log.Information($"[Mixwell] [衣橱] ApplyPresetToObject '{preset.Name}' target={objectIndex} ok={ok}");
        return ok;
    }

    private bool ApplyPresetCore(ModPreset preset, out string feedback, bool? includeWeaponOverride = null)
    {
        if (preset == null) { feedback = "找不到这套搭配。"; return false; }
        if (string.IsNullOrWhiteSpace(preset.GlamourerStateBase64))
        {
            feedback = "这套旧记录没有完整外观快照，无法一键换装；可作为普通 Mod 组合查看。";
            return false;
        }
        if (_autoCapture.IsRunning) { feedback = "正在拍图或散件试穿，请稍候再换整套。"; return false; }
        if (_capturePresetId != null) { feedback = "正在给新搭配拍全身封面，拍完就可以换装。"; return false; }
        if (!_appearance.IsAvailable) { feedback = "Glamourer 未连接，无法应用整套外观。"; return false; }

        // 取消拍图收尾残留的延迟还原回调，避免 450ms 后把新套装覆盖掉。
        _autoCapture.CancelPendingAppearanceCallbacks();
        bool starting = _activePresetId == null;
        if (starting)
        {
            var original = _appearance.IsAvailable ? _appearance.CapturePlayerStateBase64() : null;
            if (string.IsNullOrWhiteSpace(original))
            {
                feedback = "没能备份当前原穿搭的 Glamourer 状态，为安全起见没有换装。";
                return false;
            }
            _originalGlamourerBase64 = original;
            _originalMods.Clear();
            _pendingRestoreBase64 = null;
            _pendingRestoreAtUtc = default;
        }
        _pendingApplyBase64 = null;
        _pendingApplyAtUtc = default;

        _indexService.RefreshLivePenumbraStatesAndConflicts();
        var colId = _indexService.CurrentCollectionId;
        if (colId == Guid.Empty)
        {
            if (starting) { _originalGlamourerBase64 = null; _originalMods.Clear(); }
            feedback = "Penumbra 未连接或当前没有可用合集。";
            return false;
        }

        // 整套预设接管玩家外观时，先移除散件隔离层，再恢复该预设保存的隔离槽位。
        _wardrobe?.ClearIsolatedSlots();
        _wardrobe?.ClearAllSlotLocks();
        if (preset.IsolatedSlotMounts is { Count: > 0 })
            _wardrobe?.RestoreIsolatedSlots(preset.IsolatedSlotMounts);

        // Glamourer 导入的预设（含旧版已导入但未标记 IsGlamourerImport 的空 CollectionName 设计）
        // 绝不作为完整 Penumbra 快照去关闭用户其他 Mod，而是按当前设计中勾选 Apply 的部位动态反查匹配并增量提权启用。
        bool isGlamourerImport = preset.IsGlamourerImport
            || (string.IsNullOrWhiteSpace(preset.CollectionName) && _appearance.IsGlamourerDesignBase64(preset.GlamourerStateBase64));

        var targets = new List<PresetModState>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool useStoredMods = (!isGlamourerImport || preset.IsUserConfirmedMods) && preset.EnabledMods != null;
        if (useStoredMods)
        {
            foreach (var item in preset.EnabledMods!)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.ModDir)) continue;
                if (!seen.Add(item.ModDir)) continue;
                targets.Add(new PresetModState
                {
                    ModDir = item.ModDir,
                    DisplayName = item.DisplayName ?? string.Empty,
                    Enabled = item.Enabled,
                    Priority = item.Priority,
                    Settings = CloneSettings(item.Settings),
                });
            }
        }

        bool hasExplicitSnapshot = !isGlamourerImport && targets.Count > 0;
        var ambiguousSlots = new List<GlamourerAmbiguousSlot>();
        if (!hasExplicitSnapshot && !(isGlamourerImport && preset.IsUserConfirmedMods && targets.Count > 0))
        {
            var resolved = ResolvePresetModsFromGlamourerDesign(preset.Name, preset.GlamourerStateBase64, colId, strictHighConfidence: true, out ambiguousSlots);
            foreach (var item in resolved)
            {
                if (!seen.Add(item.ModDir)) continue;
                targets.Add(item);
            }
        }
        PendingGlamourerChoice = ambiguousSlots.Count > 0
            ? new GlamourerPendingChoice
            {
                PresetId = preset.Id,
                PresetName = preset.Name,
                ResolvedTargets = targets.ToList(),
                AmbiguousSlots = ambiguousSlots,
            }
            : null;

        // 首次遇到的目标 Mod（原先是关闭的）也要先备份，之后切到别的套装才能恢复为关闭。
        foreach (var target in targets)
        {
            if (_originalMods.ContainsKey(target.ModDir)) continue;
            if (_modSource.TryGetModSettings(colId, target.ModDir, out var en, out var pr, out var settings))
                _originalMods[target.ModDir] = new ModStateBackup { Enabled = en, Priority = pr, Settings = CloneSettings(settings) };
        }

        int failedRestore = RestoreModStates(colId, _originalMods);

        // 只有 Mixwell 完整保存的套装（hasExplicitSnapshot == true）才把其他非素体服装 Mod 临时关闭；
        // 从 Glamourer 导入的预设没有完整 Penumbra 快照，绝不能批量关闭用户原本开着的 Mod，只在其基础上增量启用/提权匹配项。
        int failedDisableExtras = 0;
        if (hasExplicitSnapshot)
        {
            foreach (var mod in _indexService.GetSnapshot())
            {
                if (!IsOutfitMod(mod) || mod.IsBaseBodyMod || seen.Contains(mod.DirectoryName)) continue;
                if (!_modSource.TryGetModSettings(colId, mod.DirectoryName, out var liveEnabled, out var livePriority, out var liveSettings) || !liveEnabled) continue;
                if (!_originalMods.ContainsKey(mod.DirectoryName))
                    _originalMods[mod.DirectoryName] = new ModStateBackup { Enabled = liveEnabled, Priority = livePriority, Settings = CloneSettings(liveSettings) };
                if (!_modSource.TrySetModEnabled(colId, mod.DirectoryName, false)) failedDisableExtras++;
            }
        }

        var missing = new List<string>();
        int failedSettings = 0;
        foreach (var target in targets)
        {
            if (!_originalMods.ContainsKey(target.ModDir)) { missing.Add(target.DisplayName.Length > 0 ? target.DisplayName : target.ModDir); continue; }
            var enabled = target.Enabled && _modSource.TrySetModEnabled(colId, target.ModDir, true);
            if (!_modSource.TrySetModPriority(colId, target.ModDir, target.Priority)) enabled = false;
            if (!enabled) { missing.Add(target.DisplayName.Length > 0 ? target.DisplayName : target.ModDir); continue; }
            foreach (var (group, options) in target.Settings)
            {
                if (options == null || options.Count == 0) continue;
                if (!_modSource.TrySetModSettings(colId, target.ModDir, group, options)) failedSettings++;
            }
        }

        _modSource.RedrawSelf();
        _indexService.RefreshLivePenumbraStatesAndConflicts();

        _activePresetId = preset.Id;
        HasActivePresetTweak = false;
        _pendingApplyBase64 = preset.GlamourerStateBase64;
        _pendingApplyAtUtc = DateTime.UtcNow.AddMilliseconds(GlamourerReapplyDelayMs);
        _pendingIncludeWeapon = includeWeaponOverride ?? preset.IncludeWeapon;
        _pendingApplyObjectIndex = 0;
        _pendingRestoreBase64 = null;
        _pendingRestoreAtUtc = default;

        // 套装记录的当前高跟高度随全身一起恢复；旧预设没有该字段时不强行覆盖原生规则。
        if (_simpleHeels?.IsAvailable == true)
        {
            if (preset.HeelOffset.HasValue) _simpleHeels.TrySetLocalHeelOffset(preset.HeelOffset.Value);
            else _simpleHeels.ClearOwnedOverride(); // 旧套装的临时高跟不应泄漏到未记录高度的新套装
        }

        bool partial = missing.Count > 0 || failedSettings > 0 || failedRestore > 0 || failedDisableExtras > 0;
        feedback = partial
            ? $"已换上「{preset.Name}」：{targets.Count - missing.Count} 个 Mod 就位；{missing.Count} 个未安装，{failedSettings} 组选项未写入，{failedDisableExtras} 个非目标 Mod 未关闭。原穿搭已备份。"
            : $"已换上「{preset.Name}」：{targets.Count} 个 Mod 就位，正在补穿全身外观…";
        _log.Information($"[Mixwell] [衣橱] ApplyPreset '{preset.Name}' col={colId} targets={targets.Count} missing={missing.Count} settingsFailed={failedSettings} baselineRestoreWarnings={failedRestore} extraDisableWarnings={failedDisableExtras}; includeWeapon={_pendingIncludeWeapon}; Glamourer due +{GlamourerReapplyDelayMs}ms");
        Notify(feedback, partial);
        return true;
    }

    private int RestoreModStates(Guid colId, Dictionary<string, ModStateBackup> states)
    {
        int failures = 0;
        foreach (var (dir, state) in states)
        {
            if (!_modSource.TrySetModEnabled(colId, dir, state.Enabled)) failures++;
            if (!_modSource.TrySetModPriority(colId, dir, state.Priority)) failures++;
            foreach (var (group, options) in state.Settings)
            {
                if (options == null || options.Count == 0) continue;
                if (!_modSource.TrySetModSettings(colId, dir, group, options)) failures++;
            }
        }
        return failures;
    }

    /// <summary>暖橙色「还原原穿搭」：恢复进衣橱前的 Penumbra 状态与 Glamourer 全身外观。</summary>
    public bool RestoreOriginalOutfit(out string feedback)
    {
        _temporaryOutfitDepth++;
        try
        {
            return RestoreOriginalOutfitCore(out feedback);
        }
        finally
        {
            _temporaryOutfitDepth--;
        }
    }

    private bool RestoreOriginalOutfitCore(out string feedback)
    {
        if (_autoCapture.IsRunning) { feedback = "自动拍图进行中，请等结束后再还原原穿搭。"; return false; }
        if (_activePresetId == null && string.IsNullOrWhiteSpace(_originalGlamourerBase64))
        {
            feedback = "当前没有穿着整套搭配。";
            return false;
        }
        _pendingApplyBase64 = null;
        _pendingApplyAtUtc = default;
        _autoCapture.CancelPendingAppearanceCallbacks();
        _indexService.RefreshLivePenumbraStatesAndConflicts();
        var colId = _indexService.CurrentCollectionId;
        int failures = colId == Guid.Empty ? _originalMods.Count : RestoreModStates(colId, _originalMods);
        _modSource.RedrawSelf();
        _indexService.RefreshLivePenumbraStatesAndConflicts();

        if (!string.IsNullOrWhiteSpace(_originalGlamourerBase64))
        {
            if (!_appearance.ApplyPlayerStateBase64(_originalGlamourerBase64))
            {
                feedback = "Penumbra 状态已还原，但 Glamourer 应用失败；备份仍保留，可稍后再点一次还原。";
                Notify(feedback, true);
                return false;
            }
            _pendingRestoreBase64 = _originalGlamourerBase64;
            _pendingRestoreAtUtc = DateTime.UtcNow.AddMilliseconds(GlamourerReapplyDelayMs);
        }
        _activePresetId = null;
        HasActivePresetTweak = false;
        _originalGlamourerBase64 = null;
        _originalMods.Clear();
        _simpleHeels?.ClearOwnedOverride();
        feedback = failures > 0 ? $"已还原原穿搭（{failures} 项旧状态未能完全写回，详见日志）。" : "已还原原穿搭。";
        _log.Information($"[Mixwell] [衣橱] RestoreOriginalOutfit warnings={failures}");
        Notify(feedback, failures > 0);
        return true;
    }

    /// <summary>开始任意散件试穿前调用：回到原穿搭并结束整套会话，再把会话交给 AutoCapture。</summary>
    public void ReleaseForModTryOn()
    {
        _temporaryOutfitDepth++;
        try
        {
            ReleaseForModTryOnCore();
        }
        finally
        {
            _temporaryOutfitDepth--;
        }
    }

    private void ReleaseForModTryOnCore()
    {
        if (!HasActiveOutfit && _originalGlamourerBase64 == null) return;
        if (_autoCapture.IsRunning) return;
        _pendingApplyBase64 = null;
        _pendingApplyAtUtc = default;
        _pendingRestoreBase64 = null;
        _pendingRestoreAtUtc = default;
        _autoCapture.CancelPendingAppearanceCallbacks();
        _indexService.RefreshLivePenumbraStatesAndConflicts();
        var colId = _indexService.CurrentCollectionId;
        if (colId != Guid.Empty) RestoreModStates(colId, _originalMods);
        _modSource.RedrawSelf();
        if (!string.IsNullOrWhiteSpace(_originalGlamourerBase64))
            _appearance.ApplyPlayerStateBase64(_originalGlamourerBase64);
        _originalMods.Clear();
        _originalGlamourerBase64 = null;
        _activePresetId = null;
        HasActivePresetTweak = false;
        _simpleHeels?.ClearOwnedOverride();
        _indexService.RefreshLivePenumbraStatesAndConflicts();
        _log.Information("[Mixwell] [衣橱] 已还原原穿搭并把会话交还给散件试穿");
    }

    public bool RenamePreset(ModPreset preset, string newName, out string feedback)
    {
        newName = (newName ?? string.Empty).Trim();
        if (preset == null) { feedback = "找不到这套搭配。"; return false; }
        if (newName.Length == 0) { feedback = "套装名不能为空。"; return false; }
        if (newName.Length > 40) newName = newName[..40];
        preset.Name = newName;
        _saveConfig();
        feedback = $"已重命名为「{newName}」。";
        Notify(feedback, false);
        return true;
    }

    /// <summary>
    /// 写入套装的两层职业绑定。同级别迁移去重：某职业的单独绑定迁移到当前套装时从其他套装移除；
    /// 某职能组的绑定同理。跨级别互不破坏：显式职业绑定绝不会清掉别套的职能组，反之亦然；
    /// 同一套装可以同时保留显式职业与职能组，由解析器按级别优先。
    /// </summary>
    public bool SetPresetBindings(ModPreset preset, IEnumerable<uint> jobIds, IEnumerable<string> roleGroups, out string feedback)
    {
        if (preset == null)
        {
            feedback = "找不到这套搭配。";
            return false;
        }
        if (_config.Presets == null || !_config.Presets.Any(p => ReferenceEquals(p, preset) || string.Equals(p.Id, preset.Id, StringComparison.OrdinalIgnoreCase)))
        {
            feedback = "这套搭配已不在衣橱列表中，无法设置绑定。";
            return false;
        }

        var normalizedJobs = (jobIds ?? Enumerable.Empty<uint>()).Where(id => id != 0).Distinct().OrderBy(id => id).ToList();
        var normalizedRoles = new List<string>();
        var invalidRoles = new List<string>();
        foreach (var raw in roleGroups ?? Enumerable.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var role = JobCatalog.NormalizeRoleGroup(raw);
            if (role == null)
            {
                invalidRoles.Add(raw.Trim());
                continue;
            }
            if (!normalizedRoles.Contains(role, StringComparer.OrdinalIgnoreCase)) normalizedRoles.Add(role);
        }

        preset.BoundJobIds ??= new List<uint>();
        preset.BoundRoleGroups ??= new List<string>();
        var jobSet = new HashSet<uint>(normalizedJobs);
        var roleSet = new HashSet<string>(normalizedRoles, StringComparer.OrdinalIgnoreCase);

        foreach (var other in _config.Presets)
        {
            if (other == null || ReferenceEquals(other, preset) || string.Equals(other.Id, preset.Id, StringComparison.OrdinalIgnoreCase)) continue;
            // 仅在同一个绑定级别内迁移：职业级从其他套装的 BoundJobIds 移出，组级从 BoundRoleGroups 移出。
            if (other.BoundJobIds is { Count: > 0 } && jobSet.Count > 0)
                other.BoundJobIds.RemoveAll(id => jobSet.Contains(id));
            if (other.BoundRoleGroups is { Count: > 0 } && roleSet.Count > 0)
                other.BoundRoleGroups.RemoveAll(g => JobCatalog.NormalizeRoleGroup(g) is { } ng && roleSet.Contains(ng));
        }

        preset.BoundJobIds = normalizedJobs;
        preset.BoundRoleGroups = normalizedRoles;
        _saveConfig();

        var parts = new List<string>();
        parts.Add(normalizedJobs.Count > 0 ? $"单独绑定 {normalizedJobs.Count} 个职业" : "未单独绑定职业");
        parts.Add(normalizedRoles.Count > 0 ? $"职能组 {string.Join("/", normalizedRoles)}" : "未绑定职能组");
        feedback = $"「{preset.Name}」绑定已保存：{string.Join("，", parts)}。";
        if (invalidRoles.Count > 0) feedback += $" 已忽略无效职能组：{string.Join("/", invalidRoles.Distinct(StringComparer.OrdinalIgnoreCase))}。";
        Notify(feedback, invalidRoles.Count > 0);
        return true;
    }

    public void MarkActivePresetTweaked()
    {
        if (IsGlaOutfitImportPreviewing) return;
        if (_activePresetId != null && !IsApplying && _pendingApplyBase64 == null && _pendingRestoreBase64 == null)
        {
            HasActivePresetTweak = true;
            if ((DateTime.UtcNow - _lastTweakCaptureUtc).TotalMilliseconds >= 300)
            {
                var captured = _appearance.CapturePlayerStateBase64();
                if (!string.IsNullOrWhiteSpace(captured)) { _latestActiveTweakBase64 = captured; _lastTweakCaptureUtc = DateTime.UtcNow; }
            }
        }
    }

    private void PreserveUnsavedTweakDraftIfNeeded()
    {
        if (HasActivePresetTweak && !string.IsNullOrWhiteSpace(_latestActiveTweakBase64))
        {
            _unsavedTweakDraftBase64 = _latestActiveTweakBase64;
            _unsavedTweakDraftPresetName = (_config.Presets ?? new List<ModPreset>()).FirstOrDefault(p => string.Equals(p.Id, _activePresetId, StringComparison.OrdinalIgnoreCase))?.Name;
        }
    }

    public bool RestoreUnsavedTweakDraft(out string feedback)
    {
        if (!HasUnsavedTweakDraft) { feedback = "当前没有未保存的调色草稿。"; return false; }
        if (!_appearance.ApplyPlayerStateBase64Partial(_unsavedTweakDraftBase64!, false, 0)) { feedback = "未能恢复上次未保存的调色草稿。"; return false; }
        _latestActiveTweakBase64 = _unsavedTweakDraftBase64;
        _unsavedTweakDraftBase64 = null; _unsavedTweakDraftPresetName = null;
        if (_activePresetId != null) HasActivePresetTweak = true;
        feedback = "已恢复上次未保存的调色，点微调圆点可保存到当前搭配或另存新配色"; return true;
    }

    public void OnGlamourerAutomationStateChanged(uint currentJob)
    {
        if (IsGlaOutfitImportPreviewing) return;
        var matched = ResolvePresetForJob(currentJob);
        if (matched == null)
        {
            if (_activePresetId == null || HasActivePresetTweak) return;
            matched = (_config.Presets ?? new List<ModPreset>()).FirstOrDefault(p => string.Equals(p.Id, _activePresetId, StringComparison.OrdinalIgnoreCase));
            if (matched == null) return;
        }
        var now = DateTime.UtcNow;
        while (_automationReapplyHistory.Count > 0 && (now - _automationReapplyHistory.Peek()).TotalSeconds > 5) _automationReapplyHistory.Dequeue();
        if ((now - _lastAutomationReapplyUtc).TotalMilliseconds < 800 || _automationReapplyHistory.Count >= 2) return;
        _lastAutomationReapplyUtc = now;
        _automationReapplyHistory.Enqueue(now);
        _pendingApplyBase64 = matched.GlamourerStateBase64;
        _pendingIncludeWeapon = matched.IncludeWeapon;
        _pendingApplyObjectIndex = 0;
        _pendingApplyAtUtc = now.AddMilliseconds(350);
    }

    public bool IsBoundAllJobs(ModPreset preset) => preset?.BoundRoleGroups?.Any(g => string.Equals(g, JobCatalog.AllRoleGroup, StringComparison.OrdinalIgnoreCase)) == true;
    public ModPreset? GetPresetBoundToAllJobs() => (_config.Presets ?? new List<ModPreset>()).FirstOrDefault(IsBoundAllJobs);
    public ModPreset? GetPresetBoundToJob(uint jobId) => (_config.Presets ?? new List<ModPreset>()).FirstOrDefault(p => p?.BoundJobIds?.Contains(jobId) == true);
    public ModPreset? GetPresetBoundToRole(string roleGroup) => (_config.Presets ?? new List<ModPreset>()).FirstOrDefault(p => p?.BoundRoleGroups?.Any(g => string.Equals(g, roleGroup, StringComparison.OrdinalIgnoreCase)) == true);

    public bool ToggleAllJobsBinding(ModPreset preset, out string feedback)
    {
        var jobs = preset.BoundJobIds ?? new List<uint>();
        var roles = preset.BoundRoleGroups ?? new List<string>();
        bool enable = !IsBoundAllJobs(preset);
        if (enable) roles.Add(JobCatalog.AllRoleGroup); else roles.RemoveAll(g => string.Equals(g, JobCatalog.AllRoleGroup, StringComparison.OrdinalIgnoreCase));
        var ok = SetPresetBindings(preset, jobs, roles, out feedback);
        if (ok && enable && !IsWearingPreset(preset.Id)) ApplyPreset(preset, out _);
        return ok;
    }

    public bool ToggleJobBinding(ModPreset preset, uint jobId, out string feedback)
    {
        var jobs = new HashSet<uint>(preset.BoundJobIds ?? new List<uint>());
        if (!jobs.Add(jobId)) jobs.Remove(jobId);
        return SetPresetBindings(preset, jobs, preset.BoundRoleGroups ?? new List<string>(), out feedback);
    }

    public bool ToggleRoleBinding(ModPreset preset, string roleGroup, out string feedback)
    {
        var roles = new HashSet<string>(preset.BoundRoleGroups ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        if (!roles.Remove(roleGroup)) roles.Add(roleGroup);
        return SetPresetBindings(preset, preset.BoundJobIds ?? new List<uint>(), roles, out feedback);
    }

    public bool RestoreBoundOutfitForCurrentJob(out string feedback)
    {
        var job = _objectTable?.LocalPlayer?.ClassJob.RowId ?? 0;
        var preset = ResolvePresetForJob(job);
        if (preset == null) { feedback = "当前职业没有绑定的常驻搭配。"; return false; }
        return ApplyPreset(preset, out feedback);
    }

    private List<PresetModState> CaptureEnabledOutfitMods()
    {
        _indexService.RefreshLivePenumbraStatesAndConflicts();
        var col = _indexService.CurrentCollectionId;
        var result = new List<PresetModState>();
        if (col == Guid.Empty) return result;
        foreach (var mod in _indexService.GetSnapshot())
        {
            if (!mod.IsEnabled || !IsOutfitMod(mod)) continue;
            if (_modSource.TryGetModSettings(col, mod.DirectoryName, out var en, out var pr, out var settings) && en)
                result.Add(new PresetModState { ModDir = mod.DirectoryName, DisplayName = mod.DisplayName, Enabled = en, Priority = pr, Settings = CloneSettings(settings) });
        }
        return result;
    }

    public bool SaveCurrentAsColorVariant(ModPreset basePreset, out string feedback)
    {
        if (basePreset == null) { feedback = "找不到这套搭配。"; return false; }
        var state = _appearance.CapturePlayerStateBase64();
        if (string.IsNullOrWhiteSpace(state)) { feedback = "没能读取当前外观。"; return false; }
        if (_indexService.CurrentCollectionId == Guid.Empty) { feedback = "Penumbra 未连接。"; return false; }
        var name = $"{basePreset.Name} (新配色)"; var n = 2;
        while ((_config.Presets ?? new List<ModPreset>()).Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) name = $"{basePreset.Name} (新配色) {n++}";
        var variant = new ModPreset { Id = Guid.NewGuid().ToString("N"), Name = name, GlamourerStateBase64 = state, IncludeWeapon = basePreset.IncludeWeapon, CoverImagePath = basePreset.CoverImagePath, CollectionName = _indexService.CurrentCollectionName, EnabledMods = CaptureEnabledOutfitMods(), CreatedAtUtc = DateTime.UtcNow };
        var list = _config.Presets ??= new List<ModPreset>(); var index = list.FindIndex(p => string.Equals(p.Id, basePreset.Id, StringComparison.OrdinalIgnoreCase));
        list.Insert(index >= 0 ? index + 1 : list.Count, variant); _saveConfig(); _activePresetId = variant.Id; HasActivePresetTweak = false; _latestActiveTweakBase64 = null; _unsavedTweakDraftBase64 = null; _unsavedTweakDraftPresetName = null;
        feedback = $"已另存为新配色「{variant.Name}」。"; Notify(feedback, false); return true;
    }

    public bool OverwritePresetFromCurrent(ModPreset preset, out string feedback)
    {
        if (preset == null) { feedback = "找不到这套搭配。"; return false; }
        var state = _appearance.CapturePlayerStateBase64();
        if (string.IsNullOrWhiteSpace(state)) { feedback = "没能读取当前外观。"; return false; }
        var col = _indexService.CurrentCollectionId;
        if (col == Guid.Empty) { feedback = "Penumbra 未连接。"; return false; }
        preset.GlamourerStateBase64 = state;
        preset.CollectionName = _indexService.CurrentCollectionName;
        preset.EnabledMods.Clear();
        foreach (var mod in _indexService.GetSnapshot())
        {
            if (!mod.IsEnabled || !IsOutfitMod(mod)) continue;
            if (_modSource.TryGetModSettings(col, mod.DirectoryName, out var en, out var pr, out var settings) && en)
                preset.EnabledMods.Add(new PresetModState { ModDir = mod.DirectoryName, DisplayName = mod.DisplayName, Enabled = en, Priority = pr, Settings = CloneSettings(settings) });
        }
        _saveConfig(); HasActivePresetTweak = false; _latestActiveTweakBase64 = null; _unsavedTweakDraftBase64 = null; _unsavedTweakDraftPresetName = null; feedback = $"已用当前穿搭覆盖「{preset.Name}」。"; Notify(feedback, false); return true;
    }

    public bool RevertActivePresetTweaks(out string feedback)
    {
        var preset = _config.Presets?.FirstOrDefault(p => string.Equals(p.Id, _activePresetId, StringComparison.OrdinalIgnoreCase));
        if (preset == null) { feedback = "当前没有可还原的搭配改动。"; return false; }
        var ok = ApplyPreset(preset, out feedback); if (ok) HasActivePresetTweak = false; return ok;
    }

    /// <summary>更新套装备注与「同时保存武器」标记（用于编辑备注、增强保存弹窗的二次确认）。</summary>
    public void UpdatePresetMetadata(ModPreset preset, string note, bool includeWeapon)
    {
        if (preset == null) return;
        preset.Note = (note ?? string.Empty).Trim();
        preset.IncludeWeapon = includeWeapon;
        _saveConfig();
    }

    public bool TogglePresetFavorite(ModPreset preset)
    {
        if (preset == null) return false;
        preset.IsFavorite = !preset.IsFavorite;
        _saveConfig();
        return preset.IsFavorite;
    }

    public void ToggleModFavorite(ModEntry mod)
    {
        if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName)) return;
        _config.FavoriteModDirs ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!_config.FavoriteModDirs.Remove(mod.DirectoryName))
            _config.FavoriteModDirs.Add(mod.DirectoryName);
        _saveConfig();
    }

    /// <summary>删除只影响 ModAtlas 内的搭配与封面索引，不碰任何 Mod 文件或 Penumbra 设置。</summary>
    public bool DeletePreset(ModPreset preset, out string feedback)
    {
        if (preset == null) { feedback = "找不到这套搭配。"; return false; }
        if (IsWearingPreset(preset.Id))
        {
            if (!RestoreOriginalOutfit(out _))
            {
                feedback = "正在穿的搭配暂时无法还原，为安全起见先不删除。";
                return false;
            }
        }
        if (string.Equals(_capturePresetId, preset.Id, StringComparison.OrdinalIgnoreCase))
        {
            _capturePresetId = null;
            RestoreCaptureHudIfNeeded();
        }
        _config.Presets.Remove(preset);
        _saveConfig();
        feedback = $"已从我的搭配中删除「{preset.Name}」，Mod 文件未受影响。";
        Notify(feedback, false);
        return true;
    }

    public void Tick()
    {
        var now = DateTime.UtcNow;
        if (_capturePresetId != null && now >= _captureAfterUtc)
        {
            var id = _capturePresetId;
            _capturePresetId = null;
            try
            {
                var preset = _config.Presets?.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
                if (preset != null)
                {
                    var key = PreviewKey(id);
                    if (_previewCache.TryCaptureGameWindowCenter(key, out var savedPath) && !string.IsNullOrWhiteSpace(savedPath))
                    {
                        preset.CoverImagePath = savedPath;
                        _previewCache.ClearMemoryCache();
                        _saveConfig();
                        Notify($"「{preset.Name}」已保存并拍好全身封面，点一下就能穿。", false);
                    }
                    else
                    {
                        Notify($"「{preset.Name}」已保存，但这次没有抓到封面；右键卡片可重拍或粘贴图片。", true);
                    }
                }
            }
            finally
            {
                RestoreCaptureHudIfNeeded();
            }
        }

        if (_pendingApplyBase64 != null && now >= _pendingApplyAtUtc)
        {
            var state = _pendingApplyBase64;
            var includeWeapon = _pendingIncludeWeapon;
            var targetObject = _pendingApplyObjectIndex;
            _pendingApplyBase64 = null;
            _pendingApplyAtUtc = default;
            // includeWeapon=false 时保留玩家当前主副手，只补穿非武器部位，避免自动换装时武器闪烁。
            var ok = _appearance.ApplyPlayerStateBase64Partial(state, includeWeapon, targetObject);
            _log.Information($"[Mixwell] [衣橱] 450ms 延迟补穿 Glamourer：{ok} (includeWeapon={includeWeapon}, object={targetObject})");
            if (!ok) Notify("Penumbra 已切换，但 Glamourer 延迟补穿失败，请重试或还原原穿搭。", true);
        }

        if (_pendingRestoreBase64 != null && now >= _pendingRestoreAtUtc)
        {
            var state = _pendingRestoreBase64;
            _pendingRestoreBase64 = null;
            _pendingRestoreAtUtc = default;
            _appearance.ApplyPlayerStateBase64(state);
            _log.Information("[Mixwell] [衣橱] 已补回原 Glamourer 外观");
        }

        TickJobChange(now);
    }

    /// <summary>散件衣橱接管时取消尚未触发的整套延迟补穿/还原，避免旧回调覆盖新局部外观。</summary>
    public void CancelPendingForWardrobe()
    {
        _pendingApplyBase64 = null;
        _pendingApplyAtUtc = default;
        _pendingIncludeWeapon = false;
        _pendingApplyObjectIndex = 0;
        _pendingRestoreBase64 = null;
        _pendingRestoreAtUtc = default;
    }

    /// <summary>切职业自动换装监听：首次登录只记录；变更后 600ms 防抖；关闭开关不触发。</summary>
    private void TickJobChange(DateTime now)
    {
        uint currentJob;
        try
        {
            currentJob = _objectTable?.LocalPlayer?.ClassJob.RowId ?? 0;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] [衣橱] 读取当前职业失败：{ex.Message}");
            currentJob = 0;
        }

        if (currentJob == 0)
        {
            // 登出/读不到角色时清掉观察基线，下次登录重新按首次只记录处理。
            _lastObservedJobId = 0;
            _pendingJobSwitchAtUtc = null;
            _pendingJobSwitchId = 0;
            return;
        }

        if (_lastObservedJobId == 0)
        {
            _lastObservedJobId = currentJob;
            if (_config.AutoApplyOnJobChange && ResolvePresetForJob(currentJob) != null)
            { _pendingJobSwitchId = currentJob; _pendingJobSwitchAtUtc = now.AddMilliseconds(1200); }
            _log.Information($"[Mixwell] [衣橱] 登录记录当前职业 RowId={currentJob}。");
            return;
        }

        if (currentJob != _lastObservedJobId)
        {
            _lastObservedJobId = currentJob;
            _pendingJobSwitchId = currentJob;
            _pendingJobSwitchAtUtc = _config.AutoApplyOnJobChange ? now.AddMilliseconds(JobSwitchDebounceMs) : null;
            if (_config.AutoApplyOnJobChange)
                _log.Information($"[Mixwell] [衣橱] 检测到切职业 -> {currentJob}，{JobSwitchDebounceMs}ms 防抖后自动匹配。");
            return;
        }

        if (_pendingJobSwitchAtUtc == null || now < _pendingJobSwitchAtUtc.Value) return;
        var jobId = _pendingJobSwitchId;
        _pendingJobSwitchAtUtc = null;
        if (!_config.AutoApplyOnJobChange || jobId != currentJob) return;
        if (_autoCapture.IsRunning || _capturePresetId != null || IsApplying)
        {
            _log.Information($"[Mixwell] [衣橱] 职业 {jobId} 自动换装因当前正在拍图/应用其他外观，本次跳过。");
            return;
        }

        var matched = ResolvePresetForJob(jobId);
        if (matched != null)
        {
            if (IsWearingPreset(matched.Id))
            {
                if (!HasActivePresetTweak)
                    _appearance.ApplyPlayerStateBase64Partial(matched.GlamourerStateBase64, matched.IncludeWeapon, 0);
                AfterAutoPresetApplied?.Invoke(jobId);
                return;
            }
            var applied = ApplyPreset(matched, out var feedback);
            if (!applied)
            {
                Notify(feedback, true);
                _log.Warning($"[Mixwell] [衣橱] 切职业 {jobId} 自动换装失败：{feedback}");
            }
        }
        else
        {
            _activePresetId = null;
            HasActivePresetTweak = false;
        }

        // 无论是否有整套预设，都交给衣橱叠加该职业绑定的武器（若已绑定）。
        AfterAutoPresetApplied?.Invoke(jobId);
    }

    /// <summary>严格按 单独绑定(job) > 职能组(current role) > 全职业("All") 查找匹配套装；同级取配置顺序第一套。</summary>
    public ModPreset? ResolvePresetForJob(uint jobId)
    {
        if (jobId == 0) return null;
        var presets = _config.Presets ?? new List<ModPreset>();
        if (_config.GlobalBindingPriority)
        {
            var global = presets.FirstOrDefault(IsBoundAllJobs);
            if (global != null) return global;
        }
        foreach (var preset in presets)
        {
            if (preset?.BoundJobIds != null && preset.BoundJobIds.Contains(jobId)) return preset;
        }

        var role = _indexService.Jobs?.GetRoleGroup(jobId);
        if (!string.IsNullOrWhiteSpace(role) && !string.Equals(role, JobCatalog.UnknownRoleGroup, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var preset in presets)
            {
                if (preset?.BoundRoleGroups != null && preset.BoundRoleGroups.Any(g => string.Equals(g, role, StringComparison.OrdinalIgnoreCase))) return preset;
            }
        }

        foreach (var preset in presets)
        {
            if (preset?.BoundRoleGroups != null && preset.BoundRoleGroups.Any(g => string.Equals(g, JobCatalog.AllRoleGroup, StringComparison.OrdinalIgnoreCase))) return preset;
        }
        return null;
    }

    public bool SetGlobalBindingPriority(bool enabled, out string feedback)
    {
        _config.GlobalBindingPriority = enabled;
        _saveConfig();
        var job = _objectTable?.LocalPlayer?.ClassJob.RowId ?? 0;
        var preset = ResolvePresetForJob(job);
        if (preset != null && !IsWearingPreset(preset.Id))
            ApplyPreset(preset, out feedback);
        else
            feedback = enabled ? "已启用全局常驻优先。" : "已关闭全局常驻优先。";
        Notify(feedback, false);
        return true;
    }

    private float? CaptureCurrentHeelOffset()
        => _simpleHeels?.IsAvailable == true && _simpleHeels.TryGetCurrentHeelOffset(out var offset) ? offset : null;

    public void Dispose()
    {
        _capturePresetId = null;
        RestoreCaptureHudIfNeeded();
        if (_activePresetId != null || _originalGlamourerBase64 != null)
        {
            RestoreOriginalOutfit(out _);
            _pendingApplyBase64 = null;
            _pendingRestoreBase64 = null;
        }
    }
}



