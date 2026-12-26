using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ModAtlas.Services;

/// <summary>
/// SimpleHeels 0.11.x IPC 适配：只使用公开的 ApiVersion/GetLocalPlayer/RegisterPlayer/UnregisterPlayer。
/// 插件未启用或已卸载时静默降级，不把 IPC 异常抛给衣橱。
/// </summary>
public sealed class SimpleHeelsAdapter : IDisposable
{
    public const float MinAutoHeight = -0.10f;
    public const float MaxAutoHeight = 0.35f;
    public const float MinSliderHeight = -0.15f;
    public const float MaxSliderHeight = 0.30f;

    private readonly IPluginLog _log;
    private readonly ICallGateSubscriber<(int Breaking, int Feature)> _apiVersion;
    private readonly ICallGateSubscriber<string> _getLocalPlayer;
    private readonly ICallGateSubscriber<int, string, object> _registerPlayer;
    private readonly ICallGateSubscriber<int, object> _unregisterPlayer;

    private bool _isAvailable;
    private bool _failureLogged;
    private DateTime _lastProbeUtc = DateTime.MinValue;
    private bool _appliedByModAtlas;
    private float? _lastAppliedOffset;

    // ApiVersion 的 wire 版本：本机 SimpleHeels 0.11.1.15 返回 (2, 5)，与程序集版本号不同。
    private const int SupportedApiBreaking = 2;

    // 本机实测：RegisterPlayer 写 IpcAssignedData，UpdateObjectIndex 优先采用该配置；GetLocalPlayer 读取原生规则。
    public SimpleHeelsAdapter(IDalamudPluginInterface pi, IPluginLog log)
    {
        _log = log;
        _apiVersion = pi.GetIpcSubscriber<(int, int)>("SimpleHeels.ApiVersion");
        _getLocalPlayer = pi.GetIpcSubscriber<string>("SimpleHeels.GetLocalPlayer");
        _registerPlayer = pi.GetIpcSubscriber<int, string, object>("SimpleHeels.RegisterPlayer");
        _unregisterPlayer = pi.GetIpcSubscriber<int, object>("SimpleHeels.UnregisterPlayer");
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

    public string StatusText { get; private set; } = "SimpleHeels 未启用";
    public bool HasAppliedOverride => _appliedByModAtlas;

    /// <summary>探测 SimpleHeels IPC；缺失/版本不兼容只更新状态，不抛异常。</summary>
    public bool ProbeAvailability()
    {
        _lastProbeUtc = DateTime.UtcNow;
        try
        {
            var (breaking, feature) = _apiVersion.InvokeFunc();
            bool ready = breaking == SupportedApiBreaking;
            bool changed = ready != _isAvailable;
            _isAvailable = ready;
            StatusText = ready ? $"SimpleHeels IPC v{breaking}.{feature} 就绪" : $"SimpleHeels 版本不兼容 (v{breaking}.{feature})";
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
            StatusText = "SimpleHeels 未启用";
            if (!_failureLogged)
            {
                _failureLogged = true;
                // 未安装/未启用属于正常情况：只记 Debug，不刷红色警告。
                _log.Debug($"[Mixwell] SimpleHeels IPC 暂未就绪（将静默重探）：{ex.Message}");
            }
            return false;
        }
    }

    /// <summary>读取本地玩家当前高跟净高度（米）。我们覆盖生效时返回已注册值；否则解析 GetLocalPlayer JSON。</summary>
    public bool TryGetCurrentHeelOffset(out float offset)
    {
        offset = 0f;
        if (!IsAvailable) return false;
        // SimpleHeels 的 GetLocalPlayer 从原生规则配置构造 JSON（不读取 IpcAssignedData）；
        // 因此自己注册的覆盖生效时，以最近一次成功注册的值为准。
        if (_appliedByModAtlas && _lastAppliedOffset.HasValue)
        {
            offset = _lastAppliedOffset.Value;
            return true;
        }
        try
        {
            var json = _getLocalPlayer.InvokeFunc();
            if (string.IsNullOrWhiteSpace(json)) return false;
            var root = JObject.Parse(json);
            // 原生输出：DefaultOffset 是 GetFirstMatch 的净高度；有临时偏移（表情/姿势）时 TempOffset 优先。
            var tempY = (root["TempOffset"] as JObject)?["Y"] as JValue;
            var defaultY = root["DefaultOffset"] as JValue;
            JToken? number = tempY != null && (tempY.Type == JTokenType.Float || tempY.Type == JTokenType.Integer)
                ? tempY
                : defaultY != null && (defaultY.Type == JTokenType.Float || defaultY.Type == JTokenType.Integer) ? defaultY : null;
            if (number == null) return false;
            var value = number.Value<float>();
            if (float.IsNaN(value) || float.IsInfinity(value)) return false;
            offset = value;
            return true;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] SimpleHeels GetLocalPlayer 解析失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>为本地玩家注册 ModAtlas 的临时高跟覆盖（CharacterConfig JSON）。</summary>
    public bool TrySetLocalHeelOffset(float offset)
    {
        if (!IsAvailable) return false;
        if (float.IsNaN(offset) || float.IsInfinity(offset)) return false;
        try
        {
            // CharacterConfig.GetOffset() 只取 DefaultOffset；IgnoreModelOffsets 保证注册配置直接作为第一匹配项，
            // 不被 SimpleHeels 从鞋模型推断的高度盖过。不填写 TempOffset：它是 SimpleHeels 的临时姿态输出字段。
            var payload = new
            {
                Enabled = true,
                DefaultOffset = offset,
                IgnoreModelOffsets = true,
            };
            var json = JsonConvert.SerializeObject(payload, Formatting.None);
            _registerPlayer.InvokeAction(0, json);
            _appliedByModAtlas = true;
            _lastAppliedOffset = offset;
            return true;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] SimpleHeels RegisterPlayer 暂不可用：{ex.Message}");
            _isAvailable = false;
            return false;
        }
    }

    /// <summary>仅撤销 ModAtlas 通过 RegisterPlayer 注册的覆盖，让 SimpleHeels 恢复自己的鞋子规则/原生高度。</summary>
    public bool TryClearLocalHeelOverride()
    {
        if (!IsAvailable) return false;
        try
        {
            _unregisterPlayer.InvokeAction(0);
            _appliedByModAtlas = false;
            _lastAppliedOffset = null;
            return true;
        }
        catch (Exception ex)
        {
            _log.Debug($"[Mixwell] SimpleHeels UnregisterPlayer 暂不可用：{ex.Message}");
            _isAvailable = false;
            return false;
        }
    }

    /// <summary>内部清理：只有当前覆盖确由 ModAtlas 设置时才注销，不碰用户/其他插件的高跟配置。</summary>
    public void ClearOwnedOverride()
    {
        if (_appliedByModAtlas) TryClearLocalHeelOverride();
    }

    private static readonly Regex CmPattern = new(
        @"(?<![\d.])([+-]?\d+(?:\.\d+)?)\s*(?:cm\b|厘米)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex KeywordThenNumberPattern = new(
        @"(?:heels?|高跟(?:鞋)?|跟高|鞋跟|offset|高度)[\s:=：=~（）()【\[]*([+-]?(?:\d+(?:\.\d+)?|\.\d+))(?:\s*(cm|厘米|mm|毫米|m|米))?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex NumberThenKeywordPattern = new(
        @"(?<![\d.])([+-]?(?:\d+(?:\.\d+)?|\.\d+))\s*(mm|毫米|m|米|cm|厘米)?\s*(?:heels?|高跟(?:鞋)?|跟高|鞋跟|offset)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>解析 Mod 名称/描述中的高跟提示。仅接受 -0.10m..0.35m，版本号/普通数字不会被当成高度。</summary>
    public bool TryParseHeightFromMod(ModEntry entry, out float meters)
        => TryParseHeightFromMod(entry, null, out meters);

    /// <summary>供衣橱把 Penumbra 当前实际选中的子选项名一起交给解析器（不会把未选中的选项算进去）。</summary>
    public bool TryParseHeightFromMod(ModEntry entry, IEnumerable<string>? selectedOptions, out float meters)
    {
        meters = 0f;
        if (entry == null) return false;
        // 玩家实际选中的子选项比笼统的 Mod 描述更具体，优先解析；随后再看名称与描述。
        if (selectedOptions != null)
        {
            foreach (var option in selectedOptions)
                if (TryParseHeightFromText(option, out meters)) return true;
        }
        if (TryParseHeightFromText(entry.DisplayName, out meters)) return true;
        if (TryParseHeightFromText(entry.Description, out meters)) return true;
        return false;
    }

    /// <summary>解析一段元数据文本中的首个合理高跟高度（米）。支持 8cm→0.08、6.5cm→0.065、+0.065 m、heel 0.08。</summary>
    public bool TryParseHeightFromText(string? text, out float meters)
    {
        meters = 0f;
        if (string.IsNullOrWhiteSpace(text)) return false;

        // 1) 明确厘米单位：8cm、+6.5 cm、厘米；小数/整数都按厘米换算，不再猜“8 就是 8m”。
        foreach (Match m in CmPattern.Matches(text))
        {
            if (!float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var cm)) continue;
            var converted = cm / 100f;
            if (IsAutoHeight(converted)) { meters = converted; return true; }
        }

        // 2) 关键词在前：heel(s)/高跟/offset/高度 0.08 或 6.5cm。
        foreach (Match m in KeywordThenNumberPattern.Matches(text))
        {
            if (!TryConvert(m.Groups[1].Value, m.Groups[2].Value, out var converted)) continue;
            if (IsAutoHeight(converted)) { meters = converted; return true; }
        }

        // 3) 数值在前：0.08 heel / +0.065 高跟。
        foreach (Match m in NumberThenKeywordPattern.Matches(text))
        {
            if (!TryConvert(m.Groups[1].Value, m.Groups[2].Value, out var converted)) continue;
            if (IsAutoHeight(converted)) { meters = converted; return true; }
        }
        return false;
    }

    private static bool IsAutoHeight(float value)
        => !float.IsNaN(value) && !float.IsInfinity(value) && value >= MinAutoHeight - 1e-6f && value <= MaxAutoHeight + 1e-6f;

    private static bool TryConvert(string rawNumber, string rawUnit, out float meters)
    {
        meters = 0f;
        if (!float.TryParse(rawNumber, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return false;
        var unit = (rawUnit ?? string.Empty).Trim().ToLowerInvariant();
        if (unit is "cm" or "厘米") value /= 100f;
        else if (unit is "mm" or "毫米") value /= 1000f;
        // m / 米 / 无单位：关键词语境下按米解释；整数 8 会落在范围外，避免误判。
        meters = value;
        return !float.IsNaN(meters) && !float.IsInfinity(meters);
    }

    public void Dispose() => ClearOwnedOverride();
}
