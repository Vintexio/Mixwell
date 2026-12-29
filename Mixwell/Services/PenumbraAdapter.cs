using System;
using System.Collections.Generic;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace ModAtlas.Services;

/// <summary>
/// Penumbra IPC 适配层（解耦原始 IPC 字符串，Penumbra 未启用或版本差异时安全降级不崩溃）。
/// </summary>
public sealed class PenumbraAdapter : IModSourceAdapter
{
    private readonly IDalamudPluginInterface _pi;
    private readonly IPluginLog _log;

    private readonly ICallGateSubscriber<(int Breaking, int Features)> _apiVersion;
    private readonly ICallGateSubscriber<string> _getModDirectory;
    private readonly ICallGateSubscriber<int, (bool ObjectValid, bool IndividualSet, (Guid Id, string Name) EffectiveCollection)> _getCollectionForObject;
    private readonly ICallGateSubscriber<Dictionary<string, string>> _getModList;
    private readonly ICallGateSubscriber<Guid, string, string, bool, (int ErrorCode, (bool Enabled, int Priority, IDictionary<string, IList<string>> Settings, bool Inherited, bool Temporary)? Data)> _getModSettings;
    private readonly ICallGateSubscriber<Guid, string, string, bool, int> _trySetMod;
    private readonly ICallGateSubscriber<Guid, string, string, int, int> _trySetModPriority;
    private readonly ICallGateSubscriber<Guid, string, string, string, string, int> _trySetModSetting;
    private readonly ICallGateSubscriber<Guid, string, string, string, IReadOnlyList<string>, int> _trySetModSettings;
    private readonly ICallGateSubscriber<string, int> _installMod;
    private readonly RedrawObject _redrawObject;
    private const int TempKey = 0x4D41544C;
    private const string TempSource = "Mixwell";
    private readonly SetTemporaryModSettingsPlayer _setTempModSettingsPlayer;
    private readonly RemoveTemporaryModSettingsPlayer _removeTempModSettingsPlayer;
    private readonly RemoveAllTemporaryModSettingsPlayer _removeAllTempModSettingsPlayer;
    private readonly AddTemporaryMod _addTemporaryMod;
    private readonly RemoveTemporaryMod _removeTemporaryMod;
    private readonly OpenMainWindow _openMainWindow;
    private readonly GetCollections _getCollections;
    private readonly SetCollectionForObject _setCollectionForObject;
    private readonly ICallGateSubscriber<string, object> _postEnabledDraw;
    private Luna.EventSubscriber<ModSettingChange, Guid, string, bool>? _modSettingChanged;
    private Action<string>? _postEnabledDrawCallback;
    private Action<ModSettingChange, Guid, string, bool>? _modSettingChangedCallback;

    public bool IsAvailable { get; private set; }
    public string StatusText { get; private set; } = "检测中...";

    public PenumbraAdapter(IDalamudPluginInterface pi, IPluginLog log)
    {
        _pi = pi;
        _log = log;

        _apiVersion = _pi.GetIpcSubscriber<(int, int)>("Penumbra.ApiVersion.V5");
        _getModDirectory = _pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
        _getCollectionForObject = _pi.GetIpcSubscriber<int, (bool, bool, (Guid, string))>("Penumbra.GetCollectionForObject.V5");
        _getModList = _pi.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList");
        _getModSettings = _pi.GetIpcSubscriber<Guid, string, string, bool, (int, (bool, int, IDictionary<string, IList<string>>, bool, bool)?)>("Penumbra.GetCurrentModSettings.V5");
        _trySetMod = _pi.GetIpcSubscriber<Guid, string, string, bool, int>("Penumbra.TrySetMod.V5");
        _trySetModPriority = _pi.GetIpcSubscriber<Guid, string, string, int, int>("Penumbra.TrySetModPriority.V5");
        _trySetModSetting = _pi.GetIpcSubscriber<Guid, string, string, string, string, int>("Penumbra.TrySetModSetting.V5");
        _trySetModSettings = _pi.GetIpcSubscriber<Guid, string, string, string, IReadOnlyList<string>, int>("Penumbra.TrySetModSettings.V5");
        _installMod = _pi.GetIpcSubscriber<string, int>("Penumbra.InstallMod.V5");
        _redrawObject = new RedrawObject(_pi);
        _setTempModSettingsPlayer = new SetTemporaryModSettingsPlayer(_pi);
        _removeTempModSettingsPlayer = new RemoveTemporaryModSettingsPlayer(_pi);
        _removeAllTempModSettingsPlayer = new RemoveAllTemporaryModSettingsPlayer(_pi);
        _addTemporaryMod = new AddTemporaryMod(_pi);
        _removeTemporaryMod = new RemoveTemporaryMod(_pi);
        _openMainWindow = new OpenMainWindow(_pi);
        _getCollections = new GetCollections(_pi);
        _setCollectionForObject = new SetCollectionForObject(_pi);
        _postEnabledDraw = _pi.GetIpcSubscriber<string, object>("Penumbra.PostEnabledDraw");
        ProbeAvailability();
    }

    public void ProbeAvailability()
    {
        try
        {
            var (breaking, features) = _apiVersion.InvokeFunc();
            IsAvailable = breaking >= 5;
            StatusText = IsAvailable ? $"Penumbra IPC v{breaking}.{features} 已连接" : $"Penumbra API 版本过低 (v{breaking}.{features})";
        }
        catch
        {
            IsAvailable = false;
            StatusText = "Penumbra 未启用";
        }
    }

    public string? GetModDirectory()
    {
        try
        {
            var dir = _getModDirectory.InvokeFunc();
            IsAvailable = true;
            return dir;
        }
        catch
        {
            return null;
        }
    }

    public (Guid Id, string Name)? GetCurrentCollection()
    {
        try
        {
            var res = _getCollectionForObject.InvokeFunc(0);
            IsAvailable = true;
            return res.EffectiveCollection;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] 获取 Penumbra 当前合集失败：{ex.Message}");
            ProbeAvailability();
            return null;
        }
    }

    public Dictionary<string, string> GetModList()
    {
        try
        {
            return _getModList.InvokeFunc() ?? new Dictionary<string, string>();
        }
        catch
        {
            return new Dictionary<string, string>();
        }
    }

    public bool TryGetModSettings(Guid collectionId, string modDir, out bool enabled, out int priority, out Dictionary<string, List<string>> settings)
    {
        enabled = false;
        priority = 0;
        settings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var (ec, data) = _getModSettings.InvokeFunc(collectionId, modDir, string.Empty, true);
            if (ec != 0 || data == null) return false;

            enabled = data.Value.Enabled;
            priority = data.Value.Priority;
            if (data.Value.Settings != null)
            {
                foreach (var (k, v) in data.Value.Settings)
                    settings[k] = new List<string>(v);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TrySetModEnabled(Guid collectionId, string modDir, bool enabled)
    {
        try
        {
            var ec = _trySetMod.InvokeFunc(collectionId, modDir, string.Empty, enabled);
            return ec == 0 || ec == 1; // 0=Success, 1=NothingChanged
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 切换 Mod 状态失败 ({modDir})：{ex.Message}");
            return false;
        }
    }

    public bool TrySetModPriority(Guid collectionId, string modDir, int priority)
    {
        try
        {
            var ec = _trySetModPriority.InvokeFunc(collectionId, modDir, string.Empty, priority);
            return ec == 0 || ec == 1; // 0=Success, 1=NothingChanged
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 调整 Mod 优先级失败 ({modDir})：{ex.Message}");
            return false;
        }
    }

    public bool TrySetModSetting(Guid collectionId, string modDir, string groupName, string optionName)
    {
        try
        {
            var ec = _trySetModSetting.InvokeFunc(collectionId, modDir, string.Empty, groupName, optionName);
            return ec == 0 || ec == 1; // 0=Success, 1=NothingChanged
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 切换 Mod 子选项失败 ({modDir}/{groupName})：{ex.Message}");
            return false;
        }
    }

    public bool TrySetModSettings(Guid collectionId, string modDir, string groupName, IReadOnlyList<string> optionNames)
    {
        try
        {
            var ec = _trySetModSettings.InvokeFunc(collectionId, modDir, string.Empty, groupName, optionNames);
            return ec == 0 || ec == 1; // 0=Success, 1=NothingChanged
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 写入 Mod 子选项组失败 ({modDir}/{groupName})：{ex.Message}");
            return false;
        }
    }

    public bool TryInstallMod(string modPackagePath)
    {
        try
        {
            return _installMod.InvokeFunc(modPackagePath) == 0;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 调用 Penumbra 导入失败 ({modPackagePath})：{ex.Message}");
            return false;
        }
    }

    public void RedrawSelf()
    {
        try
        {
            _redrawObject.Invoke(0, RedrawType.Redraw);
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] RedrawSelf 失败：{ex.Message}");
        }
    }

    // ===================== Stage 1：Penumbra 临时层 / 打开主窗口 =====================

    public bool TrySetTemporaryModOnPlayer(string modDir, bool enabled, int priority, Dictionary<string, List<string>>? settings = null)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(modDir)) return false;
        try
        {
            // Penumbra IPC 的 settings 参数不能为 null：选项为空时传空字典（继承 Mod 当前选项），
            // 避免 CS8604，也避免部分 Penumbra 版本在反序列化 null 时拒绝临时层挂载。
            var roSettings = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            if (settings != null)
            {
                foreach (var (k, v) in settings)
                    roSettings[k] = v != null ? new List<string>(v) : new List<string>();
            }
            var ec = _setTempModSettingsPlayer.Invoke(0, modDir, false, enabled, priority, roSettings, TempSource, TempKey);
            if (ec == PenumbraApiEc.Success || ec == PenumbraApiEc.NothingChanged) return true;
            _log.Warning($"[Mixwell] 设置临时 Mod 失败 ({modDir})：{ec}");
            return false;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 设置临时 Mod 异常 ({modDir})：{ex.Message}");
            return false;
        }
    }

    public bool TryAddSlotTemporaryMod(string tag, Guid collectionId, Dictionary<string, string> filePaths, string manipString, int priority)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(tag) || collectionId == Guid.Empty || filePaths == null || filePaths.Count == 0) return false;
        try
        {
            var ec = _addTemporaryMod.Invoke(tag, collectionId, filePaths, manipString ?? string.Empty, priority);
            if (ec == PenumbraApiEc.Success || ec == PenumbraApiEc.NothingChanged) return true;
            _log.Warning($"[Mixwell] slot temporary add returned {ec} ({tag})");
        }
        catch (Exception ex) { _log.Warning($"[Mixwell] slot temporary add failed ({tag}): {ex.Message}"); }
        return false;
    }

    public bool TryRemoveSlotTemporaryMod(string tag, Guid collectionId, int priority)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(tag) || collectionId == Guid.Empty) return false;
        try
        {
            var ec = _removeTemporaryMod.Invoke(tag, collectionId, priority);
            if (ec == PenumbraApiEc.Success || ec == PenumbraApiEc.NothingChanged) return true;
            _log.Warning($"[Mixwell] slot temporary remove returned {ec} ({tag})");
        }
        catch (Exception ex) { _log.Warning($"[Mixwell] slot temporary remove failed ({tag}): {ex.Message}"); }
        return false;
    }

    public bool TryRemoveTemporaryModOnPlayer(string modDir)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(modDir)) return false;
        try
        {
            var ec = _removeTempModSettingsPlayer.Invoke(0, modDir, TempKey);
            if (ec == PenumbraApiEc.Success || ec == PenumbraApiEc.NothingChanged) return true;
            _log.Debug($"[Mixwell] 移除临时 Mod 返回 {ec} ({modDir})");
            return false;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] 移除临时 Mod 异常 ({modDir})：{ex.Message}");
            return false;
        }
    }

    public bool TryRemoveAllTemporaryModsOnPlayer()
    {
        if (!IsAvailable) return false;
        try
        {
            var ec = _removeAllTempModSettingsPlayer.Invoke(0, TempKey);
            if (ec == PenumbraApiEc.Success || ec == PenumbraApiEc.NothingChanged) return true;
            _log.Debug($"[Mixwell] 清空临时 Mod 返回 {ec}");
            return false;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] 清空临时 Mod 异常：{ex.Message}");
            return false;
        }
    }

    public bool TryOpenModInPenumbra(string modDir)
        => TryOpenModInPenumbra(modDir, string.Empty);

    public bool TryOpenModInPenumbra(string modDir, string modName)
    {
        try
        {
            var ec = _openMainWindow.Invoke(TabType.Mods, modDir ?? string.Empty, modName ?? string.Empty);
            if (ec != PenumbraApiEc.Success && ec != PenumbraApiEc.NothingChanged)
            {
                _log.Warning($"[Mixwell] 打开 Penumbra Mod 窗口返回 {ec} ({modDir})");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 打开 Penumbra 窗口失败：{ex.Message}");
            return false;
        }
    }

    // ===================== Wave 2B：Penumbra 集合快捷切换 =====================

    public IReadOnlyList<(Guid Id, string Name)> GetCollections()
    {
        var result = new List<(Guid Id, string Name)>();
        if (!IsAvailable) return result;
        try
        {
            var dict = _getCollections.Invoke();
            if (dict == null) return result;
            foreach (var kv in dict)
                result.Add((kv.Key, kv.Value ?? string.Empty));
            result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] 获取 Penumbra 集合列表失败：{ex.Message}");
        }
        return result;
    }

    public bool TrySetLocalPlayerCollection(Guid collectionId)
    {
        if (collectionId == Guid.Empty)
        {
            _log.Warning("[Mixwell] 切换 Penumbra 集合失败：collectionId 为空。");
            return false;
        }
        if (!IsAvailable) return false;
        try
        {
            // SetCollectionForObject(gameObjectIdx, collectionId, allowCreateNew, allowDelete)
            var (ec, previous) = _setCollectionForObject.Invoke(0, collectionId, true, false);
            if (ec == PenumbraApiEc.Success || ec == PenumbraApiEc.NothingChanged)
            {
                _log.Information($"[Mixwell] 本地玩家集合切换返回 {ec}：{previous?.Name} -> {collectionId}");
                try { _redrawObject.Invoke(0, RedrawType.Redraw); }
                catch (Exception rex) { _log.Debug($"[Mixwell] 集合切换后重绘失败：{rex.Message}"); }
                IsAvailable = true;
                return true;
            }
            _log.Warning($"[Mixwell] 切换 Penumbra 本地玩家集合返回 {ec} (collection={collectionId})");
            return false;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 切换 Penumbra 本地玩家集合异常：{ex.Message}");
            ProbeAvailability();
            return false;
        }
    }

    public void SubscribeModSettingChanged(Action<Guid, string> callback)
    {
        try
        {
            _modSettingChanged?.Dispose();

            _modSettingChangedCallback = (type, collectionId, modDirectory, _) =>
            {
                if (type is ModSettingChange.EnableState
                    or ModSettingChange.MultiEnableState
                    or ModSettingChange.Priority
                    or ModSettingChange.TemporaryMod
                    or ModSettingChange.TemporarySetting)
                    return;
                callback(collectionId, modDirectory);
            };
            _modSettingChanged = ModSettingChanged.Subscriber(_pi, _modSettingChangedCallback);
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] Penumbra.ModSettingChanged subscription failed: {ex.Message}");
        }
    }

    public void SubscribePostEnabledDraw(Action<string> callback)
    {
        try
        {
            if (_postEnabledDrawCallback != null)
                _postEnabledDraw.Unsubscribe(_postEnabledDrawCallback);
            _postEnabledDrawCallback = callback;
            _postEnabledDraw.Subscribe(callback);
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] 订阅 Penumbra.PostEnabledDraw 失败：{ex.Message}");
        }
    }

    public void Dispose()
    {
        try
        {
            if (_postEnabledDrawCallback != null)
            {
                _postEnabledDraw.Unsubscribe(_postEnabledDrawCallback);
                _postEnabledDrawCallback = null;
            }
            if (_modSettingChangedCallback != null)
            {
                _modSettingChanged?.Dispose();
                _modSettingChanged = null;
                _modSettingChangedCallback = null;
            }
        }
        catch
        {
        }
    }
}
