using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;

namespace ModAtlas.Services;

/// <summary>
/// 基于 Lumina 游戏数据表构建国服中文装备名与部位反查索引。
/// </summary>
public sealed class LuminaCatalogService
{
    private readonly IPluginLog _log;
    private readonly Dictionary<(ushort ModelId, string SlotKey), List<VanillaItemRef>> _equipLookup = new();
    private readonly Dictionary<(ushort ModelId, string SlotKey, ushort VariantId), VanillaItemRef> _equipVariantLookup = new();
    private readonly Dictionary<ushort, List<VanillaItemRef>> _weaponLookup = new();
    private readonly Dictionary<(ushort ModelId, ushort BodyId, ushort VariantId), VanillaItemRef> _weaponVariantLookup = new();
    private readonly Dictionary<(ushort ModelId, ushort BodyId), VanillaItemRef> _weaponBodyLookup = new();
    private bool _initialized;

    /// <summary>由同一份 Lumina 数据构建的职业目录与 ClassJobCategory 反查器。</summary>
    public JobCatalog Jobs { get; }

    /// <summary>染剂目录（7.0 双通道染色用）：Id / 中文名 / 颜色（Lumina 原始 Color 打包值）/ 色系 Shade。</summary>
    public IReadOnlyList<(byte Id, string Name, uint ColorRgba, byte Shade)> Stains { get; private set; } =
        Array.Empty<(byte, string, uint, byte)>();

    /// <summary>7.0 脸部配饰（眼镜）目录：Id / 中文名。</summary>
    public IReadOnlyList<(ushort Id, string Name)> Glasses { get; private set; } =
        Array.Empty<(ushort, string)>();

    public LuminaCatalogService(IDataManager dataManager, IPluginLog log)
    {
        _log = log;
        Jobs = new JobCatalog(dataManager, log);
        BuildLookup(dataManager);
        BuildAppearanceCatalogs(dataManager);
    }

    private void BuildAppearanceCatalogs(IDataManager dataManager)
    {
        try
        {
            var stainSheet = dataManager.GetExcelSheet<Stain>();
            if (stainSheet != null)
            {
                var list = new List<(byte Id, string Name, uint ColorRgba, byte Shade)>();
                foreach (var row in stainSheet)
                {
                    var name = row.Name.ToString();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var id = (byte)row.RowId;
                    if (id == 0) continue;
                    list.Add((id, name, row.Color, (byte)row.Shade));
                }
                list.Sort((a, b) => a.Shade != b.Shade ? a.Shade.CompareTo(b.Shade) : a.Id.CompareTo(b.Id));
                Stains = list;
                _log.Information($"[Mixwell] 染剂目录已缓存：{list.Count} 项。");
            }
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 读取 Lumina Stain 表失败（染剂选择器将为空）：{ex.Message}");
            Stains = Array.Empty<(byte, string, uint, byte)>();
        }

        try
        {
            var glassesSheet = dataManager.GetExcelSheet<Glasses>();
            if (glassesSheet != null)
            {
                var list = new List<(ushort Id, string Name)>();
                foreach (var row in glassesSheet)
                {
                    var name = row.Name.ToString();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var id = (ushort)row.RowId;
                    if (id == 0) continue;
                    list.Add((id, name));
                }
                list.Sort((a, b) => a.Id.CompareTo(b.Id));
                Glasses = list;
                _log.Information($"[Mixwell] 眼镜目录已缓存：{list.Count} 项。");
            }
        }
        catch (Exception ex)
        {
            _log.Warning($"[Mixwell] 读取 Lumina Glasses 表失败（眼镜列表将为空）：{ex.Message}");
            Glasses = Array.Empty<(ushort, string)>();
        }
    }

    private void BuildLookup(IDataManager dataManager)
    {
        try
        {
            var sheet = dataManager.GetExcelSheet<Item>();
            if (sheet == null)
            {
                _log.Warning("[Mixwell] Lumina Item 表不可用，将仅使用路径部位分类。");
                return;
            }

            foreach (var item in sheet)
            {
                var name = item.Name.ToString();
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var slotCat = (byte)item.EquipSlotCategory.RowId;
                if (slotCat == 0)
                    continue;

                var modelId = (ushort)(item.ModelMain & 0xFFFF);
                if (modelId == 0)
                    continue;

                var (slotKey, slotName) = MapEquipSlot(slotCat);
                if (string.IsNullOrEmpty(slotKey))
                    continue;

                var itemRef = new VanillaItemRef
                {
                    ItemId = item.RowId,
                    Name = name,
                    SlotName = slotName,
                    EquipSlotCategory = slotCat,
                    ModelId = modelId
                };

                // 物品的 ClassJobCategory 决定它可被哪些特职装备；随倒排索引一起缓存，扫描/缓存回填时零额外查表。
                Jobs.GetJobIdsForItem(itemRef.ItemId, item.ClassJobCategory.RowId);

                if (slotKey == "wep")
                {
                    // 武器 ModelMain：低 16 位 modelId，次 16 位 bodyId，再 16 位 variantId。
                    var bodyId = (ushort)((item.ModelMain >> 16) & 0xFFFF);
                    var variantId = (ushort)((item.ModelMain >> 32) & 0xFFFF);
                    itemRef.VariantId = variantId;

                    if (!_weaponLookup.TryGetValue(modelId, out var list))
                    {
                        list = new List<VanillaItemRef>();
                        _weaponLookup[modelId] = list;
                    }
                    list.Add(itemRef);
                    _weaponVariantLookup.TryAdd((modelId, bodyId, variantId), itemRef);
                    _weaponBodyLookup.TryAdd((modelId, bodyId), itemRef);
                }
                else
                {
                    // 装备/饰品 ModelMain：低 16 位 modelId，高 16 位 variantId。
                    var variantId = (ushort)((item.ModelMain >> 16) & 0xFFFF);
                    itemRef.VariantId = variantId;

                    var key = (modelId, slotKey);
                    if (!_equipLookup.TryGetValue(key, out var list))
                    {
                        list = new List<VanillaItemRef>();
                        _equipLookup[key] = list;
                    }
                    list.Add(itemRef);
                    _equipVariantLookup.TryAdd((modelId, slotKey, variantId), itemRef);
                }
            }

            _initialized = true;
            _log.Information($"[Mixwell] Lumina 装备索引构建完成：装备键 {_equipLookup.Count}（变体 {_equipVariantLookup.Count}），武器键 {_weaponLookup.Count}（变体 {_weaponVariantLookup.Count} / Body {_weaponBodyLookup.Count}）。");
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[Mixwell] 构建 Lumina 装备索引失败。");
        }
    }

    public VanillaItemRef? FindEquipment(ushort modelId, string slotSuffix, IReadOnlyCollection<ushort>? preferredVariants = null, string? nameHint = null)
    {
        if (!_initialized || modelId == 0) return null;

        var normalizedSuffix = slotSuffix.ToLowerInvariant();
        if (normalizedSuffix == "ril") normalizedSuffix = "rir";

        // 1. 路径中真实出现的材质变体：优先从命中的变体中选（若传入 Mod 名称提示如“红莲节”，优先命中名称吻合的变体）。
        if (preferredVariants is { Count: > 0 })
        {
            var matched = new List<VanillaItemRef>();
            foreach (var variantId in preferredVariants.OrderBy(v => v))
            {
                if (_equipVariantLookup.TryGetValue((modelId, normalizedSuffix, variantId), out var variantItem))
                    matched.Add(variantItem);
            }
            if (matched.Count > 0)
                return PickBestByNameHint(matched, nameHint) ?? matched[0];
        }

        // 2. 原版模型同部位兜底（若 Mod 仅改模型未细分变体，同样按 Mod 名称提示优先匹配，如“红莲节”优先选 485-5）。
        if (_equipLookup.TryGetValue((modelId, normalizedSuffix), out var list) && list.Count > 0)
            return PickBestByNameHint(list, nameHint) ?? list[0];

        // 3. Lumina Item 表中没有的 NPC/自定义模型：构造 Glamourer 64 位 CustomItemId。
        byte fullEquipType = normalizedSuffix switch
        {
            "met" => 1,
            "top" => 2,
            "glv" => 3,
            "dwn" => 4,
            "sho" => 5,
            "ear" => 6,
            "nek" => 7,
            "wrs" => 8,
            "rir" or "ril" => 9,
            _ => 0
        };
        byte equipSlotCat = normalizedSuffix switch
        {
            "met" => 3,
            "top" => 4,
            "glv" => 5,
            "dwn" => 7,
            "sho" => 8,
            "ear" => 9,
            "nek" => 10,
            "wrs" => 11,
            "rir" or "ril" => 12,
            _ => 0
        };
        var slotDisplayName = normalizedSuffix switch
        {
            "met" => "头部",
            "top" => "上衣",
            "glv" => "手部",
            "dwn" => "下装",
            "sho" => "脚部",
            "ear" => "耳饰",
            "nek" => "项链",
            "wrs" => "手镯",
            "rir" => "戒指",
            _ => "装备"
        };
        ushort chosenVariant = (preferredVariants != null && preferredVariants.Count > 0)
            ? preferredVariants.Min()
            : (ushort)1;
        byte vByte = (byte)Math.Clamp((int)chosenVariant, 1, 255);
        ulong customItemId = (1UL << 48)
            | ((ulong)fullEquipType << 40)
            | ((ulong)vByte << 32)
            | (ulong)modelId;

        return new VanillaItemRef
        {
            ItemId = customItemId,
            Name = $"自定义模型 {modelId}-{vByte}",
            SlotName = slotDisplayName,
            EquipSlotCategory = equipSlotCat,
            ModelId = modelId,
            VariantId = vByte
        };
    }

    private static VanillaItemRef? PickBestByNameHint(List<VanillaItemRef> candidates, string? nameHint)
    {
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1 || string.IsNullOrWhiteSpace(nameHint)) return candidates[0];

        VanillaItemRef best = candidates[0];
        int bestScore = ScoreItemByNameHint(best.Name, nameHint);
        for (int i = 1; i < candidates.Count; i++)
        {
            int score = ScoreItemByNameHint(candidates[i].Name, nameHint);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidates[i];
            }
        }
        return best;
    }

    private static int ScoreItemByNameHint(string? itemName, string nameHint)
    {
        if (string.IsNullOrWhiteSpace(itemName) || string.IsNullOrWhiteSpace(nameHint)) return 0;
        if (nameHint.Contains(itemName, StringComparison.OrdinalIgnoreCase)) return itemName.Length * 10;

        for (int len = Math.Min(4, itemName.Length); len >= 2; len--)
        {
            for (int start = 0; start <= itemName.Length - len; start++)
            {
                var seg = itemName.Substring(start, len);
                if (nameHint.Contains(seg, StringComparison.OrdinalIgnoreCase))
                    return len * 10 + (start == 0 ? 5 : 0);
            }
        }
        return 0;
    }

    public VanillaItemRef? FindWeapon(ushort modelId, IReadOnlyCollection<(ushort BodyId, ushort VariantId)>? preferredVariants = null)
    {
        if (!_initialized || modelId == 0) return null;

        if (preferredVariants is { Count: > 0 })
        {
            // 1. 精确匹配 (modelId, bodyId, variantId)。
            foreach (var (bodyId, variantId) in preferredVariants.OrderBy(v => v.BodyId).ThenBy(v => v.VariantId))
            {
                if (_weaponVariantLookup.TryGetValue((modelId, bodyId, variantId), out var variantItem))
                    return variantItem;
            }

            // 2. 同模型同 Body 兜底。
            foreach (var bodyId in preferredVariants.Select(v => v.BodyId).Distinct().OrderBy(v => v))
            {
                if (_weaponBodyLookup.TryGetValue((modelId, bodyId), out var bodyItem))
                    return bodyItem;
            }
        }

        // 3. 同模型兜底。
        return _weaponLookup.TryGetValue(modelId, out var list) && list.Count > 0 ? list[0] : null;
    }

    private static (string Key, string Display) MapEquipSlot(byte slotCat) => slotCat switch
    {
        1 or 2 or 13 or 14 => ("wep", "武器"),
        3 => ("met", "头部"),
        4 => ("top", "上衣"),
        5 => ("glv", "手部"),
        7 => ("dwn", "下装"),
        8 => ("sho", "脚部"),
        9 => ("ear", "耳饰"),
        10 => ("nek", "项链"),
        11 => ("wrs", "手镯"),
        12 => ("rir", "戒指"),
        _ => (string.Empty, string.Empty)
    };
}

/// <summary>
/// 默认分类器 1：基于 Penumbra 替换路径与 Lumina 中文表自动分类。
/// </summary>
public sealed class LuminaPathClassifier : IModClassifier
{
    public string Name => "LuminaPathClassifier";

    private static readonly Regex EquipRegex = new(@"chara/equipment/e(\d{4})/.*?_(met|top|glv|dwn|sho)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AccRegex = new(@"chara/accessory/a(\d{4})/.*?_(ear|nek|wrs|rir|ril)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WeaponRegex = new(@"chara/weapon/w(\d{4})/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FaceRegex = new(@"chara/human/c\d{4}/obj/face/f(\d{4})/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EquipAnyRegex = new(@"chara/(?:equipment/e|accessory/a)(\d{4})/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WeaponBodyRegex = new(@"/body/b(\d{4})/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MaterialVariantRegex = new(@"/material/v(\d{4})/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TextureVariantRegex = new(@"/texture/v(\d{2})_", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly LuminaCatalogService _catalog;

    public LuminaCatalogService Catalog => _catalog;

    public LuminaPathClassifier(LuminaCatalogService catalog)
    {
        _catalog = catalog;
    }

    public void Classify(ModEntry entry)
    {
        var categories = new HashSet<string>(entry.Categories, StringComparer.OrdinalIgnoreCase);
        var slots = new HashSet<string>(entry.Slots, StringComparer.OrdinalIgnoreCase);
        entry.VanillaItems ??= new List<VanillaItemRef>();
        entry.WeaponJobIds ??= new List<uint>();
        var seenItems = new HashSet<ulong>();
        foreach (var existing in entry.VanillaItems)
        {
            if (existing != null)
                seenItems.Add(existing.ItemId);
        }

        // 第一遍：只收集路径元数据。装备/饰品按 (modelId, slotSuffix) 归并真实材质变体；
        // 武器按 wXXXX 归并且 model/body/material/texture 路径中的 (bodyId, variantId)。
        var equipVariants = new Dictionary<(ushort ModelId, string SlotSuffix), HashSet<ushort>>();
        var equipOrder = new List<(ushort ModelId, string SlotSuffix)>();
        var equipVariantsWithoutSlot = new Dictionary<ushort, HashSet<ushort>>();
        var weaponVariants = new Dictionary<ushort, HashSet<(ushort BodyId, ushort VariantId)>>();
        var weaponBodies = new Dictionary<ushort, HashSet<ushort>>();
        var weaponOrder = new List<ushort>();
        var seenWeaponModels = new HashSet<ushort>();
        var equipSlotsFound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool canAutoCapture = false;

        foreach (var rawPath in entry.ReplacedGamePaths)
        {
            var path = rawPath.Replace('\\', '/');

            var eqMatch = EquipRegex.Match(path);
            if (eqMatch.Success)
            {
                var modelId = ushort.Parse(eqMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                var suffix = eqMatch.Groups[2].Value.ToLowerInvariant();
                var slotLabel = SuffixToChinese(suffix);
                categories.Add("服装");
                categories.Add(slotLabel);
                slots.Add(slotLabel);
                equipSlotsFound.Add(suffix);
                canAutoCapture = true;

                AddEquipPathVariants(equipVariants, equipOrder, modelId, suffix, path);
                continue;
            }

            var accMatch = AccRegex.Match(path);
            if (accMatch.Success)
            {
                var modelId = ushort.Parse(accMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                var suffix = accMatch.Groups[2].Value.ToLowerInvariant();
                if (suffix == "ril") suffix = "rir";
                var slotLabel = SuffixToChinese(suffix);
                categories.Add("饰品");
                categories.Add(slotLabel);
                slots.Add(slotLabel);
                canAutoCapture = true;

                AddEquipPathVariants(equipVariants, equipOrder, modelId, suffix, path);
                continue;
            }

            // 兼容不带部位后缀的材质/贴图路径：仅当该 modelId 在当前 Mod 中只对应一个部位键时才并入变体集合。
            var anyEquipMatch = EquipAnyRegex.Match(path);
            if (anyEquipMatch.Success && TryExtractVariant(path, out var unscopedVariant))
            {
                var modelId = ushort.Parse(anyEquipMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                if (!equipVariantsWithoutSlot.TryGetValue(modelId, out var variants))
                {
                    variants = new HashSet<ushort>();
                    equipVariantsWithoutSlot[modelId] = variants;
                }
                variants.Add(unscopedVariant);
            }

            var wepMatch = WeaponRegex.Match(path);
            if (wepMatch.Success)
            {
                var modelId = ushort.Parse(wepMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                categories.Add("武器");
                slots.Add("武器");
                canAutoCapture = true;

                if (seenWeaponModels.Add(modelId))
                    weaponOrder.Add(modelId);

                var bodyMatch = WeaponBodyRegex.Match(path);
                if (bodyMatch.Success)
                {
                    var bodyId = ushort.Parse(bodyMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                    if (!weaponBodies.TryGetValue(modelId, out var bodies))
                    {
                        bodies = new HashSet<ushort>();
                        weaponBodies[modelId] = bodies;
                    }
                    bodies.Add(bodyId);

                    if (TryExtractVariant(path, out var variantId))
                    {
                        if (!weaponVariants.TryGetValue(modelId, out var variants))
                        {
                            variants = new HashSet<(ushort BodyId, ushort VariantId)>();
                            weaponVariants[modelId] = variants;
                        }
                        variants.Add((bodyId, variantId));
                    }
                }
                continue;
            }

            if (RaceCatalog.TryExtractHairInfo(path, out var raceCode, out var raceHairId))
            {
                entry.HairIds ??= new List<int>();
                if (!entry.HairIds.Contains(raceHairId))
                    entry.HairIds.Add(raceHairId);
                entry.HairIdsByRace ??= new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
                if (!entry.HairIdsByRace.TryGetValue(raceCode, out var raceHairIds))
                {
                    raceHairIds = new List<int>();
                    entry.HairIdsByRace[raceCode] = raceHairIds;
                }
                if (!raceHairIds.Contains(raceHairId))
                    raceHairIds.Add(raceHairId);
                categories.Add("发型");
                slots.Add($"发型 #{raceHairId}");
                canAutoCapture = true;
                continue;
            }

            if (FaceRegex.IsMatch(path) || path.Contains("/decal_face/", StringComparison.OrdinalIgnoreCase))
            {
                categories.Add("捏脸/妆容");
                slots.Add("面妆/捏脸");
                continue;
            }

            if (path.StartsWith("vfx/", StringComparison.OrdinalIgnoreCase) || path.Contains("/vfx/", StringComparison.OrdinalIgnoreCase))
            {
                categories.Add("特效");
                slots.Add("VFX 特效");
                continue;
            }

            if (path.Contains("/animation/", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".pap", StringComparison.OrdinalIgnoreCase))
            {
                categories.Add("动作");
                slots.Add("动作/姿势");
                continue;
            }

            if (path.StartsWith("ui/", StringComparison.OrdinalIgnoreCase))
            {
                categories.Add("UI");
                slots.Add("界面");
                continue;
            }

            if (path.StartsWith("sound/", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".scd", StringComparison.OrdinalIgnoreCase))
            {
                categories.Add("音效");
                slots.Add("音效/音乐");
                continue;
            }

            if (path.Contains("/body/b", StringComparison.OrdinalIgnoreCase))
            {
                categories.Add("体型/皮肤");
                slots.Add("身体材质");
            }
        }

        // 第二遍：用完整变体集合统一反查原版物品；与重分类前已有项按 ItemId 去重。
        var equipKeyCountByModel = new Dictionary<ushort, int>();
        foreach (var (modelId, _) in equipOrder)
        {
            equipKeyCountByModel.TryGetValue(modelId, out var count);
            equipKeyCountByModel[modelId] = count + 1;
        }

        foreach (var (modelId, suffix) in equipOrder)
        {
            var variants = equipVariants[(modelId, suffix)];
            if (equipVariantsWithoutSlot.TryGetValue(modelId, out var unscoped)
                && equipKeyCountByModel.TryGetValue(modelId, out var keyCount)
                && keyCount == 1)
            {
                variants.UnionWith(unscoped);
            }

            string nameHint = $"{entry.DisplayName} {entry.DirectoryName}";
            var item = _catalog.FindEquipment(modelId, suffix, variants, nameHint);
            if (item != null && seenItems.Add(item.ItemId))
                entry.VanillaItems.Add(item);
        }

        foreach (var modelId in weaponOrder)
        {
            var preferred = new List<(ushort BodyId, ushort VariantId)>();
            var bodiesWithVariants = new HashSet<ushort>();
            if (weaponVariants.TryGetValue(modelId, out var variants))
            {
                foreach (var pair in variants)
                {
                    preferred.Add(pair);
                    bodiesWithVariants.Add(pair.BodyId);
                }
            }
            if (weaponBodies.TryGetValue(modelId, out var bodies))
            {
                // 只有 body、没有版本路径的武器保留 (bodyId, 0) 供同 Body 兜底，不与真实变体号混淆。
                foreach (var bodyId in bodies)
                {
                    if (!bodiesWithVariants.Contains(bodyId))
                        preferred.Add((bodyId, 0));
                }
            }

            var item = _catalog.FindWeapon(modelId, preferred);
            if (item != null && seenItems.Add(item.ItemId))
            {
                entry.VanillaItems.Add(item);
                foreach (var jobId in _catalog.Jobs.GetJobIdsForItem(item.ItemId))
                {
                    if (!entry.WeaponJobIds.Contains(jobId))
                        entry.WeaponJobIds.Add(jobId);
                }
            }
        }

        if (equipSlotsFound.Count >= 2)
            categories.Add("套装");

        if (categories.Count == 0)
            categories.Add("其他");

        entry.Categories = new List<string>(categories);
        entry.Slots = new List<string>(slots);
        entry.SupportsAutoCapture = canAutoCapture;
    }

    private static void AddEquipPathVariants(
        Dictionary<(ushort ModelId, string SlotSuffix), HashSet<ushort>> equipVariants,
        List<(ushort ModelId, string SlotSuffix)> equipOrder,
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

        var materialMatch = MaterialVariantRegex.Match(path);
        if (materialMatch.Success && TryParseVariant(materialMatch.Groups[1].Value, out var materialVariant))
            variants.Add(materialVariant);
        var textureMatch = TextureVariantRegex.Match(path);
        if (textureMatch.Success && TryParseVariant(textureMatch.Groups[1].Value, out var textureVariant))
            variants.Add(textureVariant);
    }

    private static bool TryExtractVariant(string path, out ushort variant)
    {
        var materialMatch = MaterialVariantRegex.Match(path);
        if (materialMatch.Success && TryParseVariant(materialMatch.Groups[1].Value, out variant))
            return true;
        var textureMatch = TextureVariantRegex.Match(path);
        if (textureMatch.Success && TryParseVariant(textureMatch.Groups[1].Value, out variant))
            return true;
        variant = 0;
        return false;
    }

    private static bool TryParseVariant(string value, out ushort variant)
        => ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out variant);

    private static string SuffixToChinese(string suffix) => suffix switch
    {
        "met" => "头部",
        "top" => "上衣",
        "glv" => "手部",
        "dwn" => "下装",
        "sho" => "脚部",
        "ear" => "耳饰",
        "nek" => "项链",
        "wrs" => "手镯",
        "rir" => "戒指",
        _ => "装备"
    };
}

/// <summary>
/// 默认分类器 2：基于用户自定义关键词规则自动追加标签。
/// </summary>
public sealed class KeywordRuleClassifier : IModClassifier
{
    public string Name => "KeywordRuleClassifier";
    private readonly Configuration _config;

    public KeywordRuleClassifier(Configuration config)
    {
        _config = config;
    }

    public void Classify(ModEntry entry)
    {
        if (_config.KeywordTagRules.Count == 0) return;

        var haystack = $"{entry.DisplayName} {entry.DirectoryName} {entry.Author} {entry.Description}";
        foreach (var (keyword, tag) in _config.KeywordTagRules)
        {
            if (string.IsNullOrWhiteSpace(keyword) || string.IsNullOrWhiteSpace(tag))
                continue;

            if (haystack.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                if (!_config.CustomTags.TryGetValue(entry.DirectoryName, out var list))
                {
                    list = new List<string>();
                    _config.CustomTags[entry.DirectoryName] = list;
                }
                if (!list.Contains(tag, StringComparer.OrdinalIgnoreCase))
                    list.Add(tag);
            }
        }
    }
}
