using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using ModAtlas.Core.Models;

namespace ModAtlas.Services;

/// <summary>
/// 动态读取 Lumina ClassJob 表的 33 个有效职业（22 战斗特职 + 8 生产 + 3 采集），
/// 并把物品的 ClassJobCategory 反查成可用职业 RowId 列表。
/// </summary>
public sealed class JobCatalog
{
    public const string AllRoleGroup = "All";
    public const string UnknownRoleGroup = "Unknown";

    public static readonly IReadOnlyList<string> RoleGroups = new[]
    {
        "Tank", "Healer", "Melee", "Ranged", "Caster", "Crafter", "Gatherer"
    };

    private static readonly (uint RowId, string Group, string Abbreviation, string FallbackName)[] Definitions =
    {
        (19, "Tank", "PLD", "骑士"),
        (20, "Melee", "MNK", "武僧"),
        (21, "Tank", "WAR", "战士"),
        (22, "Melee", "DRG", "龙骑士"),
        (23, "Ranged", "BRD", "吟游诗人"),
        (24, "Healer", "WHM", "白魔法师"),
        (25, "Caster", "BLM", "黑魔法师"),
        (27, "Caster", "SMN", "召唤师"),
        (28, "Healer", "SCH", "学者"),
        (30, "Melee", "NIN", "忍者"),
        (31, "Ranged", "MCH", "机工士"),
        (32, "Tank", "DRK", "暗黑骑士"),
        (33, "Healer", "AST", "占星术士"),
        (34, "Melee", "SAM", "武士"),
        (35, "Caster", "RDM", "赤魔法师"),
        (36, "Caster", "BLU", "青魔法师"),
        (37, "Tank", "GNB", "绝枪战士"),
        (38, "Ranged", "DNC", "舞者"),
        (39, "Melee", "RPR", "钐镰客"),
        (40, "Healer", "SGE", "贤者"),
        (41, "Melee", "VPR", "蝰蛇剑士"),
        (42, "Caster", "PCT", "绘灵法师"),
        (8, "Crafter", "CRP", "刻木匠"),
        (9, "Crafter", "BSM", "锻铁匠"),
        (10, "Crafter", "ARM", "铸甲匠"),
        (11, "Crafter", "GSM", "雕金匠"),
        (12, "Crafter", "LTW", "制革匠"),
        (13, "Crafter", "WVR", "裁衣匠"),
        (14, "Crafter", "ALC", "炼金术士"),
        (15, "Crafter", "CUL", "烹调师"),
        (16, "Gatherer", "MIN", "采矿工"),
        (17, "Gatherer", "BTN", "园艺工"),
        (18, "Gatherer", "FSH", "捕鱼人"),
    };

    private static readonly Dictionary<uint, (string Group, string Abbreviation, string FallbackName)> Meta = BuildMeta();

    private static Dictionary<uint, (string Group, string Abbreviation, string FallbackName)> BuildMeta()
    {
        var map = new Dictionary<uint, (string, string, string)>();
        foreach (var d in Definitions) map[d.RowId] = (d.Group, d.Abbreviation, d.FallbackName);
        return map;
    }

    private static readonly (uint RowId, string Group, string Abbreviation, string FallbackName)[] BaseClassFallbacks =
    {
        (1, "Tank", "GLA", "剑术师"),
        (2, "Melee", "PGL", "格斗家"),
        (3, "Tank", "MRD", "斧术师"),
        (4, "Melee", "LNC", "枪术师"),
        (5, "Ranged", "ARC", "弓箭手"),
        (6, "Healer", "CNJ", "幻术师"),
        (7, "Caster", "THM", "咒术师"),
        (26, "Caster", "ACN", "秘术师"),
        (29, "Melee", "ROG", "双剑师"),
    };

    private readonly Dictionary<uint, string> _names = new();
    private readonly Dictionary<uint, string> _allJobNames = new();
    private readonly Dictionary<uint, string> _abbreviations = new();
    private readonly Dictionary<uint, string> _roleGroups = new();
    private readonly Dictionary<uint, List<uint>> _categoryJobs = new();
    private readonly Dictionary<uint, List<uint>> _itemJobs = new();
    private readonly IPluginLog? _log;

    /// <summary>当前游戏数据中确实读到名称的有效职业数（通常为 33）。</summary>
    public int LoadedSheetJobCount { get; private set; }
    public int ValidJobCount => _names.Count;
    public IReadOnlyList<uint> AllJobIds { get; }

    public JobCatalog(IDataManager dataManager, IPluginLog log)
    {
        _log = log;
        LoadedSheetJobCount = LoadJobNames(dataManager);
        AllJobIds = Definitions.Select(d => d.RowId).OrderBy(id => id).ToList();
        BuildCategoryJobMap(dataManager);
    }

    private int LoadJobNames(IDataManager dataManager)
    {
        // 先放兜底名称，保证 33 个有效职业 + 9 个基础职业在任何情况下都可识别；随后用 Excel 名称覆盖。
        foreach (var d in BaseClassFallbacks)
        {
            _allJobNames[d.RowId] = d.FallbackName;
            _abbreviations[d.RowId] = d.Abbreviation;
            _roleGroups[d.RowId] = d.Group;
        }
        foreach (var d in Definitions)
        {
            _names[d.RowId] = d.FallbackName;
            _allJobNames[d.RowId] = d.FallbackName;
            _abbreviations[d.RowId] = d.Abbreviation;
            _roleGroups[d.RowId] = d.Group;
        }

        try
        {
            var sheet = dataManager.GetExcelSheet<ClassJob>();
            if (sheet == null)
            {
                _log?.Warning("[Mixwell] Lumina ClassJob 表不可用，职业目录使用内置兜底名称。");
                return 0;
            }

            var loaded = 0;
            foreach (var row in sheet)
            {
                var rowId = row.RowId;
                if (rowId == 0) continue;
                var name = row.Name.ToString();
                var abbr = row.Abbreviation.ToString();
                if (string.IsNullOrWhiteSpace(name)) continue;
                var trimmedName = name.Trim();
                _allJobNames[rowId] = trimmedName;
                if (!string.IsNullOrWhiteSpace(abbr)) _abbreviations[rowId] = abbr.Trim().ToUpperInvariant();
                if (!Meta.ContainsKey(rowId)) continue;
                _names[rowId] = trimmedName;
                loaded++;
            }
            _log?.Information($"[Mixwell] Lumina 职业目录已加载 {loaded} / 33 个特职、生产与采集职业。");
            return loaded;
        }
        catch (Exception ex)
        {
            _log?.Warning(ex, "[Mixwell] 读取 ClassJob 表失败，职业目录使用内置兜底。");
            return 0;
        }
    }

    private void BuildCategoryJobMap(IDataManager dataManager)
    {
        try
        {
            var categories = dataManager.GetExcelSheet<ClassJobCategory>();
            if (categories == null) return;
            var jobDefs = AllJobIds.Select(id => (Id: id, Abbr: _abbreviations[id])).ToList();
            foreach (var cat in categories)
            {
                List<uint>? jobs = null;
                foreach (var (id, abbr) in jobDefs)
                {
                    if (!CategorySupports(cat, abbr)) continue;
                    jobs ??= new List<uint>();
                    jobs.Add(id);
                }
                if (jobs is { Count: > 0 }) _categoryJobs[cat.RowId] = jobs;
            }
        }
        catch (Exception ex)
        {
            _log?.Warning(ex, "[Mixwell] 构建 ClassJobCategory 职业映射失败。");
        }
    }

    /// <summary>把单件物品的 ClassJobCategory.RowId 解析成有效职业 RowId；只在首次遇到该物品时计算。</summary>
    public IReadOnlyList<uint> GetJobIdsForItem(ulong itemId)
        => GetJobIdsForItem(itemId, null);

    public IReadOnlyList<uint> GetJobIdsForItem(ulong itemId, uint? classJobCategoryRowId)
    {
        // Lumina Item.RowId 是 uint；Glamourer CustomItemId 超出 uint 范围时没有原版职业数据。
        if (itemId == 0 || itemId > uint.MaxValue) return Array.Empty<uint>();
        var vanillaItemId = (uint)itemId;
        if (_itemJobs.TryGetValue(vanillaItemId, out var cached)) return cached;
        var list = new List<uint>();
        if (classJobCategoryRowId is uint catId && _categoryJobs.TryGetValue(catId, out var jobs))
            list.AddRange(jobs);
        _itemJobs[vanillaItemId] = list;
        return list;
    }

    /// <summary>由物品对应的 ClassJobCategory 行计算并缓存可用职业。</summary>
    public IReadOnlyList<uint> ResolveJobIds(ulong itemId, uint classJobCategoryRowId)
        => GetJobIdsForItem(itemId, classJobCategoryRowId);

    /// <summary>把 VanillaItems 合并解析成去重后的有效职业 RowId 列表（保持 AllJobIds 顺序）。</summary>
    public List<uint> ResolveJobsFromVanillaItems(IEnumerable<VanillaItemRef>? items)
    {
        var found = new HashSet<uint>();
        if (items != null)
        {
            foreach (var item in items)
            {
                if (item == null || item.ItemId == 0 || item.ItemId > uint.MaxValue) continue;
                if (_itemJobs.TryGetValue((uint)item.ItemId, out var cached))
                {
                    foreach (var id in cached) found.Add(id);
                }
            }
        }
        return AllJobIds.Where(found.Contains).ToList();
    }

    public IReadOnlyList<uint> GetJobsInRoleGroup(string? roleGroup)
    {
        if (string.IsNullOrWhiteSpace(roleGroup)) return Array.Empty<uint>();
        if (roleGroup.Equals(AllRoleGroup, StringComparison.OrdinalIgnoreCase)) return AllJobIds;
        return Definitions.Where(d => d.Group.Equals(roleGroup, StringComparison.OrdinalIgnoreCase))
            .Select(d => d.RowId).OrderBy(id => id).ToList();
    }

    public bool IsValidJob(uint jobId) => _names.ContainsKey(jobId);

    public string GetRoleGroup(uint jobId)
        => _roleGroups.TryGetValue(jobId, out var group) ? group : UnknownRoleGroup;

    public string GetJobName(uint jobId)
        => _names.TryGetValue(jobId, out var name) ? name
            : _allJobNames.TryGetValue(jobId, out var anyName) ? anyName
            : string.Empty;

    public string GetAbbreviation(uint jobId)
        => _abbreviations.TryGetValue(jobId, out var abbr) ? abbr : string.Empty;

    public bool TryGetJobName(uint jobId, out string name)
    {
        if (_names.TryGetValue(jobId, out var found) || _allJobNames.TryGetValue(jobId, out found))
        {
            name = found;
            return true;
        }
        name = string.Empty;
        return false;
    }

    public static bool IsValidRoleGroup(string? roleGroup)
    {
        if (string.IsNullOrWhiteSpace(roleGroup)) return false;
        if (roleGroup.Equals(AllRoleGroup, StringComparison.OrdinalIgnoreCase)) return true;
        return RoleGroups.Any(g => g.Equals(roleGroup, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>把大小写不规范的职能组名规范成标准写法；无效返回 null。"All" 也可用于全局回退级。</summary>
    public static string? NormalizeRoleGroup(string? roleGroup)
    {
        if (string.IsNullOrWhiteSpace(roleGroup)) return null;
        var value = roleGroup.Trim();
        if (value.Equals(AllRoleGroup, StringComparison.OrdinalIgnoreCase)) return AllRoleGroup;
        foreach (var g in RoleGroups)
            if (g.Equals(value, StringComparison.OrdinalIgnoreCase)) return g;
        return null;
    }

    /// <summary>检查 ClassJobCategory 行是否包含某职业缩写（固定 33 个有效职业，天然排除基础职业）。</summary>
    public static bool CategorySupports(ClassJobCategory category, string abbreviation)
    {
        return abbreviation.ToUpperInvariant() switch
        {
            "PLD" => category.PLD,
            "MNK" => category.MNK,
            "WAR" => category.WAR,
            "DRG" => category.DRG,
            "BRD" => category.BRD,
            "WHM" => category.WHM,
            "BLM" => category.BLM,
            "SMN" => category.SMN,
            "SCH" => category.SCH,
            "NIN" => category.NIN,
            "MCH" => category.MCH,
            "DRK" => category.DRK,
            "AST" => category.AST,
            "SAM" => category.SAM,
            "RDM" => category.RDM,
            "BLU" => category.BLU,
            "GNB" => category.GNB,
            "DNC" => category.DNC,
            "RPR" => category.RPR,
            "SGE" => category.SGE,
            "VPR" => category.VPR,
            "PCT" => category.PCT,
            "CRP" => category.CRP,
            "BSM" => category.BSM,
            "ARM" => category.ARM,
            "GSM" => category.GSM,
            "LTW" => category.LTW,
            "WVR" => category.WVR,
            "ALC" => category.ALC,
            "CUL" => category.CUL,
            "MIN" => category.MIN,
            "BTN" => category.BTN,
            "FSH" => category.FSH,
            _ => false
        };
    }
}
