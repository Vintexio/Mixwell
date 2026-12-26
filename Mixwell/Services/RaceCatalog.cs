using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;
using Newtonsoft.Json.Linq;

namespace ModAtlas.Services;

/// <summary>
/// 角色种族/性别代码表。FFXIV 的发型模型路径按「种族(含高地/平原分支) + 性别」归为 18 个 cXXXX 码，
/// 与角色 Customize 中的 Race、Clan/Tribe、Gender 一一对应。
/// </summary>
public static class RaceCatalog
{
    /// <summary>未知或暂时读不到角色种族时的显示名。</summary>
    public const string UnknownRaceName = "未知种族";

    private static readonly Regex HairPathRegex = new(
        @"chara/human/c(\d{4})/obj/hair/h(\d{4})(?:/|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // 顺序与游戏 chara/human/cXXXX 发型目录一致：每对为 男/女。
    private static readonly (string Male, string Female, string MaleName, string FemaleName)[] RacePairs =
    {
        ("c0101", "c0201", "人男", "人女"),
        ("c0301", "c0401", "高地男", "高地女"),
        ("c0501", "c0601", "男精", "女精"),
        ("c0701", "c0801", "猫男", "猫娘"),
        ("c0901", "c1001", "鲁加男", "鲁加女"),
        ("c1101", "c1201", "男肥", "女肥"),
        ("c1301", "c1401", "龙男", "龙娘"),
        ("c1501", "c1601", "大猫", "母大猫"),
        ("c1701", "c1801", "兔男", "兔娘"),
    };

    private static readonly Dictionary<string, string> Names = BuildNames();

    private static Dictionary<string, string> BuildNames()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in RacePairs)
        {
            map[pair.Male] = pair.MaleName;
            map[pair.Female] = pair.FemaleName;
        }
        return map;
    }

    /// <summary>全部 18 个种族性别码（c0101 ~ c1801）及其中文简名。</summary>
    public static IReadOnlyDictionary<string, string> AllRaceNames => Names;

    /// <summary>全部种族性别码，按男/女成对顺序。</summary>
    public static IReadOnlyList<string> AllRaceCodes { get; } = BuildCodes();

    private static List<string> BuildCodes()
    {
        var list = new List<string>(18);
        foreach (var pair in RacePairs)
        {
            list.Add(pair.Male);
            list.Add(pair.Female);
        }
        return list;
    }

    /// <summary>规范化种族码，例如 "C0101" / "0101" -> "c0101"。</summary>
    public static string NormalizeRaceCode(string? raceCode)
    {
        var value = (raceCode ?? string.Empty).Trim().ToLowerInvariant();
        if (value.Length == 0) return string.Empty;
        if (value.Length == 4 && value[0] >= '0' && value[0] <= '9') value = "c" + value;
        return value;
    }

    public static bool TryGetRaceName(string? raceCode, out string displayName)
    {
        var code = NormalizeRaceCode(raceCode);
        if (code.Length > 0 && Names.TryGetValue(code, out var name))
        {
            displayName = name;
            return true;
        }
        displayName = string.Empty;
        return false;
    }

    /// <summary>按种族码取中文简名；无法识别时返回「未知种族」。</summary>
    public static string GetRaceDisplayName(string? raceCode)
        => TryGetRaceName(raceCode, out var name) ? name : UnknownRaceName;

    // 兼容更短的调用名。
    public static string GetDisplayName(string? raceCode) => GetRaceDisplayName(raceCode);
    public static string GetChineseName(string? raceCode) => GetRaceDisplayName(raceCode);

    /// <summary>
    /// 由角色 Customize 原始字节计算 cXXXX 码。
    /// Race: 1 人 / 2 精灵 / 3 拉拉 / 4 猫 / 5 鲁加 / 6 龙 / 7 硌狮 / 8 兔；Clan/Tribe: 1 中原人、2 高地人；
    /// Gender: 0 男 / 1 女。
    /// </summary>
    public static string GetRaceCode(byte race, byte clanOrTribe, byte gender)
    {
        int pairIndex;
        switch (race)
        {
            case 1: // Hyur：中原(1) 与 高地(2) 分开发型模型
                pairIndex = clanOrTribe == 2 ? 2 : 1;
                break;
            case 2:
                pairIndex = 3;
                break;
            case 4:
                pairIndex = 4;
                break;
            case 5:
                pairIndex = 5;
                break;
            case 3:
                pairIndex = 6;
                break;
            case 6:
                pairIndex = 7;
                break;
            case 7:
                pairIndex = 8;
                break;
            case 8:
                pairIndex = 9;
                break;
            default:
                return string.Empty;
        }

        int ordinal = (pairIndex - 1) * 2 + (gender == 1 ? 2 : 1);
        return $"c{ordinal:00}01";
    }

    /// <summary>优先从 Glamourer 当前状态（gla 绑定的外观/种族）读取 cXXXX 种族性别码；Glamourer 不可用时再回退 ObjectTable。</summary>
    public static string GetCurrentRaceCode(IAppearanceAdapter? appearance, IObjectTable? objectTable)
    {
        try
        {
            if (appearance != null && appearance.IsAvailable)
            {
                var customizeJson = appearance.CaptureCustomizeJson(0);
                if (TryGetRaceCodeFromCustomizeJson(customizeJson, out var glaCode) && !string.IsNullOrWhiteSpace(glaCode))
                    return glaCode;
            }
        }
        catch
        {
            // Glamourer 读取失败时回退 ObjectTable
        }
        return GetCurrentRaceCode(objectTable);
    }

    /// <summary>从 ObjectTable 的当前玩家 Customize 字节读取 cXXXX 种族性别码；未登录返回空串。</summary>
    public static string GetCurrentRaceCode(IObjectTable? objectTable)
    {
        try
        {
            var local = objectTable?.LocalPlayer;
            if (local == null) return string.Empty;
            var customize = local.Customize;
            // CustomizeIndex: Race=0, Gender=1, Tribe(Clan)=4
            if (customize.Length <= 4) return string.Empty;
            return GetRaceCode(customize[0], customize[4], customize[1]);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string GetCurrentRaceDisplayName(IObjectTable? objectTable)
        => GetRaceDisplayName(GetCurrentRaceCode(objectTable));

    /// <summary>从 Glamourer Customize JSON 读取 Race / Clan / Gender（兼容 {Value:n} 与直接数值），用于无法拿到 ObjectTable 时的兜底。</summary>
    public static bool TryGetRaceCodeFromCustomizeJson(string? customizeJson, out string raceCode)
    {
        raceCode = string.Empty;
        if (string.IsNullOrWhiteSpace(customizeJson)) return false;
        try
        {
            var json = JObject.Parse(customizeJson);
            if (!TryReadInt(json, "Race", out var race)) return false;
            var clan = TryReadInt(json, "Clan", out var c) ? c : TryReadInt(json, "Tribe", out var t) ? t : (byte)1;
            var gender = TryReadInt(json, "Gender", out var g) ? g : TryReadInt(json, "Sex", out var s) ? s : (byte)0;
            raceCode = GetRaceCode(race, clan, gender);
            return raceCode.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadInt(JObject json, string name, out byte value)
    {
        value = 0;
        var prop = FindProperty(json, name);
        if (prop == null) return false;
        var token = prop.Value is JObject obj && FindProperty(obj, "Value") is { } valueProp
            ? valueProp.Value
            : prop.Value;
        if (token.Type == JTokenType.Integer)
        {
            value = unchecked((byte)token.Value<int>());
            return true;
        }
        return byte.TryParse(token.ToString(), out value);
    }

    private static JProperty? FindProperty(JObject obj, string name)
    {
        foreach (var p in obj.Properties())
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return p;
        return null;
    }

    /// <summary>
    /// 从 chara/human/c(\d{4})/obj/hair/h(\d{4}) 提取种族码与发型编号；路径大小写、反斜杠均可。
    /// </summary>
    public static bool TryExtractHairInfo(string? path, out string raceCode, out int hairId)
    {
        raceCode = string.Empty;
        hairId = 0;
        if (string.IsNullOrWhiteSpace(path)) return false;
        var normalized = path.Replace('\\', '/');
        var match = HairPathRegex.Match(normalized);
        if (!match.Success) return false;
        raceCode = "c" + match.Groups[1].Value.ToLowerInvariant();
        return int.TryParse(match.Groups[2].Value, out hairId);
    }

    public static bool TryExtractHairPath(string? path, out string raceCode, out int hairId)
        => TryExtractHairInfo(path, out raceCode, out hairId);

    public static bool TryExtractRaceAndHair(string? path, out string raceCode, out int hairId)
        => TryExtractHairInfo(path, out raceCode, out hairId);

    public static bool TryParseHairPath(string? path, out string raceCode, out int hairId)
        => TryExtractHairInfo(path, out raceCode, out hairId);

    public static (string RaceCode, int HairId)? ExtractHairInfo(string? path)
        => TryExtractHairInfo(path, out var raceCode, out var hairId) ? (raceCode, hairId) : null;

    public static (string RaceCode, int HairId)? ExtractRaceAndHair(string? path)
        => ExtractHairInfo(path);
}
