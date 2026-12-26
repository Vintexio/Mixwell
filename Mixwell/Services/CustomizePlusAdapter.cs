using System;
using System.Collections.Generic;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace ModAtlas.Services;

/// <summary>
/// Customize+ 2.x IPC 适配（2.2.1.3 实测）：只读角色/预设列表并通过官方 Profile.* IPC 启停预设。
/// 插件未启用或返回错误码时改为空结果/false，绝不抛给角色卡流程，也不影响 Glamourer 变身本身。
/// </summary>
public sealed class CustomizePlusAdapter : IDisposable
{
    // 类型与 CustomizePlus 2.2.1.3 的 Profile.List 返回类型一致（ValueTuple 6）。
    private readonly ICallGateSubscriber<(int Breaking, int Feature)> _apiVersion;
    private readonly ICallGateSubscriber<bool> _isValid;
    private readonly ICallGateSubscriber<IList<(Guid Id, string Name, string Path, List<(string Plugin, ushort WorldId, byte Race, ushort DataId)> Characters, int Priority, bool IsEnabled)>> _getList;
    private readonly ICallGateSubscriber<ushort, (int Code, Guid? ProfileId)> _getActive;
    private readonly ICallGateSubscriber<Guid, int> _enable;
    private readonly ICallGateSubscriber<Guid, int> _disable;
    private readonly IPluginLog _log;

    // ApiVersion 的 wire 版本：本机 CustomizePlus 2.2.1.3 的 CustomizePlusIpc._apiVersion 实测为 (6, 4)。
    private const int SupportedApiBreaking = 6;
    private bool _isAvailable;
    private bool _failureLogged;
    private DateTime _lastProbeUtc = DateTime.MinValue;

    public CustomizePlusAdapter(IDalamudPluginInterface pi, IPluginLog log)
    {
        _log = log;
        // 名称取自本机 SimpleHeels.IPC+CustomizePlus 的实测订阅，以及 CustomizePlus.Api.CustomizePlusIpc 的 EzIPC 方法。
        _apiVersion = pi.GetIpcSubscriber<(int, int)>("CustomizePlus.General.GetApiVersion");
        _isValid = pi.GetIpcSubscriber<bool>("CustomizePlus.General.IsValid");
        _getList = pi.GetIpcSubscriber<IList<(Guid, string, string, List<(string, ushort, byte, ushort)>, int, bool)>>("CustomizePlus.Profile.GetList");
        _getActive = pi.GetIpcSubscriber<ushort, (int, Guid?)>("CustomizePlus.Profile.GetActiveProfileIdOnCharacter");
        _enable = pi.GetIpcSubscriber<Guid, int>("CustomizePlus.Profile.EnableByUniqueId");
        _disable = pi.GetIpcSubscriber<Guid, int>("CustomizePlus.Profile.DisableByUniqueId");
        ProbeAvailability();
    }

    public bool IsAvailable
    {
        get
        {
            if (!_isAvailable && (DateTime.UtcNow - _lastProbeUtc).TotalSeconds >= 2.0)
                ProbeAvailability();
            return _isAvailable;
        }
    }

    public string StatusText { get; private set; } = "Customize+ 未启用";

    public bool ProbeAvailability()
    {
        _lastProbeUtc = DateTime.UtcNow;
        try
        {
            var (breaking, feature) = _apiVersion.InvokeFunc();
            bool ready = breaking == SupportedApiBreaking && _isValid.InvokeFunc();
            bool changed = ready != _isAvailable;
            _isAvailable = ready;
            StatusText = ready ? $"Customize+ IPC v{breaking}.{feature} 就绪" : breaking != SupportedApiBreaking ? $"Customize+ API 版本不兼容 (v{breaking}.{feature})" : "Customize+ 暂不可用";
            if (ready)
            {
                _failureLogged = false;
                if (changed) _log.Information($"[Mixwell] {StatusText}");
            }
            return ready;
        }
        catch (Exception ex)
        {
            _isAvailable = false;
            StatusText = "Customize+ 未启用";
            if (!_failureLogged)
            {
                _failureLogged = true;
                _log.Debug($"[Mixwell] Customize+ IPC 暂未就绪（将静默重探）：{ex.Message}");
            }
            return false;
        }
    }

    /// <summary>列出可绑定的身材预设（ID、名称、当前是否启用）。未启用时返回空列表。</summary>
    public IReadOnlyList<(Guid Id, string Name, bool IsEnabled)> GetProfiles()
    {
        if (!IsAvailable) return Array.Empty<(Guid, string, bool)>();
        try
        {
            var list = _getList.InvokeFunc();
            if (list == null) return Array.Empty<(Guid, string, bool)>();
            var result = new List<(Guid, string, bool)>();
            foreach (var item in list)
            {
                if (item.Id == Guid.Empty) continue;
                var name = string.IsNullOrWhiteSpace(item.Name) ? item.Id.ToString("D") : item.Name.Trim();
                result.Add((item.Id, name, item.IsEnabled));
            }
            return result;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] Customize+ GetList 暂不可用：{ex.Message}");
            return Array.Empty<(Guid, string, bool)>();
        }
    }

    /// <summary>读取指定角色（默认本地玩家 objectIndex=0）当前生效的 Customize+ 预设；ErrorCode 非 0 或无预设返回 null。</summary>
    public Guid? GetActiveProfileOnPlayer(ushort objectIndex = 0)
    {
        if (!IsAvailable) return null;
        try
        {
            var (code, id) = _getActive.InvokeFunc(objectIndex);
            return code == 0 ? id : null;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] Customize+ GetActiveProfileIdOnCharacter 暂不可用：{ex.Message}");
            return null;
        }
    }

    public bool TryEnableProfile(Guid profileId)
    {
        if (profileId == Guid.Empty || !IsAvailable) return false;
        try
        {
            return _enable.InvokeFunc(profileId) == 0;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] Customize+ EnableByUniqueId 暂不可用：{ex.Message}");
            return false;
        }
    }

    public bool TryDisableProfile(Guid profileId)
    {
        if (profileId == Guid.Empty || !IsAvailable) return false;
        try
        {
            // ErrorCode 0=Success，3=ProfileNotFound：预设已经不存在，原先由我们启用的身材自然也不再生效。
            var code = _disable.InvokeFunc(profileId);
            return code == 0 || code == 3;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] Customize+ DisableByUniqueId 暂不可用：{ex.Message}");
            return false;
        }
    }

    public void Dispose() { }
}
