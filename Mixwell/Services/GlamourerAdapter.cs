using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;
using Newtonsoft.Json.Linq;

namespace ModAtlas.Services;

public sealed record GlamourerDesignInspectResult(Guid DesignId, string Name, bool HasCustomize, string? CustomizeJson, string RaceCode, string RaceDisplayName, List<CharacterCardModState> AssociatedMods);
public sealed record GlamourerOutfitSlotItem(string SlotKey, string SlotLabel, ulong ItemId);
public sealed record GlamourerOutfitDesignInspectResult(Guid DesignId, string DisplayName, bool HasEquipment, List<GlamourerOutfitSlotItem> EquippedSlots, List<CharacterCardModState> AssociatedMods, string? StateBase64);

/// <summary>
/// Glamourer IPC 适配层（直接使用 Glamourer.Api.IpcSubscribers，100% 匹配本机 Glamourer SP 1.7.1.6）。
/// </summary>
public sealed class GlamourerAdapter : IAppearanceAdapter, IDisposable
{
    private const uint LockKey = 0;

    private readonly IPluginLog _log;
    private readonly IDalamudPluginInterface _pi;
    private readonly ApiVersion _apiVersion;
    private readonly GetStateBase64 _getStateBase64;
    private readonly GetState _getState;
    private readonly ApplyState _applyState;
    private readonly RevertState _revertState;
    private readonly SetItem _setItem;
    private readonly SetMetaState _setMetaState;
    private readonly SetBonusItem _setBonusItem;
    private readonly GetDesignList _getDesignList;
    private readonly GetDesignBase64 _getDesignBase64;
    private readonly GetDesignJObject _getDesignJObject;
    private readonly ApplyDesign _applyDesign;

    private bool _isAvailable;
    private DateTime _lastProbeUtc = DateTime.MinValue;
    private bool _probeFailureLogged;
    private readonly List<IDisposable> _stateSubscriptions = new();

    public bool IsAvailable
    {
        get
        {
            // 若启动时 ModAtlas 比 Glamourer 更早加载，后续自动每 2 秒静默重探一次直到连上
            if (!_isAvailable && (DateTime.UtcNow - _lastProbeUtc).TotalSeconds >= 2.0)
                ProbeAvailability();
            return _isAvailable;
        }
    }

    public string StatusText { get; private set; } = "检测中...";

    public GlamourerAdapter(IDalamudPluginInterface pi, IPluginLog log)
    {
        _log = log;
        _pi = pi;

        _apiVersion = new ApiVersion(pi);
        _getStateBase64 = new GetStateBase64(pi);
        _getState = new GetState(pi);
        _applyState = new ApplyState(pi);
        _revertState = new RevertState(pi);
        _setItem = new SetItem(pi);
        _setMetaState = new SetMetaState(pi);
        _setBonusItem = new SetBonusItem(pi);
        _getDesignList = new GetDesignList(pi);
        _getDesignBase64 = new GetDesignBase64(pi);
        _getDesignJObject = new GetDesignJObject(pi);
        _applyDesign = new ApplyDesign(pi);

        ProbeAvailability();
    }

    public void ProbeAvailability()
    {
        _lastProbeUtc = DateTime.UtcNow;
        try
        {
            var (major, minor) = _apiVersion.Invoke();
            bool ready = major >= 1;
            bool changed = ready != _isAvailable;
            _isAvailable = ready;
            StatusText = ready ? $"Glamourer IPC v{major}.{minor} 就绪" : $"Glamourer 版本不兼容 (v{major}.{minor})";
            if (ready)
            {
                _probeFailureLogged = false;
                if (changed)
                    _log.Information($"[Mixwell] {StatusText}");
            }
        }
        catch (Exception ex)
        {
            _isAvailable = false;
            StatusText = "Glamourer 未启用（等待加载...）";
            if (!_probeFailureLogged)
            {
                _probeFailureLogged = true;
                _log.Warning($"[Mixwell] Glamourer IPC 暂未就绪（将自动重连）：{ex.Message}");
            }
        }
    }

    /// <summary>订阅 Glamourer 状态变化。事件参数为对象指针，空指针代表本地玩家事件。</summary>
    public void SubscribePlayerStateChanged(Action<nint> callback)
    {
        if (callback == null) return;
        try
        {
            _stateSubscriptions.Add(StateChanged.Subscriber(_pi, ptr => callback(ptr)));
        }
        catch (Exception ex) { _log.Debug($"[Mixwell] Glamourer StateChanged 订阅不可用：{ex.Message}"); }
    }

    public void SubscribePlayerStateChangedWithType(Action<nint, StateChangeType> callback)
    {
        if (callback == null) return;
        try { _stateSubscriptions.Add(StateChangedWithType.Subscriber(_pi, (ptr, type) => callback(ptr, type))); }
        catch (Exception ex) { _log.Debug($"[Mixwell] Glamourer StateChangedWithType 订阅不可用：{ex.Message}"); }
    }

    public string? CapturePlayerStateBase64()
    {
        try
        {
            var (ec, base64) = _getStateBase64.Invoke(0, LockKey);
            return ec == GlamourerApiEc.Success ? base64 : null;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 捕获 Glamourer 外观快照失败：{ex.Message}");
            ProbeAvailability();
            return null;
        }
    }

    public bool ApplyPlayerStateBase64(string stateBase64, int objectIndex = 0)
    {
        try
        {
            return _applyState.Invoke(stateBase64, objectIndex, LockKey, ApplyFlag.Equipment | ApplyFlag.Customization) == GlamourerApiEc.Success;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 还原 Glamourer 外观失败：{ex.Message}");
            return false;
        }
    }

    public bool RevertPlayer()
    {
        try
        {
            return _revertState.Invoke(0, LockKey, ApplyFlag.Equipment | ApplyFlag.Customization) == GlamourerApiEc.Success;
        }
        catch
        {
            return false;
        }
    }

    // 必须用 List<byte> 而非 byte[]：Newtonsoft.Json 会把 byte[] 序列化成 Base64 字符串 "AAA=" 导致 IPC 反序列化 IReadOnlyList<byte> 失败
    private static readonly IReadOnlyList<byte> DefaultStains = new List<byte> { 0, 0 };

    public bool EquipItemOnPlayer(ulong itemId, byte equipSlotCategory)
    {
        var apiEquipSlot = MapToGlamourerApiSlot(equipSlotCategory);
        if (apiEquipSlot == null) return false;

        try
        {
            var ec = _setItem.Invoke(0, apiEquipSlot.Value, itemId, DefaultStains, LockKey, ApplyFlag.Equipment);
            if (ec != GlamourerApiEc.Success)
                _log.Warning($"[Mixwell] Glamourer SetItem 返回 {ec} (ItemId={itemId}, Slot={apiEquipSlot})");
            return ec == GlamourerApiEc.Success;
        }
        catch (Exception ex)
        {
            var inner = ex.InnerException ?? ex;
            _log.Warning(inner, $"[Mixwell] Glamourer 穿戴装备失败 (ItemId={itemId}, Slot={apiEquipSlot})：{inner.Message}");
            return false;
        }
    }

    private static ApiEquipSlot? MapToGlamourerApiSlot(byte equipSlotCategory) => equipSlotCategory switch
    {
        3 => ApiEquipSlot.Head,
        4 => ApiEquipSlot.Body,
        5 => ApiEquipSlot.Hands,
        7 => ApiEquipSlot.Legs,
        8 => ApiEquipSlot.Feet,
        9 => ApiEquipSlot.Ears,
        10 => ApiEquipSlot.Neck,
        11 => ApiEquipSlot.Wrists,
        12 => ApiEquipSlot.RFinger,
        1 or 13 => ApiEquipSlot.MainHand,
        2 or 14 => ApiEquipSlot.OffHand,
        _ => null
    };

    private bool _hairDiagnosticsLogged;

    /// <summary>
    /// 通过 Glamourer 切换玩家发型：读取当前完整外观 → 只改 Customize 中的发型字段 → 以 Customization 掩码回写。
    /// 兼容 { "Value": n, "Apply": true } 对象与直接数值两种结构；字段名大小写不敏感（1.7.1.6 实际为 "Hairstyle"）。
    /// </summary>
    public bool SetHairStyleOnPlayer(int hairId)
    {
        if (hairId < 0)
        {
            _log.Warning($"[Mixwell] 无效的发型编号 #{hairId}，跳过 Glamourer 切换。");
            return false;
        }

        try
        {
            var (ec, state) = _getState.Invoke(0, LockKey);
            if (ec != GlamourerApiEc.Success || state == null)
            {
                _log.Warning($"[Mixwell] Glamourer GetState 返回 {ec}，无法读取当前外观，发型 #{hairId} 未切换。");
                return false;
            }

            if (state["Customize"] is not JObject customize)
            {
                LogHairStructureOnce("state 缺少 Customize 对象", state);
                return false;
            }

            var hairProp = customize.Properties()
                .FirstOrDefault(p => p.Name.Equals("HairStyle", StringComparison.OrdinalIgnoreCase));
            if (hairProp == null)
            {
                LogHairStructureOnce("Customize 中未找到 Hairstyle/HairStyle 字段", state);
                return false;
            }

            switch (hairProp.Value)
            {
                case JObject hairObj:
                    hairObj["Value"] = hairId;
                    // Glamourer 解析对象字段时 Apply 默认 false，必须显式置 true 才会真正应用该部位
                    hairObj["Apply"] = true;
                    break;
                case JValue { Type: JTokenType.Integer }:
                    hairProp.Value = hairId;
                    break;
                default:
                    LogHairStructureOnce($"Customize[\"{hairProp.Name}\"] 既不是对象也不是整数", state);
                    return false;
            }

            var applyEc = _applyState.Invoke(state, 0, LockKey, ApplyFlag.Customization);
            if (applyEc == GlamourerApiEc.Success)
            {
                _log.Information($"[Mixwell] 已切换 Glamourer 发型为 #{hairId}（Customize[\"{hairProp.Name}\"]）。");
                return true;
            }

            _log.Warning($"[Mixwell] Glamourer ApplyState 切换发型 #{hairId} 失败：{applyEc}");
            return false;
        }
        catch (Exception ex)
        {
            var inner = ex.InnerException ?? ex;
            _log.Warning(inner, $"[Mixwell] 切换 Glamourer 发型 #{hairId} 异常：{inner.Message}");
            return false;
        }
    }

    // ===================== Stage 1：局部应用 / Customize 读写 =====================

    private static readonly string[] WeaponSlotKeys = { "MainHand", "OffHand" };

    /// <summary>把 Glamourer 的 StateBase64 解码为 JObject；兼容纯 Base64(UTF8) 与 Base64(GZip(UTF8))。</summary>
    private static bool TryDecodeStateBase64(string? stateBase64, out JObject state)
    {
        state = null!;
        if (string.IsNullOrWhiteSpace(stateBase64)) return false;
        try
        {
            var bytes = Convert.FromBase64String(stateBase64);
            // Glamourer 1.7.x 的状态可能在 GZip 头 (0x1F 0x8B) 之前带 1~N 字节版本/格式前缀：
            // 在前 4 字节内定位 GZip 魔数，从 gzipOffset 起切片解压。
            int gzipOffset = FindGzipMagicOffset(bytes, 4);
            if (gzipOffset >= 0)
            {
                using var ms = new MemoryStream(bytes, gzipOffset, bytes.Length - gzipOffset);
                using var gz = new GZipStream(ms, CompressionMode.Decompress);
                using var outMs = new MemoryStream();
                gz.CopyTo(outMs);
                bytes = outMs.ToArray();
            }
            var text = Encoding.UTF8.GetString(bytes).Trim('\0', ' ', '\r', '\n', '\t', '\uFEFF');
            // 非 GZip 或解压后仍带前缀时，直接定位第一个 '{' 作为 JSON 对象起点。
            if (text.Length == 0 || text[0] != '{')
            {
                int brace = text.IndexOf('{');
                if (brace > 0) text = text.Substring(brace);
            }
            var token = JToken.Parse(text);
            if (token is not JObject obj) return false;
            state = obj;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>在 bytes 的前 searchLimit 字节内查找 GZip 魔数 0x1F 0x8B 的起始下标；找不到返回 -1。</summary>
    private static int FindGzipMagicOffset(byte[] bytes, int searchLimit)
    {
        if (bytes == null || bytes.Length < 2) return -1;
        int maxStart = Math.Min(searchLimit, bytes.Length - 1);
        for (int i = 0; i < maxStart; i++)
        {
            if (bytes[i] == 0x1F && bytes[i + 1] == 0x8B) return i;
        }
        return -1;
    }

    private static JProperty? FindProp(JObject? obj, string name)
        => obj?.Properties().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>判断解码后的 JSON 是否为 Glamourer 设计快照（含 Identifier/FileVersion，各部位带 Apply 开关），而非实时角色状态。</summary>
    public static bool IsGlamourerDesignJson(JObject? state)
        => state != null && FindProp(state, "Identifier") != null && FindProp(state, "FileVersion") != null;

    public bool IsGlamourerDesignBase64(string? stateBase64)
        => TryDecodeStateBase64(stateBase64, out var state) && IsGlamourerDesignJson(state);

    /// <summary>Glamourer 设计中仅 Apply=true 的部位才生效；实时角色状态默认全部生效。</summary>
    public static bool ShouldApplyDesignField(JObject? obj, bool isDesign)
    {
        if (obj == null) return false;
        if (!isDesign) return true;
        return FindProp(obj, "Apply")?.Value is JValue v && v.Type == JTokenType.Boolean && v.Value<bool>();
    }

    /// <summary>
    /// 将 Glamourer 设计中未勾选 Apply 的部位（以及 includeWeapon=false 时的武器槽）回填为当前角色状态，
    /// 避免“只勾了发型的设计”在 ApplyState 时把身上原有衣服、捏脸、种族一起覆盖掉。
    /// </summary>
    public static void FilterGlamourerDesignFields(JObject incoming, JObject? currentState, bool includeWeapon)
    {
        bool isDesign = IsGlamourerDesignJson(incoming);
        void SyncSection(string sectionName, bool checkWeaponSlots)
        {
            if (FindProp(incoming, sectionName)?.Value is not JObject inSec) return;
            var curSec = FindProp(currentState, sectionName)?.Value as JObject;
            foreach (var prop in inSec.Properties().ToList())
            {
                bool isWeapon = checkWeaponSlots && WeaponSlotKeys.Any(w => w.Equals(prop.Name, StringComparison.OrdinalIgnoreCase));
                bool keepIncoming = (!isWeapon || includeWeapon)
                    && (prop.Value is JObject slotObj ? ShouldApplyDesignField(slotObj, isDesign) : !isDesign);
                if (keepIncoming) continue;

                var curProp = FindProp(curSec, prop.Name);
                if (curProp != null) prop.Value = curProp.Value.DeepClone();
                else prop.Remove();
            }
        }

        if (isDesign)
        {
            SyncSection("Equipment", checkWeaponSlots: true);
            SyncSection("Customize", checkWeaponSlots: false);
            SyncSection("Bonus", checkWeaponSlots: false);
        }
        else if (!includeWeapon && FindProp(incoming, "Equipment")?.Value is JObject incomingEquip)
        {
            var currentEquip = FindProp(currentState, "Equipment")?.Value as JObject;
            foreach (var slotName in WeaponSlotKeys)
            {
                var incomingProp = FindProp(incomingEquip, slotName);
                var currentProp = FindProp(currentEquip, slotName);
                if (currentProp != null)
                {
                    var cloned = currentProp.Value.DeepClone();
                    if (incomingProp != null) incomingProp.Value = cloned;
                    else incomingEquip[slotName] = cloned;
                }
                else
                {
                    incomingProp?.Remove();
                }
            }
        }
    }

    /// <summary>
    /// 应用 Glamourer 外观快照。includeWeapon=false 时保留当前手里武器；若快照是 Glamourer 设计，
    /// 还会按各部位 Apply 开关过滤，只应用设计里真正勾选的部位（如仅发型），保留身上原有穿搭。
    /// </summary>
    private static readonly HashSet<string> EquipmentMaterialSlots = new(StringComparer.OrdinalIgnoreCase) { "Head", "Body", "Hands", "Legs", "Feet", "Ears", "Neck", "Wrists", "RFinger", "LFinger", "MainHand", "OffHand" };
    private static bool IsNonEquipmentMaterialKey(string key) => key.Contains("Customize", StringComparison.OrdinalIgnoreCase) || key.Contains("Skin", StringComparison.OrdinalIgnoreCase) || key.Contains("Face", StringComparison.OrdinalIgnoreCase) || key.Contains("Hair", StringComparison.OrdinalIgnoreCase) || key.Contains("Tail", StringComparison.OrdinalIgnoreCase) || key.Contains("Ear", StringComparison.OrdinalIgnoreCase);
    private static bool IsEquipmentMaterialKey(string key, bool includeWeapon)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        if (EquipmentMaterialSlots.Contains(key)) return includeWeapon || (!key.Equals("MainHand", StringComparison.OrdinalIgnoreCase) && !key.Equals("OffHand", StringComparison.OrdinalIgnoreCase));
        if (IsNonEquipmentMaterialKey(key)) return false;
        if (key.Contains("MainHand", StringComparison.OrdinalIgnoreCase) || key.Contains("OffHand", StringComparison.OrdinalIgnoreCase)) return includeWeapon;
        return key.All(ch => char.IsDigit(ch) || ch is '|' or ':' or '_' or '-' or '.');
    }
    private static string? MaterialEntrySlot(JToken token)
    {
        if (token is not JObject obj) return null;
        foreach (var name in new[] { "Slot", "SlotName", "Name", "Key", "Id", "Identifier" }) { var v = obj.Properties().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value; if (v is JValue j && (j.Type == JTokenType.String || j.Type == JTokenType.Integer)) return j.ToString(); }
        return null;
    }
    public static void SyncEquipmentMaterials(JObject incoming, JObject? currentState, bool includeWeapon)
    {
        var im = FindProp(incoming, "Materials")?.Value; var cm = FindProp(currentState, "Materials")?.Value;
        if (im is JObject io) { var r = cm is JObject co ? (JObject)co.DeepClone() : new JObject(); foreach (var p in io.Properties()) if (IsEquipmentMaterialKey(p.Name, includeWeapon)) r[p.Name] = p.Value.DeepClone(); foreach (var p in r.Properties().ToList()) if (IsEquipmentMaterialKey(p.Name, includeWeapon) && !io.Properties().Any(x => x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase))) p.Remove(); incoming["Materials"] = r; return; }
        if (im is JArray ia) { var r = new JArray(); if (cm is JArray ca) foreach (var x in ca) if (!IsEquipmentMaterialKey(MaterialEntrySlot(x) ?? string.Empty, includeWeapon)) r.Add(x.DeepClone()); foreach (var x in ia) if (IsEquipmentMaterialKey(MaterialEntrySlot(x) ?? string.Empty, includeWeapon)) r.Add(x.DeepClone()); incoming["Materials"] = r; return; }
        incoming["Materials"] = cm switch { JObject co => new JObject(co.Properties().Where(p => !IsEquipmentMaterialKey(p.Name, includeWeapon)).Select(p => new JProperty(p.Name, p.Value.DeepClone()))), JArray ca => new JArray(ca.Where(x => !IsEquipmentMaterialKey(MaterialEntrySlot(x) ?? string.Empty, includeWeapon)).Select(x => x.DeepClone())), _ => new JObject() };
    }
    public bool ApplyPlayerStateBase64Partial(string stateBase64, bool includeWeapon, int objectIndex = 0)
    {
        try
        {
            if (!TryDecodeStateBase64(stateBase64, out var incoming) || incoming == null) return _applyState.Invoke(stateBase64, objectIndex, LockKey, ApplyFlag.Equipment | ApplyFlag.Customization) == GlamourerApiEc.Success;
            JObject? currentState = null; try { var (curEc, curState) = _getState.Invoke(objectIndex, LockKey); if (curEc == GlamourerApiEc.Success) currentState = curState; } catch { }
            var customize = FindProp(currentState, "Customize")?.Value; if (customize != null) incoming["Customize"] = customize.DeepClone();
            FilterGlamourerDesignFields(incoming, currentState, includeWeapon); if (customize != null) incoming["Customize"] = customize.DeepClone(); SyncEquipmentMaterials(incoming, currentState, includeWeapon);
            // Customize 已锁定为当前值，使用完整标志确保 Equipment 与 Materials 应用且不改脸型体型。
            return _applyState.Invoke(incoming, objectIndex, LockKey, ApplyFlag.Equipment | ApplyFlag.Customization) == GlamourerApiEc.Success;
        }
        catch { return false; }
    }    /// <summary>
    /// 严格白名单局部应用：从目标当前外观出发，只把 incoming 中允许的装备键/Customize 键覆盖进去。
    /// 解码失败或读不到目标当前外观时返回 false，绝不回退到全量 ApplyState，避免衣橱越权改色/改其他部位。
    /// </summary>
    public bool ApplyPlayerStateBase64Scoped(string stateBase64, IReadOnlyCollection<string> equipmentSlots, IReadOnlyCollection<string> customizeFields, int objectIndex = 0)
    {
        if (string.IsNullOrWhiteSpace(stateBase64) || equipmentSlots == null || customizeFields == null) return false;
        bool applyEquipment = equipmentSlots.Count > 0;
        bool applyCustomization = customizeFields.Count > 0;
        if (!applyEquipment && !applyCustomization) return false;

        try
        {
            if (!TryDecodeStateBase64(stateBase64, out var incoming))
            {
                _log.Warning("[Mixwell] 局部外观 Base64 解码失败，已拒绝应用（不回退全量）。");
                return false;
            }
            var (curEc, curState) = _getState.Invoke(objectIndex, LockKey);
            if (curEc != GlamourerApiEc.Success || curState == null)
            {
                _log.Warning($"[Mixwell] 无法读取目标 {objectIndex} 当前外观（{curEc}），已拒绝局部应用以避免覆盖其他槽位。");
                return false;
            }

            var merged = (JObject)curState.DeepClone();
            bool wildcard = equipmentSlots.Any(s => s == "*");
            if (applyEquipment)
            {
                if (incoming["Equipment"] is not JObject incomingEquipment)
                {
                    _log.Debug("[Mixwell] 局部应用：incoming 缺少 Equipment，装备分支保持不变。");
                }
                else if (wildcard)
                {
                    merged["Equipment"] = incomingEquipment.DeepClone();
                }
                else
                {
                    if (merged["Equipment"] is not JObject targetEquipment)
                    {
                        targetEquipment = new JObject();
                        merged["Equipment"] = targetEquipment;
                    }
                    foreach (var slot in equipmentSlots.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var sourceProp = FindProp(incomingEquipment, slot);
                        if (sourceProp == null) continue;
                        var existing = FindProp(targetEquipment, sourceProp.Name);
                        if (existing != null) existing.Value = sourceProp.Value.DeepClone();
                        else targetEquipment.Add(sourceProp.Name, sourceProp.Value.DeepClone());
                    }
                }
            }

            bool customWildcard = customizeFields.Any(s => s == "*");
            if (applyCustomization)
            {
                if (incoming["Customize"] is not JObject incomingCustomize)
                {
                    _log.Debug("[Mixwell] 局部应用：incoming 缺少 Customize，Customize 分支保持不变。");
                }
                else if (customWildcard)
                {
                    merged["Customize"] = incomingCustomize.DeepClone();
                }
                else
                {
                    if (merged["Customize"] is not JObject targetCustomize)
                    {
                        targetCustomize = new JObject();
                        merged["Customize"] = targetCustomize;
                    }
                    foreach (var field in customizeFields.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var sourceProp = FindProp(incomingCustomize, field);
                        if (sourceProp == null) continue;
                        var existing = FindProp(targetCustomize, sourceProp.Name);
                        if (existing != null) existing.Value = sourceProp.Value.DeepClone();
                        else targetCustomize.Add(sourceProp.Name, sourceProp.Value.DeepClone());
                    }
                }
            }

            var flags = (applyEquipment ? ApplyFlag.Equipment : 0) | (applyCustomization ? ApplyFlag.Customization : 0);
            var ec = _applyState.Invoke(merged, objectIndex, LockKey, flags);
            if (ec != GlamourerApiEc.Success)
                _log.Warning($"[Mixwell] Glamourer 白名单局部应用返回 {ec} (object={objectIndex}, equipment={applyEquipment}, customize={applyCustomization})");
            return ec == GlamourerApiEc.Success;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] Glamourer 白名单局部应用异常，已拒绝回退全量：{ex.Message}");
            return false;
        }
    }

    /// <summary>获取目标 Glamourer State 中 Customize 节点的 JSON（肤色/瞳色/发色/挑染/唇色/妆容色等）。</summary>
    public string? CaptureCustomizeJson(int objectIndex = 0)
    {
        try
        {
            var (ec, state) = _getState.Invoke(objectIndex, LockKey);
            if (ec != GlamourerApiEc.Success || state == null) return null;
            var customize = state["Customize"] as JObject;
            return customize?.ToString(Newtonsoft.Json.Formatting.None);
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 捕获 Glamourer Customize 失败：{ex.Message}");
            return null;
        }
    }

    private static readonly string[] HairRelatedCustomizeFields = { "Hairstyle", "HairColor", "Highlights", "HighlightsColor" };

    /// <summary>
    /// 仅用给定 Customize JSON 覆盖目标 Customize，并以 ApplyFlag.Customization 写回（不动衣服和武器）。
    /// includeHair=false 时保留目标当前的发型与发色/挑染字段。
    /// </summary>
    public bool ApplyCustomizeJson(string customizeJson, bool includeHair, int objectIndex = 0)
    {
        if (string.IsNullOrWhiteSpace(customizeJson))
        {
            _log.Warning("[Mixwell] ApplyCustomizeJson：customizeJson 为空，跳过。");
            return false;
        }

        try
        {
            var incomingToken = JToken.Parse(customizeJson);
            if (incomingToken is not JObject incomingCustomize)
            {
                _log.Warning("[Mixwell] ApplyCustomizeJson：customizeJson 不是 JSON 对象，跳过。");
                return false;
            }

            JObject state;
            JObject? currentCustomize = null;
            try
            {
                var (ec, curState) = _getState.Invoke(objectIndex, LockKey);
                if (ec == GlamourerApiEc.Success && curState != null)
                {
                    state = (JObject)curState.DeepClone();
                    currentCustomize = state["Customize"] as JObject;
                }
                else
                {
                    state = new JObject();
                }
            }
            catch (Exception ex)
            {
                _log.Debug($"[Mixwell] ApplyCustomizeJson 读取当前外观失败，使用仅含 Customize 的状态：{ex.Message}");
                state = new JObject();
            }

            if (!includeHair)
            {
                foreach (var field in HairRelatedCustomizeFields)
                {
                    var curProp = FindProp(currentCustomize, field);
                    var incProp = FindProp(incomingCustomize, field);
                    if (curProp != null)
                    {
                        var cloned = curProp.Value.DeepClone();
                        if (incProp != null) incProp.Value = cloned;
                        else incomingCustomize[curProp.Name] = cloned;
                    }
                    else
                    {
                        incProp?.Remove();
                    }
                }
            }

            currentCustomize ??= new JObject();
            foreach (var prop in incomingCustomize.Properties())
            {
                if (!includeHair && HairRelatedCustomizeFields.Any(x => x.Equals(prop.Name, StringComparison.OrdinalIgnoreCase))) continue;
                if (prop.Value is JObject designField)
                {
                    var apply = FindProp(designField, "Apply")?.Value;
                    if (apply?.Type == JTokenType.Boolean && !apply.Value<bool>()) continue;
                    var value = FindProp(designField, "Value")?.Value;
                    if (value == null) continue;
                    var target = FindProp(currentCustomize, prop.Name);
                    if (target?.Value is JObject targetObj)
                    {
                        targetObj["Value"] = value.DeepClone();
                        targetObj["Apply"] = true;
                    }
                    else currentCustomize[prop.Name] = value.DeepClone();
                }
                else
                {
                    currentCustomize[prop.Name] = prop.Value.DeepClone();
                }
            }
            state["Customize"] = currentCustomize;
            var applyEc = _applyState.Invoke(state, objectIndex, LockKey, ApplyFlag.Customization);
            if (applyEc != GlamourerApiEc.Success)
                _log.Warning($"[Mixwell] Glamourer 应用 Customize 返回 {applyEc}");
            return applyEc == GlamourerApiEc.Success;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] Glamourer 应用 Customize 异常：{ex.Message}");
            return false;
        }
    }

    private void LogHairStructureOnce(string reason, JObject state)
    {
        if (_hairDiagnosticsLogged) return;
        _hairDiagnosticsLogged = true;

        var topKeys = string.Join(", ", state.Properties().Select(p => p.Name));
        var customizeKeys = state["Customize"] is JObject customize
            ? string.Join(", ", customize.Properties().Select(p => p.Name))
            : "<无 Customize>";
        _log.Warning($"[Mixwell] Glamourer 外观结构与预期不符（{reason}）；state 键名=[{topKeys}]；Customize 键名=[{customizeKeys}]");
    }


    // ===================== Wave 2B：Glamourer 深度快捷操控 =====================

    /// <summary>EquipSlot → (Glamourer.Api.Enums.ApiEquipSlot, GetState JSON 中的 Equipment 键名)。</summary>
    private static bool TryMapEquipSlot(EquipSlot slot, out ApiEquipSlot apiSlot, out string jsonKey)
    {
        switch (slot)
        {
            case EquipSlot.MainHand: apiSlot = ApiEquipSlot.MainHand; jsonKey = "MainHand"; return true;
            case EquipSlot.OffHand: apiSlot = ApiEquipSlot.OffHand; jsonKey = "OffHand"; return true;
            case EquipSlot.Head: apiSlot = ApiEquipSlot.Head; jsonKey = "Head"; return true;
            case EquipSlot.Body: apiSlot = ApiEquipSlot.Body; jsonKey = "Body"; return true;
            case EquipSlot.Hands: apiSlot = ApiEquipSlot.Hands; jsonKey = "Hands"; return true;
            case EquipSlot.Legs: apiSlot = ApiEquipSlot.Legs; jsonKey = "Legs"; return true;
            case EquipSlot.Feet: apiSlot = ApiEquipSlot.Feet; jsonKey = "Feet"; return true;
            case EquipSlot.Ears: apiSlot = ApiEquipSlot.Ears; jsonKey = "Ears"; return true;
            case EquipSlot.Neck: apiSlot = ApiEquipSlot.Neck; jsonKey = "Neck"; return true;
            case EquipSlot.Wrists: apiSlot = ApiEquipSlot.Wrists; jsonKey = "Wrists"; return true;
            case EquipSlot.RFinger: apiSlot = ApiEquipSlot.RFinger; jsonKey = "RFinger"; return true;
            case EquipSlot.LFinger: apiSlot = ApiEquipSlot.LFinger; jsonKey = "LFinger"; return true;
            default: apiSlot = default; jsonKey = string.Empty; return false;
        }
    }

    private static string MetaKindToJsonKey(string metaKind) => (metaKind ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "hat" or "hatstate" or "helmet" => "Hat",
        "visor" or "visorstate" => "Visor",
        "weapon" or "weaponstate" => "Weapon",
        _ => string.Empty,
    };

    private static bool TryMapMetaKind(string metaKind, out MetaFlag flag, out string jsonKey, out string valueField)
    {
        switch ((metaKind ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "hat": case "hatstate": case "helmet":
                flag = MetaFlag.HatState; jsonKey = "Hat"; valueField = "Show"; return true;
            case "visor": case "visorstate":
                flag = MetaFlag.VisorState; jsonKey = "Visor"; valueField = "IsToggled"; return true;
            case "weapon": case "weaponstate":
                flag = MetaFlag.WeaponState; jsonKey = "Weapon"; valueField = "Show"; return true;
            default:
                flag = 0; jsonKey = string.Empty; valueField = string.Empty; return false;
        }
    }

    private static bool TryGetTokenUInt(JToken? token, out uint value)
    {
        value = 0;
        if (token is JValue jv)
        {
            switch (jv.Type)
            {
                case JTokenType.Integer:
                    try { value = unchecked((uint)jv.Value<long>()); return true; } catch { value = 0; return false; }
                case JTokenType.Float:
                    value = (uint)Math.Max(0, Math.Min(uint.MaxValue, jv.Value<double>()));
                    return true;
                case JTokenType.String:
                    return uint.TryParse(jv.Value<string>(), out value);
                case JTokenType.Boolean:
                    value = jv.Value<bool>() ? 1u : 0u;
                    return true;
            }
        }
        if (token is JObject jo && jo["Value"] != null)
            return TryGetTokenUInt(jo["Value"], out value);
        return false;
    }

    private static bool TryGetTokenULong(JToken? token, out ulong value)
    {
        value = 0;
        if (token is JValue jv)
        {
            switch (jv.Type)
            {
                case JTokenType.Integer:
                    switch (jv.Value)
                    {
                        case ulong u: value = u; return true;
                        case long l when l >= 0: value = (ulong)l; return true;
                        case uint ui: value = ui; return true;
                        case int i when i >= 0: value = (ulong)i; return true;
                        case ushort us: value = us; return true;
                        case short sh when sh >= 0: value = (ulong)sh; return true;
                        case byte by: value = by; return true;
                        case sbyte sb when sb >= 0: value = (ulong)sb; return true;
                        case System.Numerics.BigInteger bi when bi >= 0 && bi <= ulong.MaxValue: value = (ulong)bi; return true;
                        default: value = 0; return false;
                    }
                case JTokenType.Float:
                    double d = jv.Value<double>();
                    if (double.IsNaN(d) || d <= 0d) { value = 0; return true; }
                    value = d >= ulong.MaxValue ? ulong.MaxValue : (ulong)d;
                    return true;
                case JTokenType.String:
                    return ulong.TryParse(jv.Value<string>(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
                case JTokenType.Boolean:
                    value = jv.Value<bool>() ? 1UL : 0UL;
                    return true;
            }
        }
        if (token is JObject jo && jo["Value"] != null)
            return TryGetTokenULong(jo["Value"], out value);
        return false;
    }

    private static byte ReadByteField(JObject? obj, string name)
    {
        if (obj == null) return 0;
        var prop = FindProp(obj, name);
        return prop != null && TryGetTokenUInt(prop.Value, out var v) ? (byte)Math.Min(255u, v) : (byte)0;
    }

    private bool TryReadCurrentState(int objectIndex, out JObject? state)
    {
        state = null;
        if (!IsAvailable) return false;
        try
        {
            var (ec, cur) = _getState.Invoke(objectIndex, LockKey);
            if (ec != GlamourerApiEc.Success || cur == null)
            {
                _log.Warning($"[Mixwell] Glamourer 读取外观状态失败：{ec} (objectIndex={objectIndex})");
                return false;
            }
            state = cur;
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] Glamourer 读取外观状态异常：{ex.Message}");
            return false;
        }
    }

    private static bool TryGetEquipmentSlotObject(JObject state, string jsonKey, out JObject? slotObj)
    {
        slotObj = null;
        var equip = FindProp(state, "Equipment")?.Value as JObject;
        if (equip == null) return false;
        slotObj = FindProp(equip, jsonKey)?.Value as JObject;
        return slotObj != null;
    }

    /// <summary>头盔 / 面罩 / 武器显示开关（Glamourer SetMetaState，ApplyFlag.Once 临时切换）。</summary>
    public bool TrySetMetaState(string metaKind, bool value, int objectIndex = 0)
    {
        if (!TryMapMetaKind(metaKind, out var flag, out _, out _))
        {
            _log.Warning($"[Mixwell] 未知的 MetaState 类型：{metaKind}");
            return false;
        }
        if (!IsAvailable) return false;
        try
        {
            var ec = _setMetaState.Invoke(objectIndex, flag, value, LockKey, ApplyFlag.Once);
            if (ec != GlamourerApiEc.Success)
            {
                _log.Warning($"[Mixwell] Glamourer SetMetaState({flag}={value}) 返回 {ec} (objectIndex={objectIndex})");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] Glamourer SetMetaState 异常：{ex.Message}");
            ProbeAvailability();
            return false;
        }
    }

    /// <summary>读取当前状态 JSON 中 Equipment.Hat.Show / Visor.IsToggled / Weapon.Show。</summary>
    public bool TryGetMetaState(string metaKind, out bool value, int objectIndex = 0)
    {
        value = false;
        if (!TryMapMetaKind(metaKind, out _, out var jsonKey, out var valueField)) return false;
        if (!TryReadCurrentState(objectIndex, out var state) || state == null) return false;
        var equip = FindProp(state, "Equipment")?.Value as JObject;
        var metaObj = equip != null ? FindProp(equip, jsonKey)?.Value as JObject : null;
        var token = metaObj != null ? FindProp(metaObj, valueField)?.Value : null;
        if (token == null) return false;
        if (token.Type == JTokenType.Boolean) { value = token.Value<bool>(); return true; }
        if (token.Type == JTokenType.Integer) { value = token.Value<long>() != 0; return true; }
        try { value = token.Value<bool>(); return true; } catch { return false; }
    }

    /// <summary>Glamourer 原生「空槽（Nothing）」ItemId：真正清空该部位，不会触发替换了皇帝的新衣的披肩/饰品 Mod。</summary>
    public static ulong GetNothingItemId(EquipSlot slot) => slot switch
    {
        EquipSlot.Head => 4294967164UL,
        EquipSlot.Body => 4294967163UL,
        EquipSlot.Hands => 4294967162UL,
        EquipSlot.Legs => 4294967160UL,
        EquipSlot.Feet => 4294967159UL,
        EquipSlot.Ears => 4294967158UL,
        EquipSlot.Neck => 4294967157UL,
        EquipSlot.Wrists => 4294967156UL,
        EquipSlot.RFinger or EquipSlot.LFinger => 4294967155UL,
        _ => 0UL,
    };

    /// <summary>皇帝的新衣原版道具 ID；武器无对应隐藏道具返回 0。</summary>
    public static uint GetEmperorItemId(EquipSlot slot) => slot switch
    {
        EquipSlot.Head => 10032u,
        EquipSlot.Body => 10033u,
        EquipSlot.Hands => 10034u,
        EquipSlot.Legs => 10035u,
        EquipSlot.Feet => 10036u,
        EquipSlot.Neck => 9292u,
        EquipSlot.Ears => 9293u,
        EquipSlot.Wrists => 9294u,
        EquipSlot.RFinger or EquipSlot.LFinger => 9295u,
        _ => 0u,
    };

    /// <summary>一键隐藏/卸下部位：优先写入 Glamourer 原生空槽 Nothing（避免命中替换了皇帝的新衣的披肩/饰品 Mod），不支持时回退皇帝的新衣。</summary>
    public bool TryHideEquipmentSlot(EquipSlot slot, int objectIndex = 0)
    {
        if (!TryMapEquipSlot(slot, out var apiSlot, out _))
        {
            _log.Warning($"[Mixwell] 该部位不支持隐藏/卸下：{slot}");
            return false;
        }
        var nothingId = GetNothingItemId(slot);
        var emperorId = GetEmperorItemId(slot);
        if (nothingId == 0 && emperorId == 0)
        {
            _log.Warning($"[Mixwell] 该部位不支持隐藏/卸下：{slot}");
            return false;
        }
        if (!IsAvailable) return false;
        try
        {
            if (nothingId != 0)
            {
                var ecNothing = _setItem.Invoke(objectIndex, apiSlot, nothingId, DefaultStains, LockKey, ApplyFlag.Once);
                if (ecNothing == GlamourerApiEc.Success) return true;
                _log.Debug($"[Mixwell] Glamourer 空槽卸载 {slot} 返回 {ecNothing}，回退皇帝的新衣");
            }
            if (emperorId == 0) return false;
            var ec = _setItem.Invoke(objectIndex, apiSlot, emperorId, DefaultStains, LockKey, ApplyFlag.Once);
            if (ec != GlamourerApiEc.Success)
            {
                _log.Warning($"[Mixwell] Glamourer 隐藏部位 {slot} 返回 {ec} (objectIndex={objectIndex})");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] Glamourer 隐藏部位异常：{ex.Message}");
            ProbeAvailability();
            return false;
        }
    }

    /// <summary>7.0 双通道染色：读取当前槽 ItemId，仅替换 Stain/Stain2，不换装备。</summary>
    public bool TrySetSlotDyes(EquipSlot slot, byte stain1, byte stain2, int objectIndex = 0)
    {
        if (!TryMapEquipSlot(slot, out var apiSlot, out var jsonKey)) return false;
        if (!IsAvailable) return false;
        if (!TryReadCurrentState(objectIndex, out var state) || state == null) return false;
        if (!TryGetEquipmentSlotObject(state, jsonKey, out var slotObj) || slotObj == null)
        {
            _log.Warning($"[Mixwell] 当前状态中缺少装备槽 {jsonKey}，无法染色。");
            return false;
        }
        var itemProp = FindProp(slotObj, "ItemId");
        if (itemProp == null || !TryGetTokenULong(itemProp.Value, out var itemId) || itemId == 0)
        {
            _log.Warning($"[Mixwell] 装备槽 {jsonKey} 无有效 ItemId，无法染色。");
            return false;
        }
        try
        {
            var stains = new List<byte> { stain1, stain2 };
            var ec = _setItem.Invoke(objectIndex, apiSlot, itemId, stains, LockKey, ApplyFlag.Once);
            if (ec != GlamourerApiEc.Success)
            {
                _log.Warning($"[Mixwell] Glamourer 槽位 {slot} 染色返回 {ec} (itemId={itemId}, stains={stain1}/{stain2})");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] Glamourer 槽位染色异常：{ex.Message}");
            ProbeAvailability();
            return false;
        }
    }

    /// <summary>读取当前状态 JSON 中对应部位的 Stain / Stain2。</summary>
    public bool TryGetCurrentSlotDyes(EquipSlot slot, out byte stain1, out byte stain2, int objectIndex = 0)
    {
        stain1 = 0; stain2 = 0;
        if (!TryMapEquipSlot(slot, out _, out var jsonKey)) return false;
        if (!TryReadCurrentState(objectIndex, out var state) || state == null) return false;
        if (!TryGetEquipmentSlotObject(state, jsonKey, out var slotObj) || slotObj == null) return false;
        stain1 = ReadByteField(slotObj, "Stain");
        stain2 = ReadByteField(slotObj, "Stain2");
        return true;
    }

    /// <summary>7.0 脸部配饰（眼镜 BonusItem）：0 = 摘下眼镜。</summary>
    public bool TrySetGlasses(ushort glassesId, int objectIndex = 0)
    {
        if (!IsAvailable) return false;
        try
        {
            var ec = _setBonusItem.Invoke(objectIndex, ApiBonusSlot.Glasses, glassesId, LockKey, ApplyFlag.Once);
            if (ec != GlamourerApiEc.Success)
            {
                _log.Warning($"[Mixwell] Glamourer SetBonusItem(Glasses={glassesId}) 返回 {ec} (objectIndex={objectIndex})");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] Glamourer SetBonusItem 异常：{ex.Message}");
            ProbeAvailability();
            return false;
        }
    }

    public bool TryGetGlasses(out ushort glassesId, int objectIndex = 0)
    {
        glassesId = 0;
        if (!TryReadCurrentState(objectIndex, out var state) || state == null) return false;
        var bonus = FindProp(state, "Bonus")?.Value as JObject;
        var glasses = bonus != null ? FindProp(bonus, "Glasses")?.Value as JObject : null;
        if (glasses == null) return false;
        var prop = FindProp(glasses, "BonusId");
        if (prop == null || !TryGetTokenUInt(prop.Value, out var v)) return false;
        glassesId = (ushort)Math.Min(ushort.MaxValue, v);
        return true;
    }

    /// <summary>发色 / 挑染快捷切换：只改当前 Customize 里 HairColor.Value、Highlights.Value、HighlightsColor.Value 后 ApplyCustomizeJson。</summary>
    public bool TrySetHairColors(byte? hairColor, bool? highlightsEnabled, byte? highlightsColor, int objectIndex = 0)
    {
        if (hairColor == null && highlightsEnabled == null && highlightsColor == null) return false;
        if (!IsAvailable) return false;
        try
        {
            var (ec, state) = _getState.Invoke(objectIndex, LockKey);
            if (ec != GlamourerApiEc.Success || state == null)
            {
                _log.Warning($"[Mixwell] Glamourer 读取状态失败，无法修改发色：{ec}");
                return false;
            }
            var customize = FindProp(state, "Customize")?.Value as JObject;
            if (customize == null)
            {
                LogHairStructureOnce("Customize 缺失", state);
                return false;
            }
            var err1 = string.Empty; var err2 = string.Empty; var err3 = string.Empty;
            var ok1 = TrySetCustomizeByte(customize, "HairColor", hairColor, out err1);
            var ok2 = TrySetCustomizeByte(customize, "Highlights", highlightsEnabled.HasValue ? (byte)(highlightsEnabled.Value ? 128 : 0) : null, out err2);
            var ok3 = TrySetCustomizeByte(customize, "HighlightsColor", highlightsColor, out err3);
            if (!ok1 || !ok2 || !ok3)
            {
                LogHairStructureOnce("发色字段缺失", state);
                _log.Warning($"[Mixwell] 修改发色字段失败：{err1}{err2}{err3}");
                return false;
            }
            var applyEc = _applyState.Invoke(state, objectIndex, LockKey, ApplyFlag.Customization);
            if (applyEc != GlamourerApiEc.Success)
            {
                _log.Warning($"[Mixwell] Glamourer 应用发色返回 {applyEc}");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] Glamourer 设置发色异常：{ex.Message}");
            ProbeAvailability();
            return false;
        }
    }

    private static bool TrySetCustomizeByte(JObject customize, string key, byte? newValue, out string error)
    {
        error = string.Empty;
        if (newValue == null) return true;
        var entry = FindProp(customize, key)?.Value as JObject;
        if (entry == null)
        {
            error = $"缺少 Customize.{key}; ";
            return false;
        }
        if (FindProp(entry, "Value") == null)
            entry["Value"] = new JValue(newValue.Value);
        else
            FindProp(entry, "Value")!.Value = new JValue(newValue.Value);
        if (FindProp(entry, "Apply") != null)
            FindProp(entry, "Apply")!.Value = new JValue(true);
        else
            entry["Apply"] = new JValue(true);
        return true;
    }

    public bool TryGetHairColors(out byte hairColor, out bool highlightsEnabled, out byte highlightsColor, int objectIndex = 0)
    {
        hairColor = 0; highlightsEnabled = false; highlightsColor = 0;
        if (!TryReadCurrentState(objectIndex, out var state) || state == null) return false;
        var customize = FindProp(state, "Customize")?.Value as JObject;
        if (customize == null) return false;
        var hc = FindProp(customize, "HairColor")?.Value as JObject;
        var hl = FindProp(customize, "Highlights")?.Value as JObject;
        var hlc = FindProp(customize, "HighlightsColor")?.Value as JObject;
        if (hc == null || hl == null || hlc == null) return false;
        hairColor = ReadByteField(hc, "Value");
        highlightsEnabled = (ReadByteField(hl, "Value") & 0x80) != 0;
        highlightsColor = ReadByteField(hlc, "Value");
        return true;
    }

    /// <summary>本机 Glamourer 设计列表（GetDesignList）。</summary>
    public IReadOnlyList<(Guid Id, string Name)> GetGlamourerDesigns()
    {
        var result = new List<(Guid Id, string Name)>();
        if (!IsAvailable) return result;
        try
        {
            var dict = _getDesignList.Invoke();
            if (dict == null) return result;
            foreach (var kv in dict)
                result.Add((kv.Key, kv.Value ?? string.Empty));
            result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 获取 Glamourer 设计列表失败：{ex.Message}");
            ProbeAvailability();
        }
        return result;
    }

    public bool ApplyGlamourerDesignCustomize(Guid designId, bool includeHair, int objectIndex = 0)
    {
        if (designId == Guid.Empty) return false;
        try
        {
            if (includeHair && _applyDesign.Invoke(designId, objectIndex, LockKey, ApplyFlag.Customization) == GlamourerApiEc.Success)
                return true;
        }
        catch (Exception ex) { _log.Debug($"[Mixwell] ApplyDesign IPC 失败，回退 Customize：{ex.Message}"); }
        var state = GetGlamourerDesignJObject(designId);
        var customize = FindProp(state, "Customize")?.Value as JObject;
        return customize != null && ApplyCustomizeJson(customize.ToString(Newtonsoft.Json.Formatting.None), includeHair, objectIndex);
    }

    private JObject? GetGlamourerDesignJObject(Guid designId)
    {
        try { return _getDesignJObject.Invoke(designId); }
        catch { return TryDecodeStateBase64(GetGlamourerDesignBase64(designId), out var state) ? state : null; }
    }

    /// <summary>读取 Glamourer 设计的 Base64 编码 JSON（GetDesignBase64）。</summary>
    public string? GetGlamourerDesignBase64(Guid designId)
    {
        if (designId == Guid.Empty) return null;
        if (!IsAvailable) return null;
        try
        {
            var b64 = _getDesignBase64.Invoke(designId);
            if (string.IsNullOrWhiteSpace(b64))
            {
                _log.Warning($"[Mixwell] Glamourer 设计 {designId} 返回空 Base64。");
                return null;
            }
            return b64;
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 读取 Glamourer 设计 {designId} 失败：{ex.Message}");
            ProbeAvailability();
            return null;
        }
    }

    public GlamourerDesignInspectResult? InspectGlamourerDesign(Guid designId, string displayName)
    {
        var encoded = GetGlamourerDesignBase64(designId);
        var state = GetGlamourerDesignJObject(designId);
        if (state == null && !TryDecodeStateBase64(encoded, out state)) return null;
        bool isDesign = IsGlamourerDesignJson(state);
        var customize = FindProp(state, "Customize")?.Value as JObject;
        var core = new HashSet<string>(new[] { "Race", "Clan", "Gender", "Face", "SkinColor", "EyeColor", "Height", "BustSize", "LipColor", "FacePaint", "TailShape", "EarLength", "HairStyle", "HairColor", "Highlights", "HighlightsColor" }, StringComparer.OrdinalIgnoreCase);
        var hasCustomize = customize != null && customize.Properties().Any(p => core.Contains(p.Name) && (p.Value is not JObject o || ShouldApplyDesignField(o, isDesign)));
        string? customizeJson = hasCustomize ? customize!.ToString(Newtonsoft.Json.Formatting.None) : null;
        TryExtractDesignRequirements(encoded, out _, out _, out var raceCode);
        raceCode = RaceCatalog.NormalizeRaceCode(raceCode);
        var raceName = RaceCatalog.TryGetRaceName(raceCode, out var rn) ? rn : string.Empty;
        var mods = new List<CharacterCardModState>();
        var modsToken = FindProp(state, "Mods")?.Value;
        if (modsToken is JArray arr)
        {
            foreach (var item in arr.OfType<JObject>())
            {
                var dir = (string?)FindProp(item, "Directory")?.Value ?? (string?)FindProp(item, "ModDir")?.Value ?? (string?)FindProp(item, "Name")?.Value ?? string.Empty;
                if (string.IsNullOrWhiteSpace(dir)) continue;
                var settings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                if (FindProp(item, "Settings")?.Value is JObject so)
                    foreach (var p in so.Properties()) settings[p.Name] = p.Value is JArray a ? a.Values<string>().Where(x => x != null).ToList()! : new List<string> { p.Value.ToString() };
                mods.Add(new CharacterCardModState { ModDir = dir, DisplayName = (string?)FindProp(item, "Name")?.Value ?? dir, Enabled = (bool?)FindProp(item, "Enabled")?.Value ?? true, Priority = (int?)FindProp(item, "Priority")?.Value ?? 0, Settings = settings });
            }
        }
        return new GlamourerDesignInspectResult(designId, displayName ?? string.Empty, hasCustomize, customizeJson, raceCode, raceName, mods);
    }

    public GlamourerOutfitDesignInspectResult? InspectGlamourerOutfitDesign(Guid designId, string displayName)
    {
        var encoded = GetGlamourerDesignBase64(designId);
        var state = GetGlamourerDesignJObject(designId);
        if (state == null && !TryDecodeStateBase64(encoded, out state)) return null;
        bool isDesign = IsGlamourerDesignJson(state);
        var slots = new (string Key, string Label)[] { ("Head", "头部"), ("Body", "上衣"), ("Hands", "手部"), ("Legs", "腿部"), ("Feet", "脚部"), ("Ears", "耳部"), ("Neck", "颈部"), ("Wrists", "腕部"), ("RFinger", "右指"), ("LFinger", "左指") };
        var equipped = new List<GlamourerOutfitSlotItem>();
        if (FindProp(state, "Equipment")?.Value is JObject equipment)
            foreach (var (key, label) in slots)
            {
                var obj = FindProp(equipment, key)?.Value as JObject;
                if (!ShouldApplyDesignField(obj, isDesign)) continue;
                var token = FindProp(obj, "ItemId")?.Value;
                if (token is JObject nested) token = FindProp(nested, "Value")?.Value;
                ulong id = 0;
                if (token?.Type == JTokenType.Integer) id = token.Value<ulong>(); else ulong.TryParse(token?.ToString(), out id);
                if (id > 0 && id < 4294960000UL && !(id is >= 10032 and <= 10036) && !(id is >= 9292 and <= 9295)) equipped.Add(new GlamourerOutfitSlotItem(key, label, id));
            }
        var mods = new List<CharacterCardModState>();
        if (FindProp(state, "Mods")?.Value is JArray arr)
            foreach (var item in arr.OfType<JObject>())
            {
                var dir = (string?)FindProp(item, "Directory")?.Value ?? (string?)FindProp(item, "ModDir")?.Value ?? (string?)FindProp(item, "Name")?.Value ?? string.Empty;
                if (string.IsNullOrWhiteSpace(dir)) continue;
                var settings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                if (FindProp(item, "Settings")?.Value is JObject so) foreach (var p in so.Properties()) settings[p.Name] = p.Value is JArray a ? a.Values<string>().Where(x => x != null).ToList()! : new List<string> { p.Value.ToString() };
                mods.Add(new CharacterCardModState { ModDir = dir, DisplayName = (string?)FindProp(item, "Name")?.Value ?? dir, Enabled = (bool?)FindProp(item, "Enabled")?.Value ?? true, Priority = (int?)FindProp(item, "Priority")?.Value ?? 0, Settings = settings });
            }
        return new GlamourerOutfitDesignInspectResult(designId, displayName ?? string.Empty, equipped.Count > 0, equipped, mods, encoded);
    }

    public bool ApplyGlamourerDesignEquipment(Guid designId, string? fallbackStateBase64, bool includeWeapon = false, int objectIndex = 0)
    {
        if (!string.IsNullOrWhiteSpace(fallbackStateBase64) && ApplyPlayerStateBase64Partial(fallbackStateBase64, includeWeapon, objectIndex)) return true;
        try { return _applyDesign.Invoke(designId, objectIndex, LockKey, ApplyFlag.Equipment) == GlamourerApiEc.Success; }
        catch (Exception ex) { _log.Debug($"[Mixwell] ApplyDesign equipment failed: {ex.Message}"); return false; }
    }

    public bool TryExtractDesignRequirements(string? stateBase64, out HashSet<ulong> itemIds, out int hairId, out string raceCode)
    {
        itemIds = new HashSet<ulong>();
        hairId = 0;
        raceCode = string.Empty;
        if (!TryDecodeStateBase64(stateBase64, out var state) || state == null)
            return false;

        bool isDesign = IsGlamourerDesignJson(state);

        if (FindProp(state, "Equipment")?.Value is JObject equip)
        {
            foreach (var prop in equip.Properties())
            {
                if (prop.Value is not JObject slotObj) continue;
                if (!ShouldApplyDesignField(slotObj, isDesign)) continue;
                var idToken = FindProp(slotObj, "ItemId")?.Value;
                if (idToken is JObject nested && FindProp(nested, "Value")?.Value is { } valTok)
                    idToken = valTok;
                if (idToken == null) continue;
                ulong itemId = 0;
                if (idToken.Type == JTokenType.Integer) itemId = idToken.Value<ulong>();
                else ulong.TryParse(idToken.ToString(), out itemId);
                // 跳过空槽（Glamourer Nothing >= 4294960000）与皇帝的新衣 (10032..10036, 9292..9295)
                if (itemId > 0 && itemId < 4294960000UL && !(itemId is >= 10032 and <= 10036) && !(itemId is >= 9292 and <= 9295))
                    itemIds.Add(itemId);
            }
        }

        if (FindProp(state, "Customize")?.Value is JObject customize)
        {
            var hairToken = FindProp(customize, "HairStyle")?.Value;
            bool hairApplies = hairToken is JObject hObj ? ShouldApplyDesignField(hObj, isDesign) : !isDesign;
            if (hairApplies && hairToken is JObject hObjVal && FindProp(hObjVal, "Value")?.Value is { } hVal)
                hairToken = hVal;
            if (hairApplies && hairToken != null)
            {
                if (hairToken.Type == JTokenType.Integer) hairId = hairToken.Value<int>();
                else int.TryParse(hairToken.ToString(), out hairId);
            }
            RaceCatalog.TryGetRaceCodeFromCustomizeJson(customize.ToString(Newtonsoft.Json.Formatting.None), out raceCode);
        }

        return itemIds.Count > 0 || hairId > 0;
    }

    public void Dispose()
    {
        foreach (var sub in _stateSubscriptions) sub.Dispose();
        _stateSubscriptions.Clear();
    }
}
