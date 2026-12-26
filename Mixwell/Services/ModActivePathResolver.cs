using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ModAtlas.Core.Models;
using Newtonsoft.Json.Linq;

namespace ModAtlas.Services;

/// <summary>
/// 只读解析 Penumbra Mod（v4 meta.json 或 v3 default_mod.json + group_*.json）当前生效子选项对应的真实文件路径、
/// 精确材质变体（vXXXX）以及各部位支持的种族模型（cXXXX）。
/// 绝不修改用户 Mod 根目录下的任何文件。
/// </summary>
public static class ModActivePathResolver
{
    private static readonly Regex EquipPathRegex = new(@"chara/equipment/e(\d{4})/.*?_(met|top|glv|dwn|sho)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AccPathRegex = new(@"chara/accessory/a(\d{4})/.*?_(ear|nek|wrs|rir|ril)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WeaponPathRegex = new(@"chara/weapon/w(\d{4})/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WeaponBodyRegex = new(@"/body/b(\d{4})/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MaterialVariantRegex = new(@"/material/v(\d{4})/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TextureVariantRegex = new(@"/texture/v(\d{2})_", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ModelRaceRegex = new(@"/model/c(\d{4})[ea]\d{4}_(met|top|glv|dwn|sho|ear|nek|wrs|rir|ril)\.mdl", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> OffOptionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "不启用", "关闭", "无", "不穿", "隐藏", "None", "Off", "Disabled", "Disable", "Nothing", "Empty", "-"
    };

    public sealed class ResolvedModApplyPlan
    {
        public Dictionary<string, List<string>> EffectiveSettings { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<VanillaItemRef> ActiveVanillaItems { get; } = new();
        public List<string> RaceSkippedSlots { get; } = new();
        public bool HasParsedActivePaths { get; set; }
    }

    /// <summary>
    /// 基于 Mod 磁盘元数据与当前 Penumbra 子选项，生成本次试穿的生效选项、精确变体底装列表及种族冲突跳过清单。
    /// </summary>
    public static ResolvedModApplyPlan Resolve(
        ModEntry mod,
        LuminaCatalogService? catalog,
        Dictionary<string, List<string>>? liveSettings,
        string? currentRaceCode)
    {
        var plan = new ResolvedModApplyPlan();
        if (liveSettings != null)
        {
            foreach (var (k, v) in liveSettings)
                plan.EffectiveSettings[k] = v != null ? new List<string>(v) : new List<string>();
        }

        if (mod == null || string.IsNullOrWhiteSpace(mod.FullPath) || !Directory.Exists(mod.FullPath))
            return plan;

        var activePaths = new List<string>();
        var activeFileTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var eqdpRacesForHead = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var metaPath = Path.Combine(mod.FullPath, "meta.json");
            if (File.Exists(metaPath))
            {
                var root = JObject.Parse(File.ReadAllText(metaPath));
                int fileVersion = root["FileVersion"]?.Value<int>() ?? 3;
                if (fileVersion >= 4 || root["DefaultData"] != null || root["Groups"] != null)
                {
                    ParseV4Meta(root, plan.EffectiveSettings, activePaths, activeFileTargets, eqdpRacesForHead);
                    plan.HasParsedActivePaths = activePaths.Count > 0;
                }
                else
                {
                    ParseV3Files(mod.FullPath, plan.EffectiveSettings, activePaths, activeFileTargets, eqdpRacesForHead);
                    plan.HasParsedActivePaths = activePaths.Count > 0;
                }
            }
        }
        catch
        {
            // 解析失败时安全回退到索引缓存，不阻塞试穿。
            return plan;
        }

        if (!plan.HasParsedActivePaths || catalog == null)
            return plan;

        // 按 (modelId, slotSuffix) 归并生效路径的精确材质变体与模型种族集合
        var equipVariants = new Dictionary<(ushort ModelId, string Suffix), HashSet<ushort>>();
        var equipOrder = new List<(ushort ModelId, string Suffix)>();
        var equipRaces = new Dictionary<(ushort ModelId, string Suffix), HashSet<string>>();
        var weaponVariants = new Dictionary<ushort, HashSet<(ushort BodyId, ushort VariantId)>>();
        var weaponOrder = new List<ushort>();
        var seenWeapons = new HashSet<ushort>();

        var equipVariantDiffuseBytes = new Dictionary<(ushort ModelId, string Suffix, ushort VariantId), long>();
        var fileLenCache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        long ResolveTargetBytes(string gamePath)
        {
            if (!activeFileTargets.TryGetValue(gamePath, out var rel) || string.IsNullOrWhiteSpace(rel)) return 0L;
            if (fileLenCache.TryGetValue(rel, out var cached)) return cached;
            long len = 0L;
            try
            {
                var full = Path.IsPathRooted(rel) ? rel : Path.Combine(mod.FullPath, rel);
                if (File.Exists(full)) len = new FileInfo(full).Length;
            }
            catch { len = 0L; }
            fileLenCache[rel] = len;
            return len;
        }

        void RecordDiffuseSize(ushort mid, string suf, string path)
        {
            if (!path.EndsWith("_d.tex", StringComparison.OrdinalIgnoreCase)) return;
            if (!TryExtractVariant(path, out var vid)) return;
            long sz = ResolveTargetBytes(path);
            if (sz <= 0) return;
            var k = (mid, suf, vid);
            if (!equipVariantDiffuseBytes.TryGetValue(k, out var oldSz) || sz > oldSz)
                equipVariantDiffuseBytes[k] = sz;
        }

        foreach (var raw in activePaths)
        {
            var path = raw.Replace('\\', '/');

            var raceM = ModelRaceRegex.Match(path);
            if (raceM.Success)
            {
                var raceCode = "c" + raceM.Groups[1].Value;
                var suf = raceM.Groups[2].Value.ToLowerInvariant();
                if (suf == "ril") suf = "rir";
                var eqCheck = EquipPathRegex.Match(path);
                var accCheck = eqCheck.Success ? null : AccPathRegex.Match(path);
                if (eqCheck.Success || (accCheck != null && accCheck.Success))
                {
                    var mid = ushort.Parse((eqCheck.Success ? eqCheck : accCheck!).Groups[1].Value, CultureInfo.InvariantCulture);
                    var key = (mid, suf);
                    if (!equipRaces.TryGetValue(key, out var rset))
                    {
                        rset = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        equipRaces[key] = rset;
                    }
                    rset.Add(raceCode);
                }
            }

            var eqM = EquipPathRegex.Match(path);
            if (eqM.Success)
            {
                var mid = ushort.Parse(eqM.Groups[1].Value, CultureInfo.InvariantCulture);
                var suf = eqM.Groups[2].Value.ToLowerInvariant();
                RegisterEquipPath(equipVariants, equipOrder, mid, suf, path);
                RecordDiffuseSize(mid, suf, path);
                continue;
            }

            var accM = AccPathRegex.Match(path);
            if (accM.Success)
            {
                var mid = ushort.Parse(accM.Groups[1].Value, CultureInfo.InvariantCulture);
                var suf = accM.Groups[2].Value.ToLowerInvariant();
                if (suf == "ril") suf = "rir";
                RegisterEquipPath(equipVariants, equipOrder, mid, suf, path);
                RecordDiffuseSize(mid, suf, path);
                continue;
            }

            var wepM = WeaponPathRegex.Match(path);
            if (wepM.Success)
            {
                var mid = ushort.Parse(wepM.Groups[1].Value, CultureInfo.InvariantCulture);
                if (seenWeapons.Add(mid)) weaponOrder.Add(mid);
                var bodyM = WeaponBodyRegex.Match(path);
                if (bodyM.Success && TryExtractVariant(path, out var vid))
                {
                    var bid = ushort.Parse(bodyM.Groups[1].Value, CultureInfo.InvariantCulture);
                    if (!weaponVariants.TryGetValue(mid, out var wset))
                    {
                        wset = new HashSet<(ushort, ushort)>();
                        weaponVariants[mid] = wset;
                    }
                    wset.Add((bid, vid));
                }
            }
        }

        string normRace = string.IsNullOrWhiteSpace(currentRaceCode) ? string.Empty : RaceCatalog.NormalizeRaceCode(currentRaceCode);
        var seenItemIds = new HashSet<ulong>();

        foreach (var (mid, suf) in equipOrder)
        {
            // 检测种族兼容性：若该部位模型明确不兼容当前种族，则跳过该部位不穿戴并记录冲突提醒
            if (!string.IsNullOrEmpty(normRace)
                && equipRaces.TryGetValue((mid, suf), out var races)
                && races.Count > 0
                && !IsSlotCompatibleWithRace(suf, races, eqdpRacesForHead.Contains(normRace), normRace))
            {
                string cn = SuffixToCn(suf);
                if (!plan.RaceSkippedSlots.Contains(cn))
                    plan.RaceSkippedSlots.Add(cn);
                continue;
            }

            string nameHint = $"{mod.DisplayName} {mod.DirectoryName}";
            var variants = equipVariants[(mid, suf)];
            // 若同部位有多个变体，剔除 1~4KB 透明占位贴图变体，优先保留真正携带大体积主漫反射贴图(_d.tex)的变体
            if (variants.Count > 1)
            {
                var perVariantSizes = new Dictionary<ushort, long>();
                foreach (var vid in variants)
                {
                    if (equipVariantDiffuseBytes.TryGetValue((mid, suf, vid), out var sz))
                        perVariantSizes[vid] = sz;
                }
                variants = FilterSignificantDiffuseVariants(variants, perVariantSizes);
            }
            var item = catalog.FindEquipment(mid, suf, variants, nameHint);
            if (item != null && seenItemIds.Add(item.ItemId))
                plan.ActiveVanillaItems.Add(item);
        }

        foreach (var mid in weaponOrder)
        {
            weaponVariants.TryGetValue(mid, out var wv);
            var item = catalog.FindWeapon(mid, wv);
            if (item != null && seenItemIds.Add(item.ItemId))
                plan.ActiveVanillaItems.Add(item);
        }

        return plan;
    }

    /// <summary>
    /// 多变体贴图体积筛选纯逻辑：当最大主漫反射贴图 (_d.tex) >= 16KB 时，
    /// 剔除小于最大值 1/8 的 1~4KB 透明占位变体，仅保留真实高体积变体。
    /// </summary>
    public static HashSet<ushort> FilterSignificantDiffuseVariants(
        IEnumerable<ushort> variants,
        IReadOnlyDictionary<ushort, long> variantDiffuseBytes)
    {
        var set = variants != null ? new HashSet<ushort>(variants) : new HashSet<ushort>();
        if (set.Count <= 1 || variantDiffuseBytes == null || variantDiffuseBytes.Count == 0)
            return set;

        long maxDiff = 0;
        foreach (var vid in set)
        {
            if (variantDiffuseBytes.TryGetValue(vid, out var sz) && sz > maxDiff)
                maxDiff = sz;
        }
        if (maxDiff < 16384)
            return set;

        var realVariants = set
            .Where(vid => variantDiffuseBytes.TryGetValue(vid, out var sz) && sz >= maxDiff / 8)
            .ToHashSet();
        return realVariants.Count > 0 ? realVariants : set;
    }

    private static void ParseV4Meta(
        JObject root,
        Dictionary<string, List<string>> effectiveSettings,
        List<string> activePaths,
        Dictionary<string, string> activeFileTargets,
        HashSet<string> eqdpRacesForHead)
    {
        if (root["DefaultData"] is JObject def)
            CollectOptionFiles(def, activePaths, activeFileTargets, eqdpRacesForHead);

        if (root["Groups"] is not JArray groups)
            return;

        // 统计是否已有任意激活路径
        bool anyGroupSelectedNonEmpty = false;
        var parsedGroups = new List<(string Name, string Type, long DefaultBits, List<(string Name, JObject Obj, int FileCount)> Options)>();

        foreach (var gToken in groups)
        {
            if (gToken is not JObject g) continue;
            var gName = g["Name"]?.Value<string>() ?? string.Empty;
            var gType = g["Type"]?.Value<string>() ?? "Single";
            long defBits = g["DefaultSettings"]?.Value<long>() ?? 0;
            if (string.IsNullOrEmpty(gName)) continue;

            var opts = new List<(string Name, JObject Obj, int FileCount)>();
            if (g["Options"] is JArray optArr)
            {
                foreach (var oToken in optArr)
                {
                    if (oToken is not JObject o) continue;
                    var oName = o["Name"]?.Value<string>() ?? string.Empty;
                    int fCount = CountFilesInOption(o);
                    opts.Add((oName, o, fCount));
                }
            }
            parsedGroups.Add((gName, gType, defBits, opts));
        }

        // 第一轮：按已有 liveSettings 或 DefaultSettings 选中生效选项
        foreach (var (gName, gType, defBits, opts) in parsedGroups)
        {
            if (opts.Count == 0) continue;
            if (string.Equals(gType, "Imc", StringComparison.OrdinalIgnoreCase)) continue;

            if (!effectiveSettings.TryGetValue(gName, out var chosen) || chosen == null || chosen.Count == 0)
            {
                chosen = ResolveDefaultOptionNames(gType, defBits, opts);
                if (chosen.Count > 0)
                    effectiveSettings[gName] = chosen;
            }

            if (chosen != null)
            {
                foreach (var o in opts)
                {
                    if (chosen.Any(c => string.Equals(c, o.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (o.FileCount > 0) anyGroupSelectedNonEmpty = true;
                        CollectOptionFiles(o.Obj, activePaths, activeFileTargets, eqdpRacesForHead);
                    }
                }
            }
        }

        // 如果 DefaultData 为空且所有组当前都选了「不启用/0文件」选项，自动回退启用第一个含文件的默认/有效选项，
        // 解决“原 Mod 没开/子选项全关导致点击试穿完全无反应”的问题。
        if (activePaths.Count == 0 && !anyGroupSelectedNonEmpty)
        {
            foreach (var (gName, gType, defBits, opts) in parsedGroups)
            {
                if (opts.Count == 0 || string.Equals(gType, "Imc", StringComparison.OrdinalIgnoreCase)) continue;
                var fallback = ResolveDefaultOptionNames(gType, defBits, opts)
                    .Where(n => opts.Any(o => string.Equals(o.Name, n, StringComparison.OrdinalIgnoreCase) && o.FileCount > 0))
                    .ToList();
                if (fallback.Count == 0)
                {
                    var firstReal = opts.FirstOrDefault(o => o.FileCount > 0 && !OffOptionNames.Contains(o.Name.Trim()));
                    if (!string.IsNullOrEmpty(firstReal.Name))
                        fallback.Add(firstReal.Name);
                }
                if (fallback.Count > 0)
                {
                    effectiveSettings[gName] = fallback;
                    foreach (var o in opts)
                    {
                        if (fallback.Any(c => string.Equals(c, o.Name, StringComparison.OrdinalIgnoreCase)))
                            CollectOptionFiles(o.Obj, activePaths, activeFileTargets, eqdpRacesForHead);
                    }
                }
            }
        }
    }

    private static void ParseV3Files(
        string modFullPath,
        Dictionary<string, List<string>> effectiveSettings,
        List<string> activePaths,
        Dictionary<string, string> activeFileTargets,
        HashSet<string> eqdpRacesForHead)
    {
        var defPath = Path.Combine(modFullPath, "default_mod.json");
        if (File.Exists(defPath))
        {
            var defObj = JObject.Parse(File.ReadAllText(defPath));
            CollectOptionFiles(defObj, activePaths, activeFileTargets, eqdpRacesForHead);
        }

        foreach (var gf in Directory.GetFiles(modFullPath, "group_*.json"))
        {
            try
            {
                var g = JObject.Parse(File.ReadAllText(gf));
                var gName = g["Name"]?.Value<string>() ?? string.Empty;
                var gType = g["Type"]?.Value<string>() ?? "Single";
                long defBits = g["DefaultSettings"]?.Value<long>() ?? 0;
                if (string.IsNullOrEmpty(gName) || g["Options"] is not JArray optArr) continue;

                var opts = new List<(string Name, JObject Obj, int FileCount)>();
                foreach (var oToken in optArr)
                {
                    if (oToken is not JObject o) continue;
                    var oName = o["Name"]?.Value<string>() ?? string.Empty;
                    opts.Add((oName, o, CountFilesInOption(o)));
                }
                if (opts.Count == 0) continue;

                if (!effectiveSettings.TryGetValue(gName, out var chosen) || chosen == null || chosen.Count == 0)
                {
                    chosen = ResolveDefaultOptionNames(gType, defBits, opts);
                    if (chosen.Count > 0)
                        effectiveSettings[gName] = chosen;
                }
                if (chosen != null)
                {
                    foreach (var o in opts)
                    {
                        if (chosen.Any(c => string.Equals(c, o.Name, StringComparison.OrdinalIgnoreCase)))
                            CollectOptionFiles(o.Obj, activePaths, activeFileTargets, eqdpRacesForHead);
                    }
                }
            }
            catch { }
        }
    }

    private static List<string> ResolveDefaultOptionNames(
        string gType,
        long defBits,
        List<(string Name, JObject Obj, int FileCount)> opts)
    {
        var list = new List<string>();
        if (string.Equals(gType, "Multi", StringComparison.OrdinalIgnoreCase))
        {
            for (int i = 0; i < opts.Count && i < 62; i++)
            {
                if ((defBits & (1L << i)) != 0)
                    list.Add(opts[i].Name);
            }
        }
        else
        {
            int idx = (int)Math.Clamp(defBits, 0, opts.Count - 1);
            list.Add(opts[idx].Name);
        }
        return list;
    }

    private static int CountFilesInOption(JObject opt)
    {
        int count = 0;
        if (opt["Files"] is JObject files) count += files.Count;
        if (opt["FileSwaps"] is JObject swaps) count += swaps.Count;
        return count;
    }

    private static void CollectOptionFiles(JObject opt, List<string> activePaths, Dictionary<string, string> activeFileTargets, HashSet<string> eqdpRacesForHead)
    {
        if (opt["Files"] is JObject files)
        {
            foreach (var prop in files.Properties())
            {
                activePaths.Add(prop.Name);
                var targetRel = prop.Value?.Value<string>();
                if (!string.IsNullOrWhiteSpace(targetRel))
                    activeFileTargets[prop.Name] = targetRel;
            }
        }
        if (opt["FileSwaps"] is JObject swaps)
        {
            foreach (var prop in swaps.Properties())
                activePaths.Add(prop.Name);
        }
        if (opt["Manipulations"] is JArray manips)
        {
            foreach (var m in manips)
            {
                if (m is not JObject mo) continue;
                if (!string.Equals(mo["Type"]?.Value<string>(), "Eqdp", StringComparison.OrdinalIgnoreCase)) continue;
                var manip = mo["Manipulation"] as JObject;
                var slot = manip?["Slot"]?.Value<string>() ?? string.Empty;
                if (!string.Equals(slot, "Head", StringComparison.OrdinalIgnoreCase)) continue;
                var race = manip?["Race"]?.Value<string>() ?? string.Empty;
                var gender = manip?["Gender"]?.Value<string>() ?? string.Empty;
                var code = MapPenumbraRaceGenderToCode(race, gender);
                if (!string.IsNullOrEmpty(code)) eqdpRacesForHead.Add(code);
            }
        }
    }

    private static string MapPenumbraRaceGenderToCode(string race, string gender)
    {
        bool female = gender.Contains("Female", StringComparison.OrdinalIgnoreCase);
        return race.ToLowerInvariant() switch
        {
            "viera" => female ? "c1801" : "c1701",
            "hrothgar" => female ? "c1601" : "c1501",
            "lalafell" => female ? "c1201" : "c1101",
            _ => string.Empty,
        };
    }

    private static void RegisterEquipPath(
        Dictionary<(ushort ModelId, string Suffix), HashSet<ushort>> equipVariants,
        List<(ushort ModelId, string Suffix)> equipOrder,
        ushort modelId,
        string suffix,
        string path)
    {
        var key = (modelId, suffix);
        if (!equipVariants.TryGetValue(key, out var variants))
        {
            variants = new HashSet<ushort>();
            equipVariants[key] = variants;
            equipOrder.Add(key);
        }
        if (TryExtractVariant(path, out var v))
            variants.Add(v);
    }

    private static bool TryExtractVariant(string path, out ushort variantId)
    {
        var m = MaterialVariantRegex.Match(path);
        if (m.Success && ushort.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out variantId) && variantId > 0)
            return true;
        var t = TextureVariantRegex.Match(path);
        if (t.Success && ushort.TryParse(t.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out variantId) && variantId > 0)
            return true;
        variantId = 0;
        return false;
    }

    /// <summary>
    /// 检测某个装备部位的生效模型集合是否兼容当前种族（解决兔女/狮人帽子冲突、拉拉肥/男女体型冲突）。
    /// </summary>
    private static bool IsSlotCompatibleWithRace(string suffix, HashSet<string> modelRaces, bool hasHeadEqdp, string currentRaceCode)
    {
        if (modelRaces.Contains(currentRaceCode))
            return true;

        bool isVieraOrHroth = currentRaceCode is "c1501" or "c1601" or "c1701" or "c1801";
        // 兔女 / 兔男 / 狮女 / 狮男 的头部（帽子）：必须显式包含对应种族模型或 Eqdp 头盔兼容，否则必定不显示/错模。
        if (suffix == "met" && isVieraOrHroth)
            return hasHeadEqdp;

        // 拉拉肥：体型骨骼独立，若 Mod 未包含 c1101/c1201 则不兼容
        if (currentRaceCode is "c1101" or "c1201")
            return modelRaces.Contains("c1101") || modelRaces.Contains("c1201");

        bool isMale = currentRaceCode is "c0101" or "c0301" or "c0501" or "c0701" or "c0901" or "c1301" or "c1501" or "c1701";
        if (isMale)
            return modelRaces.Contains("c0101"); // 中原男通用回退骨架

        // 女性种族（含猫女/龙女/精灵女/鲁加女/兔女/狮女）的非帽子部位可回退到 c0201（中原女通用骨架）
        return modelRaces.Contains("c0201");
    }

    private static string SuffixToCn(string suffix) => suffix switch
    {
        "met" => "头部",
        "top" => "上衣",
        "glv" => "手部",
        "dwn" => "下装",
        "sho" => "脚部",
        "ear" => "耳环",
        "nek" => "项链",
        "wrs" => "腕部",
        "rir" => "戒指",
        _ => suffix,
    };
}
