using System;
using System.Collections.Generic;
using System.IO;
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
public sealed partial class WardrobeSlotService : IDisposable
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
    private readonly Dictionary<WardrobeApplyScope, int> _activeTempPriorities = new();
    private readonly List<string> _activeCardBaseMods = new();
    private int _nextClothingPriority = WardrobeSafetyPolicy.ClothingBasePriority;
    private readonly Dictionary<string, ModStateBackup> _beforeWardrobeMods = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TemporaryBodyAdjustment> _temporaryBodyMods = new(StringComparer.OrdinalIgnoreCase);
    private sealed class TemporaryBodyAdjustment
    {
        public bool Enabled { get; init; }
        public int Priority { get; init; }
        public Dictionary<string, List<string>> Settings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }
    private readonly List<WardrobeHistoryEntry> _history = new();
    private readonly HashSet<EquipSlot> _lockedSlots = new();
    private readonly Dictionary<EquipSlot, string> _lockedSlotActiveMods = new();
    private readonly Dictionary<EquipSlot, (string Tag, Guid CollectionId, int Priority, string ModDir, Dictionary<string, List<string>> Options)> _isolatedSlots = new();
    private readonly SlotIsolationBuilder _slotIsolation = new();
    private sealed class TryOnSnapshot
    {
        public Dictionary<WardrobeApplyScope, string> ActiveMods { get; init; } = new();
        public HashSet<EquipSlot> LockedSlots { get; init; } = new();
        public Dictionary<EquipSlot, string> LockedActiveMods { get; init; } = new();
        public List<IsolatedSlotMount> IsolatedSlotMounts { get; init; } = new();
        public string? GlamourerState { get; init; }
    }
    private sealed class TryOnHistoryEntry { public TryOnSnapshot Before { get; init; } = new(); public TryOnSnapshot After { get; init; } = new(); }
    private readonly List<TryOnHistoryEntry> _tryOnUndo = new();
    private readonly List<TryOnHistoryEntry> _tryOnRedo = new();
    private string? _beforeWardrobeGlamourer;
    private string? _beforeWardrobeCharacterKey;
    private string? _penumbraUnlockedModDir;
    private WardrobeApplyScope _penumbraUnlockedScope = WardrobeApplyScope.OutfitSet;
    private bool _penumbraUnlockedWasEnabled;
    private Guid _penumbraUnlockedColId;
    private string? _lastAppliedGlamourerState;
    private bool _showingPrevious;
    private int _sessionDepth;
    // 切职业自动换装刚安排了 450ms 延迟补穿；随后叠加职业绑定武器时保留这套新套装自己的延迟补穿。
    private bool _preserveFreshPresetReapply;
    private bool _isApplyingCharacterCard;
    private bool _isGlaImportPreviewing;
    private string? _preImportGlamourerBase64;
    private readonly List<string> _importPreviewTempMods = new();
    private readonly Dictionary<string, CharacterCardModState> _preSwitchEnabledSnapshot = new(StringComparer.OrdinalIgnoreCase);
    private string? _previousCharacterCardId;
    public bool IsGlaImportPreviewing => _isGlaImportPreviewing;

    public bool TryGetActiveCustomizePlusProfile(out Guid profileId, out string profileName)
    {
        profileId = Guid.Empty;
        profileName = string.Empty;
        if (_customizePlus == null || !_customizePlus.IsAvailable) return false;
        var active = _customizePlus.GetActiveProfileOnPlayer(0);
        if (!active.HasValue || active.Value == Guid.Empty) return false;
        profileId = active.Value;
        var match = _customizePlus.GetProfiles().FirstOrDefault(p => p.Id == active.Value);
        profileName = string.IsNullOrWhiteSpace(match.Name) ? active.Value.ToString("D") : match.Name;
        return true;
    }

    private PendingReapply _pendingReapply = PendingReapply.None;
    private DateTime _pendingReapplyAtUtc;
    private ModEntry? _pendingMod;
    private WardrobeApplyScope _pendingScope;
    private string? _pendingPreferredRaceCode;
    private List<VanillaItemRef>? _pendingActiveItems;
    private string? _pendingRestoreState;

    /// <summary>同步应用或等待 450ms 补穿期间都为 true，动态提权必须让路。</summary>
    public bool IsApplying => _sessionDepth > 0 || _pendingReapply != PendingReapply.None;
    public bool IsPenumbraTryOnActive => !string.IsNullOrWhiteSpace(_penumbraUnlockedModDir);

    public IReadOnlyList<WardrobeHistoryEntry> History => _history;
    public IReadOnlyDictionary<WardrobeApplyScope, string> ActiveTemporaryMods => _activeTempMods;
    public bool HasTemporaryOutfit => _activeTempMods.Count > 0;
    public bool HasSessionBackup => !string.IsNullOrWhiteSpace(_beforeWardrobeGlamourer) || _beforeWardrobeMods.Count > 0;
    public IReadOnlyCollection<EquipSlot> LockedSlots => _lockedSlots;
    public bool IsSlotLocked(EquipSlot slot) => _lockedSlots.Contains(slot);
    public bool ToggleSlotLock(EquipSlot slot)
    {
        CaptureTryOnHistoryBefore();
        if (!_lockedSlots.Add(slot)) { RemoveIsolatedSlot(slot); _lockedSlots.Remove(slot); _lockedSlotActiveMods.Remove(slot); return false; }
        var active = GetActiveModForSlot(slot); if (!string.IsNullOrWhiteSpace(active?.DirectoryName)) { _lockedSlotActiveMods[slot] = active!.DirectoryName; TryMountIsolatedSlot(slot, active.DirectoryName, null); }
        return true;
    }
    public void ClearAllSlotLocks() { foreach (var slot in _isolatedSlots.Keys.ToList()) RemoveIsolatedSlot(slot); _lockedSlots.Clear(); _lockedSlotActiveMods.Clear(); }
    public void ClearIsolatedSlots() { foreach (var slot in _isolatedSlots.Keys.ToList()) RemoveIsolatedSlot(slot); }

    public IReadOnlyList<IsolatedSlotMount> GetActiveIsolatedSlotsSnapshot() => _isolatedSlots.Select(x => new IsolatedSlotMount { SlotKey = x.Key.ToString(), ModDir = x.Value.ModDir, OptionSnapshot = CloneSettings(x.Value.Options) }).ToList();

    public void RestoreIsolatedSlots(IReadOnlyList<IsolatedSlotMount>? mounts)
    {
        foreach (var slot in _isolatedSlots.Keys.ToList()) RemoveIsolatedSlot(slot);
        if (mounts == null) return;
        foreach (var mount in mounts)
            if (Enum.TryParse<EquipSlot>(mount.SlotKey, true, out var slot)) TryMountIsolatedSlot(slot, mount.ModDir, mount.OptionSnapshot);
    }

    private void RemoveIsolatedSlot(EquipSlot slot)
    {
        if (_isolatedSlots.TryGetValue(slot, out var active))
        {
            _modSource.TryRemoveSlotTemporaryMod(active.Tag, active.CollectionId, active.Priority);
            _isolatedSlots.Remove(slot);
        }
    }

    private bool TryMountIsolatedSlot(EquipSlot slot, string modDir, Dictionary<string, List<string>>? options)
    {
        var col = _modSource.GetCurrentCollection()?.Id ?? Guid.Empty;
        if (col == Guid.Empty || string.IsNullOrWhiteSpace(modDir)) return false;
        var resolved = _slotIsolation.Resolve(modDir, options);
        var filtered = SlotIsolationBuilder.FilterSlotFiles(resolved, slot);
        if (!filtered.Keys.Any(x => x.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))) return false;
        var priority = WardrobeSafetyPolicy.ClothingBasePriority + 25;
        var tag = $"Mixwell_Slot_{slot}";
        RemoveIsolatedSlot(slot);
        if (!_modSource.TryAddSlotTemporaryMod(tag, col, filtered, string.Empty, priority)) return false;
        _isolatedSlots[slot] = (tag, col, priority, modDir, CloneSettings(options));
        return true;
    }
    public ModEntry? GetActiveModForSlot(EquipSlot slot)
    {
        if (_lockedSlotActiveMods.TryGetValue(slot, out var lockedDir)) return _indexService.FindByDir(lockedDir);
        if (_lockedSlots.Contains(slot)) return null;
        var scope = SlotToScope(slot);
        if (scope.HasValue && _activeTempMods.TryGetValue(scope.Value, out var dir)) return _indexService.FindByDir(dir);
        if (_activeTempMods.TryGetValue(WardrobeApplyScope.OutfitSet, out var outfit)) return _indexService.FindByDir(outfit);
        return null;
    }
    private static WardrobeApplyScope? SlotToScope(EquipSlot slot) => slot switch { EquipSlot.Head=>WardrobeApplyScope.Head, EquipSlot.Body=>WardrobeApplyScope.Body, EquipSlot.Hands=>WardrobeApplyScope.Hands, EquipSlot.Legs=>WardrobeApplyScope.Legs, EquipSlot.Feet=>WardrobeApplyScope.Feet, EquipSlot.Ears or EquipSlot.Neck or EquipSlot.Wrists or EquipSlot.RFinger or EquipSlot.LFinger=>WardrobeApplyScope.Accessories, _=>null };
    private static EquipSlot? CategoryToSlot(byte category) => category switch { 3=>EquipSlot.Head, 4=>EquipSlot.Body, 5=>EquipSlot.Hands, 7=>EquipSlot.Legs, 8=>EquipSlot.Feet, 9=>EquipSlot.Ears, 10=>EquipSlot.Neck, 11=>EquipSlot.Wrists, 12=>EquipSlot.RFinger, _=>null };
    private static bool MatchesExactEquipSlot(EquipSlot slot, byte category) => slot switch
    {
        EquipSlot.Head => category == 3,
        EquipSlot.Body => category == 4,
        EquipSlot.Hands => category == 5,
        EquipSlot.Legs => category == 7,
        EquipSlot.Feet => category == 8,
        EquipSlot.Ears => category == 9,
        EquipSlot.Neck => category == 10,
        EquipSlot.Wrists => category == 11,
        EquipSlot.RFinger or EquipSlot.LFinger => category == 12,
        _ => false,
    };
    private TryOnSnapshot CaptureTryOnSnapshot() => new() { ActiveMods = new(_activeTempMods), LockedSlots = new(_lockedSlots), LockedActiveMods = new(_lockedSlotActiveMods), IsolatedSlotMounts = GetActiveIsolatedSlotsSnapshot().ToList(), GlamourerState = _appearance.IsAvailable ? _appearance.CapturePlayerStateBase64() : null };
    private void CaptureTryOnHistoryBefore() { }
    private void RecordTryOnHistory(TryOnSnapshot before) { _tryOnUndo.Add(new TryOnHistoryEntry { Before=before, After=CaptureTryOnSnapshot() }); if (_tryOnUndo.Count>MaxHistory) _tryOnUndo.RemoveAt(0); _tryOnRedo.Clear(); }
    private bool RestoreTryOnSnapshot(TryOnSnapshot snapshot)
    {
        foreach (var dir in _activeTempMods.Values.Except(snapshot.ActiveMods.Values, StringComparer.OrdinalIgnoreCase).Distinct(StringComparer.OrdinalIgnoreCase)) _modSource.TryRemoveTemporaryModOnPlayer(dir);
        foreach (var (scope, dir) in snapshot.ActiveMods) _modSource.TrySetTemporaryModOnPlayer(dir, true, WardrobeSafetyPolicy.ClothingBasePriority, new Dictionary<string,List<string>>());
        _activeTempMods.Clear(); foreach (var pair in snapshot.ActiveMods) _activeTempMods[pair.Key]=pair.Value;
        _lockedSlots.Clear(); foreach (var slot in snapshot.LockedSlots) _lockedSlots.Add(slot); _lockedSlotActiveMods.Clear(); foreach (var pair in snapshot.LockedActiveMods) _lockedSlotActiveMods[pair.Key]=pair.Value;
        RestoreIsolatedSlots(snapshot.IsolatedSlotMounts);
        if (!string.IsNullOrWhiteSpace(snapshot.GlamourerState) && _appearance.IsAvailable) _appearance.ApplyPlayerStateBase64(snapshot.GlamourerState);
        SyncActiveSlotConfig(); return true;
    }
    public bool CanUndoTryOn => _tryOnUndo.Count>0;
    public bool CanRedoTryOn => _tryOnRedo.Count>0;
    public bool UndoTryOnStep() { if (!CanUndoTryOn) return false; var e=_tryOnUndo[^1]; _tryOnUndo.RemoveAt(_tryOnUndo.Count-1); RestoreTryOnSnapshot(e.Before); _tryOnRedo.Add(e); return true; }
    public bool RedoTryOnStep() { if (!CanRedoTryOn) return false; var e=_tryOnRedo[^1]; _tryOnRedo.RemoveAt(_tryOnRedo.Count-1); RestoreTryOnSnapshot(e.After); _tryOnUndo.Add(e); return true; }

    public bool HideSlotOnPlayer(EquipSlot slot)
    {
        var before=CaptureTryOnSnapshot(); if (!_appearance.IsAvailable || !_appearance.TryHideEquipmentSlot(slot)) return false;
        RemoveIsolatedSlot(slot); var scope=SlotToScope(slot); if (scope.HasValue) _activeTempMods.Remove(scope.Value); _lockedSlotActiveMods.Remove(slot); RecordTryOnHistory(before); SyncActiveSlotConfig(); return true;
    }

    public bool ApplyFavoritePiece(FavoriteSlotPiece piece)
    {
        if (piece == null || string.IsNullOrWhiteSpace(piece.ModDir)) return false;
        var slot = Enum.TryParse<EquipSlot>(piece.SlotKey, true, out var parsed) ? parsed : (EquipSlot?)null; if (!slot.HasValue) return false;
        var mod = _indexService.FindByDir(piece.ModDir); if (mod == null) return false;
        if (!string.IsNullOrWhiteSpace(mod.FullPath) && !Directory.Exists(mod.FullPath)) return false;
        var before = CaptureTryOnSnapshot(); var scope = SlotToScope(slot.Value); if (!scope.HasValue) return false;
        if (!_modSource.IsAvailable || !_appearance.IsAvailable) return false;
        EnsureSessionBaseline(out _);
        var settings = piece.OptionSnapshot.Count > 0 ? CloneSettings(piece.OptionSnapshot) : new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        bool isolated = TryMountIsolatedSlot(slot.Value, piece.ModDir, settings);
        bool temporaryEnabled = isolated || _modSource.TrySetTemporaryModOnPlayer(piece.ModDir, true, ComputeTemporaryPriority(mod), settings);
        if (!temporaryEnabled) return false;
        var targetItem = mod.VanillaItems.FirstOrDefault(item => item != null && item.ItemId != 0 && MatchesExactEquipSlot(slot.Value, item.EquipSlotCategory))
                         ?? mod.VanillaItems.FirstOrDefault(item => item != null && item.ItemId != 0 && IsEquipmentSlotAllowed(scope.Value, item.EquipSlotCategory));
        if (targetItem != null && _appearance.EquipItemOnPlayer(targetItem.ItemId, targetItem.EquipSlotCategory))
        {
            _activeTempMods[scope.Value] = piece.ModDir;
            if (_lockedSlots.Contains(slot.Value)) _lockedSlotActiveMods[slot.Value] = piece.ModDir;
            SyncActiveSlotConfig();
            RecordTryOnHistory(before);
            return true;
        }
        if (isolated) RemoveIsolatedSlot(slot.Value);
        else _modSource.TryRemoveTemporaryModOnPlayer(piece.ModDir);
        return false;
    }

    public bool TryOnUnlockedFromPenumbra(ModEntry mod, WardrobeApplyScope scope, out string feedback)
    {
        _sessionDepth++;
        try
        {
            if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName)) { feedback = "找不到要试穿的 Mod。"; return false; }
            if (!_modSource.IsAvailable) { feedback = "Penumbra 未连接，无法试穿。"; return false; }
            if (!_appearance.IsAvailable) { feedback = "Glamourer 未连接，无法试穿。"; return false; }
            if (_autoCapture.IsRunning || _autoCapture.HideUiForCapture) { feedback = "正在自动拍图，请稍后再试穿。"; return false; }
            if (string.IsNullOrWhiteSpace(_beforeWardrobeGlamourer))
            {
                _beforeWardrobeGlamourer = _appearance.CapturePlayerStateBase64();
                _beforeWardrobeCharacterKey = GetCurrentCharacterKey();
            }
            var colId = _indexService.CurrentCollectionId;
            if (colId == Guid.Empty || !_modSource.TryGetModSettings(colId, mod.DirectoryName, out var wasEnabled, out _, out var curSettings))
            { feedback = "Penumbra 当前没有可用合集。"; return false; }
            if (!string.IsNullOrWhiteSpace(_penumbraUnlockedModDir)
                && !string.Equals(_penumbraUnlockedModDir, mod.DirectoryName, StringComparison.OrdinalIgnoreCase)
                && !_penumbraUnlockedWasEnabled && _penumbraUnlockedColId != Guid.Empty)
                _modSource.TrySetModEnabled(_penumbraUnlockedColId, _penumbraUnlockedModDir, false);
            _penumbraUnlockedModDir = mod.DirectoryName;
            _penumbraUnlockedScope = scope;
            _penumbraUnlockedWasEnabled = wasEnabled;
            _penumbraUnlockedColId = colId;
            if (!wasEnabled && !_modSource.TrySetModEnabled(colId, mod.DirectoryName, true))
            { feedback = "无法启用该 Mod 进行试穿。"; return false; }
            var plan = ModActivePathResolver.Resolve(mod, _indexService.LuminaCatalog, CloneSettings(curSettings), null);
            var activeItems = plan.HasParsedActivePaths ? plan.ActiveVanillaItems : null;
            ApplyScopedAppearance(mod, scope, null, activeItems, out var detail);
            ScheduleReapply(mod, scope, null, activeItems);
            _modSource.RedrawSelf();
            feedback = $"已解锁试穿「{(string.IsNullOrWhiteSpace(mod.DisplayName) ? mod.DirectoryName : mod.DisplayName)}」：{detail}";
            return true;
        }
        finally { _sessionDepth--; }
    }

    public bool RestorePenumbraUnlockedTryOn(out string feedback)
    {
        _sessionDepth++;
        try
        {
            RestorePenumbraUnlockedModState();
            return RestoreBeforeWardrobe(out feedback);
        }
        finally { _sessionDepth--; }
    }

    private void RestorePenumbraUnlockedModState()
    {
        if (!string.IsNullOrWhiteSpace(_penumbraUnlockedModDir)
            && !_penumbraUnlockedWasEnabled && _penumbraUnlockedColId != Guid.Empty)
            _modSource.TrySetModEnabled(_penumbraUnlockedColId, _penumbraUnlockedModDir, false);
        _penumbraUnlockedModDir = null;
        _penumbraUnlockedWasEnabled = false;
        _penumbraUnlockedColId = Guid.Empty;
    }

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
        var tryOnBefore = CaptureTryOnSnapshot();
        _sessionDepth++;
        try { var ok = ApplyModInScopeCore(mod, scope, preferredRaceCode, out feedback, out conflictWarning, recordHistory: true); if (ok) RecordTryOnHistory(tryOnBefore); return ok; }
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
        var requestedSlot = scope == WardrobeApplyScope.OutfitSet ? (EquipSlot?)null : scope switch
        {
            WardrobeApplyScope.Head => EquipSlot.Head, WardrobeApplyScope.Body => EquipSlot.Body,
            WardrobeApplyScope.Hands => EquipSlot.Hands, WardrobeApplyScope.Legs => EquipSlot.Legs,
            WardrobeApplyScope.Feet => EquipSlot.Feet, WardrobeApplyScope.Accessories => null,
            _ => null,
        };
        if (requestedSlot.HasValue && _lockedSlots.Contains(requestedSlot.Value))
        {
            feedback = $"已跳过锁定的 {requestedSlot.Value} 槽位";
            conflictWarning = null;
            return true;
        }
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
        if (scope == WardrobeApplyScope.Head
            && applyPlan.RaceSkippedSlots.Any(s => s.Contains("头", StringComparison.Ordinal)))
        {
            var raceName = string.IsNullOrWhiteSpace(normalizedRace) ? "当前种族" : RaceCatalog.GetRaceDisplayName(normalizedRace);
            feedback = $"已拦截：{raceName}不适配该头饰，避免回退原版头饰。";
            conflictWarning = feedback;
            return false;
        }
        var summary = ApplyScopedAppearance(mod, scope, normalizedRace, activeItems, out var detail);
        _lastAppliedGlamourerState = _appearance.IsAvailable ? _appearance.CapturePlayerStateBase64() : null;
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

    public void ClearTemporaryEquipmentKeepHair()
    {
        if (_activeTempMods.Count == 0) return;
        var hairDir = _activeTempMods.TryGetValue(WardrobeApplyScope.Hair, out var h) ? h : null;
        var toRemove = _activeTempMods
            .Where(kv => kv.Key != WardrobeApplyScope.Hair && kv.Key != WardrobeApplyScope.Weapon)
            .Select(kv => kv.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(d => !string.Equals(d, hairDir, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var colId = _modSource.GetCurrentCollection()?.Id ?? Guid.Empty;
        foreach (var dir in toRemove)
        {
            _modSource.TryRemoveTemporaryModOnPlayer(dir);
            if (colId != Guid.Empty && _beforeWardrobeMods.TryGetValue(dir, out var prev) && !prev.Enabled)
            {
                _modSource.TrySetModEnabled(colId, dir, false);
                _beforeWardrobeMods.Remove(dir);
            }
        }
        foreach (var key in _activeTempMods.Keys.Where(k => k != WardrobeApplyScope.Hair && k != WardrobeApplyScope.Weapon).ToList())
            _activeTempMods.Remove(key);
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

    /// <summary>Synchronize a mounted temporary mod after its collection settings change in Penumbra.</summary>
    public void SyncTemporaryModFromCollectionSettings(Guid collectionId, string modDirectory)
    {
        if (_sessionDepth > 0 || string.IsNullOrWhiteSpace(modDirectory) || !_modSource.IsAvailable)
            return;

        try
        {
            if (string.Equals(_penumbraUnlockedModDir, modDirectory, StringComparison.OrdinalIgnoreCase))
            {
                var unlockedColId = collectionId != Guid.Empty ? collectionId : _indexService.CurrentCollectionId;
                var unlockedMod = _indexService.FindByDir(modDirectory);
                if (unlockedColId == Guid.Empty || unlockedMod == null
                    || !_modSource.TryGetModSettings(unlockedColId, modDirectory, out _, out _, out var unlockedSettings)) return;
                var unlockedPlan = ModActivePathResolver.Resolve(unlockedMod, _indexService.LuminaCatalog, CloneSettings(unlockedSettings), null);
                if (unlockedPlan.HasParsedActivePaths && unlockedPlan.ActiveVanillaItems.Count > 0)
                    ApplyScopedAppearance(unlockedMod, _penumbraUnlockedScope, null, unlockedPlan.ActiveVanillaItems, out _);
                return;
            }
            WardrobeApplyScope? mountedScope = null;
            foreach (var (scope, dir) in _activeTempMods)
            {
                if (string.Equals(dir, modDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    mountedScope = scope;
                    break;
                }
            }
            if (!mountedScope.HasValue) return;

            var colId = collectionId != Guid.Empty ? collectionId : _indexService.CurrentCollectionId;
            if (colId == Guid.Empty) return;

            var mod = _indexService.FindByDir(modDirectory)
                      ?? _indexService.GetAllEntriesSnapshot()?.FirstOrDefault(m =>
                          m != null && string.Equals(m.DirectoryName, modDirectory, StringComparison.OrdinalIgnoreCase));
            if (mod == null) return;

            if (!_modSource.TryGetModSettings(colId, mod.DirectoryName, out _, out _, out var currentSettings))
                return;
            var liveSettings = CloneSettings(currentSettings);
            var plan = ModActivePathResolver.Resolve(mod, _indexService.LuminaCatalog, liveSettings, null);
            foreach (var (group, options) in liveSettings)
                plan.EffectiveSettings[group] = options != null ? new List<string>(options) : new List<string>();

            _modSource.TrySetTemporaryModOnPlayer(
                mod.DirectoryName, true, ComputeTemporaryPriority(mod), plan.EffectiveSettings);
            _modSource.RedrawSelf();

            if (plan.HasParsedActivePaths && plan.ActiveVanillaItems.Count > 0)
            {
                ApplyScopedAppearance(mod, mountedScope.Value, null, plan.ActiveVanillaItems, out _);
                ScheduleReapply(mod, mountedScope.Value, null, plan.ActiveVanillaItems);
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] Failed to sync temporary mod settings for {modDirectory}: {ex.Message}");
        }
    }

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

    private string GetCurrentCharacterKey()
    {
        try
        {
            var lp = _objectTable?.LocalPlayer;
            if (lp == null) return string.Empty;
            var name = lp.Name.TextValue;
            var world = lp.HomeWorld.Value.Name.ToString();
            return string.IsNullOrWhiteSpace(name) ? string.Empty : $"{name}@{world}";
        }
        catch { return string.Empty; }
    }

    private bool EnsureSessionBaseline(out string feedback)
    {
        var currentKey = GetCurrentCharacterKey();
        if (!string.IsNullOrWhiteSpace(_beforeWardrobeGlamourer))
        {
            if (!string.IsNullOrWhiteSpace(currentKey)
                && !string.IsNullOrWhiteSpace(_beforeWardrobeCharacterKey)
                && !string.Equals(currentKey, _beforeWardrobeCharacterKey, StringComparison.OrdinalIgnoreCase))
            {
                _beforeWardrobeGlamourer = null;
                _lastAppliedGlamourerState = null;
                _beforeWardrobeCharacterKey = null;
            }
            else
            {
                feedback = string.Empty;
                return true;
            }
        }
        // 取消整套衣橱尚未触发的 450ms 回调，避免它把散件试穿覆盖回来。
        // 自动换装后紧接着叠加本职业绑定武器属于同一轮：保留新套装的延迟补穿（它只补非武器部位，不会盖掉武器）。
        if (!_preserveFreshPresetReapply) _presetService?.CancelPendingForWardrobe();
        _autoCapture.CancelPendingAppearanceCallbacks();
        var original = _appearance.IsAvailable ? _appearance.CapturePlayerStateBase64() : null;
        if (string.IsNullOrWhiteSpace(original)) { feedback = "没能备份开始散件试穿前的原外观，为安全起见没有应用。"; return false; }
        _beforeWardrobeGlamourer = original;
        _beforeWardrobeCharacterKey = currentKey;
        _lastAppliedGlamourerState = original;
        _beforeWardrobeMods.Clear();
        _history.Clear();
        _showingPrevious = false;
        feedback = string.Empty;
        return true;
    }

    /// <summary>角色卡底层（优先级 500）：仅替换角色卡绑定 Mod（面雕/耳尾/底模等），保留 600+ 服装试穿层。</summary>
    public bool ApplyCharacterCardBaseLayer(IReadOnlyList<string>? boundModDirs, string? glamourerBase64, out string feedback)
    {
        if (!_modSource.IsAvailable) { feedback = "Penumbra 未连接，无法切换角色卡底层。"; return false; }
        var nextDirs = (boundModDirs ?? Array.Empty<string>())
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var oldDir in _activeCardBaseMods)
        {
            if (!nextDirs.Contains(oldDir, StringComparer.OrdinalIgnoreCase)
                && !_activeTempMods.Values.Contains(oldDir, StringComparer.OrdinalIgnoreCase))
            {
                _modSource.TryRemoveTemporaryModOnPlayer(oldDir);
            }
        }

        _activeCardBaseMods.Clear();
        int mounted = 0;
        foreach (var dir in nextDirs)
        {
            if (_modSource.TrySetTemporaryModOnPlayer(dir, true, WardrobeSafetyPolicy.CharacterCardPriority, new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)))
            {
                _activeCardBaseMods.Add(dir);
                mounted++;
            }
        }

        _modSource.RedrawSelf();
        bool appearanceOk = true;
        if (!string.IsNullOrWhiteSpace(glamourerBase64) && _appearance.IsAvailable)
            appearanceOk = _appearance.ApplyPlayerStateBase64(glamourerBase64);

        feedback = appearanceOk
            ? $"已切换角色卡底层（挂载 {mounted}/{nextDirs.Count} 个底层 Mod，已保留当前服装层）。"
            : $"已挂载 {mounted}/{nextDirs.Count} 个底层 Mod，但 Glamourer 外观应用未成功。";
        return appearanceOk;
    }

    /// <summary>移除单个临时服装部位（供底部试穿栏点击 × 单独卸下）。</summary>
    public bool RemoveTemporarySlot(WardrobeApplyScope scope, out string feedback)
    {
        if (!_activeTempMods.TryGetValue(scope, out var dir))
        {
            feedback = "该部位当前没有临时试穿项。";
            return false;
        }
        _activeTempMods.Remove(scope);
        _activeTempPriorities.Remove(scope);
        var isolatedSlot = scope switch { WardrobeApplyScope.Head => (EquipSlot?)EquipSlot.Head, WardrobeApplyScope.Body => EquipSlot.Body, WardrobeApplyScope.Hands => EquipSlot.Hands, WardrobeApplyScope.Legs => EquipSlot.Legs, WardrobeApplyScope.Feet => EquipSlot.Feet, _ => null };
        bool wasIsolated = isolatedSlot.HasValue && _isolatedSlots.ContainsKey(isolatedSlot.Value);
        if (isolatedSlot.HasValue) RemoveIsolatedSlot(isolatedSlot.Value);
        if (!wasIsolated && !_activeTempMods.Values.Contains(dir, StringComparer.OrdinalIgnoreCase)
            && !_activeCardBaseMods.Contains(dir, StringComparer.OrdinalIgnoreCase))
        {
            _modSource.TryRemoveTemporaryModOnPlayer(dir);
            var colId = _modSource.GetCurrentCollection()?.Id ?? Guid.Empty;
            if (colId != Guid.Empty && _beforeWardrobeMods.TryGetValue(dir, out var backup) && !backup.Enabled)
            {
                _modSource.TrySetModEnabled(colId, dir, false);
                _beforeWardrobeMods.Remove(dir);
            }
        }
        _modSource.RedrawSelf();
        SyncActiveSlotConfig();
        _saveConfig();
        feedback = $"已卸下{GetScopeDisplayName(scope)}临时试穿。";
        return true;
    }

    /// <summary>供 UI「仅看当前种族可用」筛选头部/发型 Mod。</summary>
    public bool IsModCompatibleWithRace(ModEntry mod, WardrobeApplyScope scope, string? raceCode)
    {
        if (mod == null || string.IsNullOrWhiteSpace(raceCode)) return true;
        var norm = RaceCatalog.NormalizeRaceCode(raceCode);
        if (scope == WardrobeApplyScope.Hair)
        {
            if (mod.HairIdsByRace != null && mod.HairIdsByRace.Count > 0)
                return mod.HairIdsByRace.ContainsKey(norm);
            return true;
        }
        if (scope == WardrobeApplyScope.Head)
        {
            var plan = ModActivePathResolver.Resolve(mod, _indexService.LuminaCatalog, null, norm);
            return !plan.RaceSkippedSlots.Any(s => s.Contains("头", StringComparison.Ordinal));
        }
        return true;
    }

    private bool TryMountTemporary(ModEntry mod, WardrobeApplyScope scope, string? currentRaceCode, out ModActivePathResolver.ResolvedModApplyPlan applyPlan, out string feedback)
    {
        var old = new Dictionary<WardrobeApplyScope, string>(_activeTempMods);
        var desired = new Dictionary<WardrobeApplyScope, string>(_activeTempMods);
        if (scope == WardrobeApplyScope.OutfitSet)
        {
            // 整套接管：清掉其他装备/饰品临时层，但保留发型、武器与 500 层角色卡底层
            foreach (var key in desired.Keys.Where(k => k != WardrobeApplyScope.Hair && k != WardrobeApplyScope.Weapon).ToList())
                desired.Remove(key);
            _nextClothingPriority = WardrobeSafetyPolicy.ClothingBasePriority;
        }
        // 单部位跨页混搭：保留当前 OutfitSet 及其他散件临时层，以更高 600+ 优先级叠加覆盖该单部位。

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

        int layeredPriority = scope == WardrobeApplyScope.OutfitSet
            ? WardrobeSafetyPolicy.ClothingBasePriority
            : Math.Max(WardrobeSafetyPolicy.ClothingBasePriority + 1, ++_nextClothingPriority);
        int tempPriority = Math.Max(ComputeTemporaryPriority(mod), layeredPriority);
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
        _activeTempPriorities[scope] = tempPriority;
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
        var equippedCategories = new HashSet<byte>();
        if (scope != WardrobeApplyScope.Hair && itemsToEquip != null)
        {
            var seenItems = new HashSet<(ulong ItemId, byte Slot)>();
            foreach (var item in itemsToEquip)
            {
                if (item == null || item.ItemId == 0) continue;
                if (!IsEquipmentSlotAllowed(scope, item.EquipSlotCategory)) continue;
                var equipSlot = CategoryToSlot(item.EquipSlotCategory);
                if (equipSlot.HasValue && _lockedSlots.Contains(equipSlot.Value)) continue;
                if (!seenItems.Add((item.ItemId, item.EquipSlotCategory))) continue;
                attemptedEquipment++;
                if (_appearance.EquipItemOnPlayer(item.ItemId, item.EquipSlotCategory))
                {
                    equipped++;
                    equippedCategories.Add(item.EquipSlotCategory);
                }
                else failedEquipment++;
            }
        }

        // 点击「套装」且该套装有实际穿戴装备时，自动卸下（皇帝的新衣隐藏）未被本套装覆盖的其他服装/饰品部位，
        // 避免上一套留下的帽子、手套、项链、下装残留穿模；发型与武器不受影响。
        if (scope == WardrobeApplyScope.OutfitSet && attemptedEquipment > 0)
        {
            if (!equippedCategories.Contains(3)) _appearance.TryHideEquipmentSlot(EquipSlot.Head);
            if (!equippedCategories.Contains(4)) _appearance.TryHideEquipmentSlot(EquipSlot.Body);
            if (!equippedCategories.Contains(5)) _appearance.TryHideEquipmentSlot(EquipSlot.Hands);
            if (!equippedCategories.Contains(7)) _appearance.TryHideEquipmentSlot(EquipSlot.Legs);
            if (!equippedCategories.Contains(8)) _appearance.TryHideEquipmentSlot(EquipSlot.Feet);
            if (!equippedCategories.Contains(9)) _appearance.TryHideEquipmentSlot(EquipSlot.Ears);
            if (!equippedCategories.Contains(10)) _appearance.TryHideEquipmentSlot(EquipSlot.Neck);
            if (!equippedCategories.Contains(11)) _appearance.TryHideEquipmentSlot(EquipSlot.Wrists);
            if (!equippedCategories.Contains(12))
            {
                _appearance.TryHideEquipmentSlot(EquipSlot.RFinger);
                _appearance.TryHideEquipmentSlot(EquipSlot.LFinger);
            }
            // 同时摘下 7.0 面饰/眼镜槽（很多披肩/翅膀/挂件 Mod 挂在 Bonus.Glasses 上），避免残留穿模。
            _appearance.TrySetGlasses(0);
        }

        bool hairAttempted = false, hairApplied = false;
        int hairId = 0;
        // 默认锁死发型：仅在玩家主动于「发型」分类试穿时才切换发型，穿套装绝不改动原有发型。
        if (scope == WardrobeApplyScope.Hair)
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
        WardrobeApplyScope.OutfitSet => equipSlotCategory is 3 or 4 or 5 or 7 or 8 or 9 or 10 or 11 or 12,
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
        => RestoreBeforeWardrobe(out feedback, forceOverwriteExternal: false);

    public bool RestoreBeforeWardrobe(out string feedback, bool forceOverwriteExternal)
    {
        _sessionDepth++;
        try
        {
            RestorePenumbraUnlockedModState();
            bool hasSession = _activeTempMods.Count > 0 || _beforeWardrobeMods.Count > 0 || !string.IsNullOrWhiteSpace(_beforeWardrobeGlamourer);
            if (!hasSession) { feedback = "当前没有进行中的散件试穿会话。"; return false; }
            if (_autoCapture.IsRunning) { feedback = "正在自动拍图，请等结束后再还原外观。"; return false; }

            var currentKey = GetCurrentCharacterKey();
            if (!string.IsNullOrWhiteSpace(currentKey)
                && !string.IsNullOrWhiteSpace(_beforeWardrobeCharacterKey)
                && !string.Equals(currentKey, _beforeWardrobeCharacterKey, StringComparison.OrdinalIgnoreCase))
            {
                _beforeWardrobeGlamourer = null;
                _lastAppliedGlamourerState = null;
                _beforeWardrobeCharacterKey = null;
                feedback = "检测到已切换角色，已跳过旧角色的外观快照还原以防串用。";
                return false;
            }

            if (!forceOverwriteExternal
                && !string.IsNullOrWhiteSpace(_lastAppliedGlamourerState)
                && _appearance.IsAvailable)
            {
                var liveState = _appearance.CapturePlayerStateBase64();
                if (!string.IsNullOrWhiteSpace(liveState)
                    && !string.Equals(liveState, _lastAppliedGlamourerState, StringComparison.Ordinal))
                {
                    feedback = "检测到你在 Glamourer 中手动修改了外观，已停止自动还原以防覆盖（如需强行还原请再次确认）。";
                    return false;
                }
            }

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
                _beforeWardrobeCharacterKey = null;
                _lastAppliedGlamourerState = null;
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
        foreach (var slot in _isolatedSlots.Keys.ToList()) RemoveIsolatedSlot(slot);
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

    /// <summary>
    /// 仅针对当前真正冲突的已启用/临时试穿 Mod 计算最小够用的临时优先级（maxConflict + 1）；
    /// 无冲突时保留原优先级不动，不再硬编码 99999 大数字；撤掉临时层后原优先级完整还原。
    /// </summary>
    private int ComputeTemporaryPriority(ModEntry? mod)
    {
        IReadOnlyList<ModEntry>? all = null;
        try { all = _indexService.GetAllEntriesSnapshot(); }
        catch { /* 忽略快照异常，回退原优先级 */ }
        return ComputeTemporaryPriorityCore(mod, all, _activeTempMods.Values);
    }

    /// <summary>纯逻辑：仅针对当前真正冲突的已启用/临时试穿 Mod 计算最小够用临时优先级（maxConflict + 1）。</summary>
    public static int ComputeTemporaryPriorityCore(ModEntry? mod, IEnumerable<ModEntry>? allEntries, IEnumerable<string>? activeTempModDirs = null)
    {
        if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName)) return 1;
        int basePriority = mod.Priority;
        int maxConflict = int.MinValue;
        if (allEntries != null)
        {
            var tempSet = activeTempModDirs != null
                ? new HashSet<string>(activeTempModDirs, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var conflictSet = mod.ConflictingModDirs != null
                ? new HashSet<string>(mod.ConflictingModDirs, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var itemIds = mod.VanillaItems != null
                ? mod.VanillaItems.Where(i => i != null && i.ItemId != 0).Select(i => i.ItemId).ToHashSet()
                : new HashSet<ulong>();

            foreach (var other in allEntries)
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
                if (_appearance.IsAvailable) _lastAppliedGlamourerState = _appearance.CapturePlayerStateBase64();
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

    public void Dispose()
    {
        foreach (var slot in _isolatedSlots.Keys.ToList()) RemoveIsolatedSlot(slot);
        _pendingReapply = PendingReapply.None;
        _appliedTargetBindingKeys.Clear();
        RestorePenumbraUnlockedModState();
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
