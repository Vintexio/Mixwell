using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ModAtlas.Services;

/// <summary>
/// 超大库（1800+ Mod / 数百 GB）极速索引服务：
/// 仅读取每个 Mod 文件夹顶层的 JSON（meta.json / default_mod.json / group_*.json），
/// 绝不递归扫描大体积二进制资源，并支持增量磁盘缓存与后台线程更新。
/// </summary>
public sealed class ModIndexService : IDisposable
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp"
    };

    // 旧缓存缺少 HairIds 时，用 Slots 里写入的 "发型 #123" 回填
    private static readonly Regex HairSlotRegex = new(@"^发型 #(\d+)$", RegexOptions.Compiled);

    // 常规装备模型路径（如 obj/body/e0001/...），用于排除非底层体型模型。
    private static readonly Regex EquipmentModelPathRegex = new(@"e\d{4}", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // 体型底座关键词：Keyword = 匹配词；Family = 统一家族；SubType = 规范显示的细分名。
    private static readonly (string Keyword, string Family, string SubType)[] BodyKeywordRules =
    {
        ("bibo", "Bibo", "Bibo+"),
        ("yab", "Bibo", "YAB"),
        ("lavabod", "Bibo", "Lavabod"),
        ("eve", "Bibo", "Eve"),
        ("rue", "Bibo", "Rue"),
        ("ruel", "Bibo", "Rue"),
        ("ruem", "Bibo", "Rue"),
        ("rues", "Bibo", "Rue"),
        ("urue", "Bibo", "Rue"),
        ("urs", "Bibo", "Uranus"),
        ("uranus", "Bibo", "Uranus"),
        ("neolithe", "Bibo", "NeoLithe"),
        ("neobelly", "Bibo", "NeoLithe"),
        ("neosbelly", "Bibo", "NeoLithe"),
        ("neombelly", "Bibo", "NeoLithe"),
        ("nymph", "Bibo", "Nymph+"),
        ("venus", "Bibo", "Venus"),
        ("bimbo", "Bibo", "Bimbo+"),
        ("tuna", "Bibo", "Tuna"),
        ("yurippie", "Bibo", "Yurippie"),
        ("citrus", "Bibo", "Citrus+"),
        ("titanfirm", "Gen3", "TitanFirm"),
        ("titan firm", "Gen3", "TitanFirm"),
        ("tight&firm", "Gen3", "TitanFirm"),
        ("tight & firm", "Gen3", "TitanFirm"),
        ("delphinium", "Gen3", "Delphinium"),
        ("shapely", "Gen3", "Shapely"),
        ("tre", "TRE", "TRE"),
        ("gen3", "Gen3", "Gen3"),
        ("gen 3", "Gen3", "Gen3"),
        ("genesis", "Gen3", "Genesis"),
        ("tbse", "TBSE", "TBSE"),
        ("hr3", "TBSE", "HR3"),
    };

    // 过短、容易被普通英文单词包含的关键词（every / true / tree / yours 等）必须按整词匹配。
    private static readonly HashSet<string> BoundarySensitiveBodyKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "eve", "rue", "tre", "urs", "yab", "tuna", "venus", "citrus"
    };

    private static readonly HashSet<string> PreviewSubdirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "preview", "previews", "image", "images", "img", "pic", "pics", "cover", "covers", "showcase", "gallery", "photo", "photos", "render", "renders", "screenshots", "screenshot", "thumb", "thumbnails", "预览", "预览图", "效果图", "封面"
    };

    private static readonly HashSet<string> PreviewBlacklistedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "tex", "texture", "textures", "mtrl", "material", "materials", "chara", "vfx", "bg", "ui", "sound", "common", "shader", "uv", "mask", "normal", "multi", "diffuse", "backup", ".git", "node_modules"
    };

    private static readonly string[] PreviewHardBlacklistSubstrings =
    {
        "_n.", "_norm", "_normal", "_m.", "_mask", "_multi", "_d.", "_diff", "_diffuse", "_id.", "_s.", "_spec", "_rough", "_ao.",
        "uvmap", "wireframe", "atlas", "colormap", "colorset", "watermark", "readme", "patreon", "kofi", "discord", "qrcode"
    };

    private static readonly HashSet<string> PreviewHardBlacklistWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "uv", "icon", "logo", "banner", "credit", "credits", "tos", "terms", "rule", "rules", "qr"
    };

    private static readonly char[] PreviewWordSeparators = { '_', '-', '.', ' ', '(', ')', '[', ']', '{', '}', '+' };

    private static readonly string[] PreviewPositiveNameTokens =
    {
        "preview", "cover", "main", "front", "showcase", "render", "thumb", "封面", "预览", "主图", "效果"
    };

    public static bool IsLikelyPreviewSourcePath(string? filePath, string? modDirName = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !ImageExtensions.Contains(Path.GetExtension(filePath))) return false;
        var full = Path.GetFullPath(filePath);
        var stem = Path.GetFileNameWithoutExtension(full).Trim();
        if (stem.Length == 0) return false;
        var root = ResolveModRoot(full, modDirName);
        var relative = root != null ? Path.GetRelativePath(root, full) : Path.GetFileName(full);
        if (root != null && relative.StartsWith("..", StringComparison.Ordinal)) return false;
        var depth = Math.Max(0, relative.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar));
        if (depth > 3) return false;
        var relativeDir = Path.GetDirectoryName(relative) ?? string.Empty;
        var dirSegments = relativeDir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in dirSegments)
        {
            if (PreviewBlacklistedDirectories.Contains(segment)) return false;
            if (PreviewHardBlacklistWords.Contains(segment)) return false;
        }
        var lowerName = Path.GetFileName(full).ToLowerInvariant();
        if (lowerName.Contains("texture", StringComparison.Ordinal) || lowerName.StartsWith("tex_", StringComparison.Ordinal)
            || lowerName.StartsWith("bibo_", StringComparison.Ordinal) || System.Text.RegularExpressions.Regex.IsMatch(lowerName, @"(?:^|[_-])c\d{4}e\d{4}(?:[_-]|$)", RegexOptions.IgnoreCase))
            return false;
        foreach (var token in PreviewHardBlacklistSubstrings)
        {
            if (lowerName.Contains(token, StringComparison.Ordinal))
                return false;
        }
        foreach (var word in stem.Split(PreviewWordSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (PreviewHardBlacklistWords.Contains(word))
                return false;
        }
        if (lowerName.Contains("normalmap", StringComparison.Ordinal) || lowerName.Contains("lightmap", StringComparison.Ordinal) || lowerName.Contains("shadowmap", StringComparison.Ordinal)) return false;
        if (root == null) return PreviewPositiveNameTokens.Any(lowerName.Contains);
        return true;
    }

    public static int ScorePreviewSourcePath(string? fullPath, string? modDirPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(modDirPath)) return int.MinValue;
        try
        {
            if (!Directory.Exists(modDirPath)) return int.MinValue;
        }
        catch { return int.MinValue; }
        if (!IsLikelyPreviewSourcePath(fullPath, modDirPath)) return int.MinValue;
        string root;
        string full;
        try
        {
            root = Path.GetFullPath(modDirPath);
            full = Path.GetFullPath(fullPath);
        }
        catch { return int.MinValue; }
        var relative = Path.GetRelativePath(root, full);
        var depth = Math.Max(0, relative.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar));
        var dir = Path.GetDirectoryName(relative) ?? string.Empty;
        var dirSegments = dir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        var score = depth == 0 ? 300 : 100;
        if (dirSegments.Any(s => PreviewSubdirNames.Contains(s))) score += 180;
        var name = Path.GetFileNameWithoutExtension(full).ToLowerInvariant();
        foreach (var token in PreviewPositiveNameTokens)
            if (name.Contains(token, StringComparison.Ordinal)) score += 120;
        score -= depth * 10;
        return score;
    }

    private static IEnumerable<string> EnumerateSafePreviewFiles(string root, int maxDepth)
    {
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count > 0)
        {
            var (dir, depth) = pending.Pop();
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir); } catch { continue; }
            foreach (var file in files) yield return file;
            if (depth >= maxDepth) continue;
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(dir); } catch { continue; }
            foreach (var child in dirs)
                if (!PreviewBlacklistedDirectories.Contains(Path.GetFileName(child))) pending.Push((child, depth + 1));
        }
    }
    private static string? ResolveModRoot(string fullPath, string? modDir)
    {
        if (string.IsNullOrWhiteSpace(modDir)) return Path.GetDirectoryName(fullPath);
        var candidate = Path.GetFullPath(modDir);
        if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, Path.GetFileName(fullPath)))) return candidate;
        var current = Path.GetDirectoryName(fullPath);
        while (!string.IsNullOrWhiteSpace(current))
        {
            if (string.Equals(Path.GetFileName(current), modDir, StringComparison.OrdinalIgnoreCase)) return current;
            current = Path.GetDirectoryName(current);
        }
        return Directory.Exists(candidate) ? candidate : Path.GetDirectoryName(fullPath);
    }
    private readonly Configuration _config;
    private readonly IModSourceAdapter _modSource;
    private readonly IReadOnlyList<IModClassifier> _classifiers;
    private readonly LuminaCatalogService? _luminaCatalog;
    private readonly IPluginLog _log;
    private readonly string _cacheFilePath;

    private readonly object _lock = new();
    private List<ModEntry> _entries = new();
    private Dictionary<string, ModEntry> _entryByDir = new(StringComparer.OrdinalIgnoreCase);
    private long _dataRevision = 1;
    private long _entriesVersion = 1;
    private IReadOnlyList<ModEntry>? _cachedSnapshot;
    private long _cachedSnapshotVersion = -1;
    private bool _cachedSnapshotOnlyWearable;
    private IReadOnlyList<ModEntry>? _cachedAllEntriesSnapshot;
    private long _cachedAllEntriesVersion = -1;
    private CancellationTokenSource? _scanCts;

    /// <summary>单调递增的数据版本号：扫描完成、Penumbra 状态刷新、或配置元数据变更时递增，供 UI 做 O(1) 缓存失效判断。</summary>
    public long DataRevision => Interlocked.Read(ref _dataRevision);

    /// <summary>通知外部视图依赖的数据已变化（收藏/置顶/备注/标签/排序等）。</summary>
    public void BumpRevision() => Interlocked.Increment(ref _dataRevision);

    public bool IsScanning { get; private set; }
    public int ScannedCount { get; private set; }
    public int TotalToScan { get; private set; }
    public string LastStatusMessage { get; private set; } = "等待初始化索引";
    /// <summary>Lumina 动态职业目录（无头/未连接时可为 null）。</summary>
    public JobCatalog? Jobs => _luminaCatalog?.Jobs;
    /// <summary>Lumina 目录服务（供外部只读反查路径使用）。</summary>
    public LuminaCatalogService? LuminaCatalog => _luminaCatalog;
    /// <summary>Lumina 染剂表（只读转发，供「精调」双通道染色网格使用）。</summary>
    public IReadOnlyList<(byte Id, string Name, uint ColorRgba, byte Shade)> Stains => _luminaCatalog?.Stains ?? Array.Empty<(byte, string, uint, byte)>();
    /// <summary>Lumina 7.0 眼镜表（只读转发，供「精调」眼镜列表使用）。</summary>
    public IReadOnlyList<(ushort Id, string Name)> Glasses => _luminaCatalog?.Glasses ?? Array.Empty<(ushort, string)>();

    public Guid CurrentCollectionId { get; private set; } = Guid.Empty;
    public string CurrentCollectionName { get; private set; } = "未连接";

    public event Action? OnIndexUpdated;

    public ModIndexService(
        Configuration config,
        IModSourceAdapter modSource,
        IEnumerable<IModClassifier> classifiers,
        IPluginLog log,
        string dataDirectory,
        LuminaCatalogService? luminaCatalog = null)
    {
        _config = config;
        _modSource = modSource;
        _classifiers = classifiers.ToList();
        _luminaCatalog = luminaCatalog ?? _classifiers.OfType<LuminaPathClassifier>().FirstOrDefault()?.Catalog;
        _log = log;
        Directory.CreateDirectory(dataDirectory);
        _cacheFilePath = Path.Combine(dataDirectory, "mod_index_cache_v4.json");

        LoadCacheFromDisk();
    }

    /// <summary>
    /// Glamourer 能否直接替换穿戴：必须真实反查到原版装备 ID（VanillaItems）或原版发型 ID（HairIds），
    /// Glamourer 才能 100% 直接替换试穿；只有标签、没有原版 ID 的杂项一律不算。
    /// </summary>
    public static bool IsGlamourerWearable(ModEntry entry)
    {
        if (entry == null) return false;
        return (entry.VanillaItems is { Count: > 0 }) || (entry.HairIds is { Count: > 0 });
    }

    public static bool IsPureWeaponMod(ModEntry entry)
    {
        if (entry == null) return false;
        var items = entry.VanillaItems ?? new List<VanillaItemRef>();
        return (items.Count > 0 && items.All(i => i.EquipSlotCategory is 1 or 2 or 13 or 14))
            || (items.Count == 0 && (entry.Categories ?? new()).Any(c => c.Contains("武器", StringComparison.OrdinalIgnoreCase)));
    }

    public static bool IsVisibleInSlot(ModEntry entry, string slot, IReadOnlyDictionary<string, HashSet<string>>? overrides = null)
    {
        if (entry == null || string.Equals(slot, "weapon", StringComparison.OrdinalIgnoreCase) || IsPureWeaponMod(entry)) return false;
        if (overrides != null && overrides.TryGetValue(entry.DirectoryName, out var explicitSlots) && explicitSlots.Count > 0)
            return explicitSlots.Contains(slot);
        var items = entry.VanillaItems ?? new List<VanillaItemRef>();
        var multi = items.Select(i => i.EquipSlotCategory).Distinct().Count() >= 2 || (entry.Categories ?? new()).Any(c => c.Contains("套装", StringComparison.OrdinalIgnoreCase));
        if (multi && slot is not "all" and not "set") return false;
        return slot switch
        {
            "all" => true, "set" => multi, "body" => items.Any(i => i.EquipSlotCategory == 4),
            "legs" => items.Any(i => i.EquipSlotCategory == 7), "feet" => items.Any(i => i.EquipSlotCategory == 8),
            "head" => items.Any(i => i.EquipSlotCategory == 3), "hands" => items.Any(i => i.EquipSlotCategory == 5),
            "acc" => items.Any(i => i.EquipSlotCategory is 9 or 10 or 11 or 12), "hair" => entry.HairIds is { Count: > 0 }, _ => false,
        };
    }

    private readonly record struct BodyKeywordHit(int Index, string Family, string SubType);

    /// <summary>
    /// 按文本中最早出现的体型关键词识别底座家族与细分名；不含任何体型关键词时返回 false。
    /// 衣橱据此匹配多体型服装的选项组。
    /// </summary>
    public static bool TryDetectBodyInfo(string? text, out string family, out string bodySubType)
    {
        family = "Unknown";
        bodySubType = string.Empty;
        var hits = FindBodyKeywordHits(text);
        if (hits.Count == 0) return false;
        family = hits[0].Family;
        bodySubType = hits[0].SubType;
        return true;
    }

    /// <summary>
    /// 识别条目的体型底座家族、细分体型名，以及是否为纯底层基础体型模型 Mod。
    /// 选项组里同时出现 ≥2 个不同家族（如 Bibo + Gen3）时归为 Universal。
    /// </summary>
    public static void ClassifyBodyInfo(ModEntry entry)
    {
        if (entry == null) return;

        var optionFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var optionHits = new List<BodyKeywordHit>();
        if (entry.OptionGroups != null)
        {
            foreach (var group in entry.OptionGroups)
            {
                if (group?.Options == null) continue;
                foreach (var option in group.Options)
                {
                    var hits = FindBodyKeywordHits(option);
                    if (hits.Count == 0) continue;
                    optionHits.AddRange(hits);
                    foreach (var hit in hits) optionFamilies.Add(hit.Family);
                }
            }
        }

        var family = "Unknown";
        var bodySubType = string.Empty;

        if (optionFamilies.Count >= 2)
        {
            family = "Universal";
        }
        else if (optionFamilies.Count == 1 && optionHits.Count > 0)
        {
            family = optionFamilies.First();
            bodySubType = optionHits.First(h => string.Equals(h.Family, family, StringComparison.OrdinalIgnoreCase)).SubType;
        }
        else if (TryDetectBodyInfo(entry.DisplayName, out var nameFamily, out var nameSubType))
        {
            family = nameFamily;
            bodySubType = nameSubType;
        }
        else if (TryDetectBodyInfo(entry.Description, out var descFamily, out var descSubType))
        {
            family = descFamily;
            bodySubType = descSubType;
        }
        else if (TryDetectBodyInfo(entry.Author, out var authorFamily, out var authorSubType))
        {
            family = authorFamily;
            bodySubType = authorSubType;
        }
        else if (TryDetectBodyInfo(entry.DirectoryName, out var dirFamily, out var dirSubType))
        {
            family = dirFamily;
            bodySubType = dirSubType;
        }
        else if (entry.ReplacedGamePaths != null)
        {
            foreach (var rawPath in entry.ReplacedGamePaths)
            {
                if (TryDetectBodyInfo(rawPath, out var pathFamily, out var pathSubType))
                {
                    family = pathFamily;
                    bodySubType = pathSubType;
                    break;
                }
            }
        }

        entry.BodyFamily = family;
        entry.BodySubType = bodySubType;
        entry.IsBaseBodyMod = DetectIsBaseBodyMod(entry, family);
    }

    private static List<BodyKeywordHit> FindBodyKeywordHits(string? text)
    {
        var hits = new List<BodyKeywordHit>();
        if (string.IsNullOrEmpty(text)) return hits;

        foreach (var (keyword, family, canonicalSubType) in BodyKeywordRules)
        {
            var checkBoundary = BoundarySensitiveBodyKeywords.Contains(keyword);
            var from = 0;
            while (from < text.Length)
            {
                var idx = text.IndexOf(keyword, from, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) break;
                from = idx + keyword.Length;

                if (checkBoundary)
                {
                    if (idx > 0 && IsAsciiAlphaNumeric(text[idx - 1])) continue;
                    var end = idx + keyword.Length;
                    if (end < text.Length && IsAsciiAlphaNumeric(text[end])) continue;
                }

                hits.Add(new BodyKeywordHit(idx, family, BuildBodySubType(text, idx, keyword, canonicalSubType)));
            }
        }

        hits.Sort((a, b) => a.Index.CompareTo(b.Index));
        return hits;
    }

    private static bool IsAsciiAlphaNumeric(char c)
        => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');

    /// <summary>从命中位置向后取出词元，保留 "+" / "-X" 等细分后缀（如 Bibo+、TBSE-X）。</summary>
    private static string BuildBodySubType(string text, int keywordIndex, string keyword, string canonicalSubType)
    {
        var keywordEnd = keywordIndex + keyword.Length;
        var end = keywordEnd;
        while (end < text.Length)
        {
            var c = text[end];
            if (IsAsciiAlphaNumeric(c) || c == '+')
            {
                end++;
                continue;
            }
            if (c == '-' && end + 1 < text.Length && IsAsciiAlphaNumeric(text[end + 1]))
            {
                end++;
                continue;
            }
            break;
        }

        var suffix = end > keywordEnd ? text[keywordEnd..end] : string.Empty;
        if (canonicalSubType.EndsWith("+", StringComparison.Ordinal) && suffix.StartsWith("+", StringComparison.Ordinal))
            suffix = suffix[1..];
        return canonicalSubType + suffix;
    }

    private static bool DetectIsBaseBodyMod(ModEntry entry, string family)
    {
        if (entry.VanillaItems is { Count: > 0 }) return false;
        if (!HasOnlyBaseBodyModelPaths(entry.ReplacedGamePaths)) return false;
        if (!string.Equals(family, "Unknown", StringComparison.OrdinalIgnoreCase)) return true;
        return HasBaseBodyKeyword(entry);
    }

    /// <summary>
    /// 替换路径必须全部位于 chara/human/.../obj/body/ 基础身体区域，至少包含一个 .mdl，
    /// 且不含 e#### 常规装备路径；纯皮肤贴图/指甲/妆容/骨骼不含 .mdl，返回 false。
    /// </summary>
    private static bool HasOnlyBaseBodyModelPaths(List<string>? paths)
    {
        if (paths == null || paths.Count == 0) return false;
        var hasModel = false;
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var path = raw.Replace('\\', '/');
            if (!path.Contains("chara/human/", StringComparison.OrdinalIgnoreCase)) return false;
            if (!path.Contains("/obj/body/", StringComparison.OrdinalIgnoreCase)) return false;
            if (EquipmentModelPathRegex.IsMatch(path)) return false;
            if (path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) hasModel = true;
        }
        return hasModel;
    }

    private static bool HasBaseBodyKeyword(ModEntry entry)
    {
        if (ContainsBaseBodyPhrase(entry.DisplayName) || ContainsBaseBodyPhrase(entry.Description)) return true;
        if (entry.OptionGroups != null)
        {
            foreach (var group in entry.OptionGroups)
            {
                if (group?.Options == null) continue;
                foreach (var option in group.Options)
                    if (ContainsBaseBodyPhrase(option)) return true;
            }
        }
        if (entry.ReplacedGamePaths != null)
        {
            foreach (var path in entry.ReplacedGamePaths)
                if (ContainsBaseBodyPhrase(path)) return true;
        }
        return false;
    }

    private static bool ContainsBaseBodyPhrase(string? text)
        => !string.IsNullOrEmpty(text)
           && (text.Contains("base body", StringComparison.OrdinalIgnoreCase) || text.Contains("底模", StringComparison.Ordinal));

    /// <summary>只读查询：指定目录的 Mod 是否为纯底层基础体型模型（不受「仅收录可试穿」显示筛选影响）。</summary>
    public bool IsBaseBodyModDir(string dirName)
    {
        if (string.IsNullOrWhiteSpace(dirName)) return false;
        lock (_lock)
        {
            return _entryByDir.TryGetValue(dirName, out var entry) && entry != null && entry.IsBaseBodyMod;
        }
    }

    /// <summary>全库条目数（不受「仅收录可试穿」开关影响）。</summary>
    public int TotalModCount
    {
        get { lock (_lock) return _entries.Count; }
    }

    /// <summary>全库中可被 Glamourer 直接试穿的条目数（不受开关影响）。</summary>
    public int WearableModCount
    {
        get { lock (_lock) return _entries.Count(IsGlamourerWearable); }
    }

    public IReadOnlyList<ModEntry> GetSnapshot()
    {
        bool onlyWearable = _config.OnlyGlamourerWearableMods;
        lock (_lock)
        {
            if (_cachedSnapshot != null
                && _cachedSnapshotVersion == _entriesVersion
                && _cachedSnapshotOnlyWearable == onlyWearable)
            {
                return _cachedSnapshot;
            }

            // 只做读取时筛选，不改原始缓存文件；关闭开关立刻恢复全库。
            _cachedSnapshot = onlyWearable
                ? _entries.Where(IsGlamourerWearable).ToList()
                : _entries.ToList();
            _cachedSnapshotVersion = _entriesVersion;
            _cachedSnapshotOnlyWearable = onlyWearable;
            return _cachedSnapshot;
        }
    }

    /// <summary>返回完整索引快照，不受「仅收录可试穿」显示筛选影响；供衣橱按目录解析已绑定部件。</summary>
    public IReadOnlyList<ModEntry> GetAllEntriesSnapshot()
    {
        lock (_lock)
        {
            if (_cachedAllEntriesSnapshot != null && _cachedAllEntriesVersion == _entriesVersion)
                return _cachedAllEntriesSnapshot;
            _cachedAllEntriesSnapshot = _entries.ToList();
            _cachedAllEntriesVersion = _entriesVersion;
            return _cachedAllEntriesSnapshot;
        }
    }

    public ModEntry? FindByDir(string dirName)
    {
        lock (_lock)
        {
            if (!_entryByDir.TryGetValue(dirName, out var entry)) return null;
            if (_config.OnlyGlamourerWearableMods && !IsGlamourerWearable(entry)) return null;
            return entry;
        }
    }

    public string ResolveModRootPath()
    {
        var fromIpc = _modSource.GetModDirectory();
        if (!string.IsNullOrWhiteSpace(fromIpc) && Directory.Exists(fromIpc))
            return fromIpc;
        return _config.ModRootPath;
    }

    public void StartBackgroundScan(bool forceFullRescan = false)
    {
        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        Task.Run(() => ScanInternal(forceFullRescan, ct), ct);
    }

    private void ScanInternal(bool forceFullRescan, CancellationToken ct)
    {
        var root = ResolveModRootPath();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            LastStatusMessage = $"未找到 Mod 目录：{root}";
            _log.Warning($"[Mixwell] {LastStatusMessage}");
            return;
        }

        IsScanning = true;
        ScannedCount = 0;
        LastStatusMessage = $"正在增量扫描 {root} ...";

        try
        {
            var topDirs = Directory.GetDirectories(root);
            TotalToScan = topDirs.Length;

            Dictionary<string, ModEntry> previous;
            lock (_lock)
            {
                previous = new Dictionary<string, ModEntry>(_entryByDir, StringComparer.OrdinalIgnoreCase);
            }

            var bag = new ConcurrentBag<ModEntry>();
            int processed = 0;

            Parallel.ForEach(topDirs, new ParallelOptions
            {
                CancellationToken = ct,
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 6)
            }, dirPath =>
            {
                var dirName = Path.GetFileName(dirPath);
                if (string.IsNullOrEmpty(dirName) || dirName.StartsWith('.'))
                    return;

                var lastWrite = Directory.GetLastWriteTimeUtc(dirPath);
                if (!forceFullRescan && previous.TryGetValue(dirName, out var cached) && cached.LastWriteTimeUtc == lastWrite)
                {
                    cached.FullPath = dirPath;
                    bag.Add(cached);
                }
                else
                {
                    var parsed = ParseSingleModTopLevelOnly(dirPath, dirName, lastWrite);
                    if (parsed != null)
                    {
                        foreach (var classifier in _classifiers)
                            classifier.Classify(parsed);
                        EnrichDerivedCatalogFields(parsed);
                        ClassifyBodyInfo(parsed);
                        bag.Add(parsed);
                    }
                }

                var count = Interlocked.Increment(ref processed);
                if ((count & 31) == 0 || count == TotalToScan)
                    ScannedCount = count;
            });

            var sorted = bag.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            var map = new Dictionary<string, ModEntry>(sorted.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var item in sorted)
                map[item.DirectoryName] = item;

            lock (_lock)
            {
                _entries = sorted;
                _entryByDir = map;
                _entriesVersion++;
                _cachedSnapshot = null;
                _cachedAllEntriesSnapshot = null;
            }
            Interlocked.Increment(ref _dataRevision);

            SaveCacheToDisk(sorted);
            RefreshLivePenumbraStatesAndConflicts();

            var totalCount = sorted.Count;
            var wearableCount = sorted.Count(IsGlamourerWearable);
            var onlyWearable = _config.OnlyGlamourerWearableMods;
            var includedCount = onlyWearable ? wearableCount : totalCount;
            LastStatusMessage = $"索引完成：全库 {totalCount} 个，当前收录 {includedCount} 个（{(onlyWearable ? "仅可试穿" : "全库模式")}，来源：{root}）";
            _log.Information($"[Mixwell] 索引完成：全库 {totalCount} 个，当前收录可试穿 Mod {includedCount} 个");
            OnIndexUpdated?.Invoke();
        }
        catch (OperationCanceledException)
        {
            LastStatusMessage = "扫描已取消";
        }
        catch (Exception ex)
        {
            LastStatusMessage = $"扫描异常：{ex.Message}";
            _log.Error(ex, "[Mixwell] 扫描 Mod 目录失败");
        }
        finally
        {
            IsScanning = false;
        }
    }

    /// <summary>
    /// 仅读取单个 Mod 顶层 JSON 与顶层图片，绝不递归进入大体积二进制子目录。
    /// </summary>
    private static ModEntry? ParseSingleModTopLevelOnly(string dirPath, string dirName, DateTime lastWriteUtc)
    {
        var metaPath = Path.Combine(dirPath, "meta.json");
        if (!File.Exists(metaPath))
            return null;

        var entry = new ModEntry
        {
            DirectoryName = dirName,
            FullPath = dirPath,
            DisplayName = dirName,
            LastWriteTimeUtc = lastWriteUtc
        };

        var replacedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var metaJson = JObject.Parse(File.ReadAllText(metaPath));
            entry.DisplayName = metaJson.Value<string>("Name") ?? dirName;
            entry.Author = metaJson.Value<string>("Author") ?? string.Empty;
            entry.Version = metaJson.Value<string>("Version") ?? string.Empty;
            entry.Description = metaJson.Value<string>("Description") ?? string.Empty;

            // Penumbra 1.7+ (FileVersion >= 4): DefaultData 与 Groups 合并在 meta.json 内
            if (metaJson["DefaultData"] is JObject defaultData)
            {
                ExtractFilesAndSwaps(defaultData, replacedPaths);
            }

            if (metaJson["Groups"] is JArray groupsArr)
            {
                foreach (var grpObj in groupsArr.OfType<JObject>())
                {
                    ExtractGroupObject(grpObj, replacedPaths, entry.OptionGroups);
                }
            }
        }
        catch
        {
            // meta.json 损坏时回退目录名
        }

        try
        {
            var candidates = new List<string>();
            foreach (var file in EnumerateSafePreviewFiles(dirPath, 3))
            {
                var relative = Path.GetRelativePath(dirPath, file);
                var depth = relative.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar);
                if (depth > 3) continue;
                var ext = Path.GetExtension(file);
                if (ImageExtensions.Contains(ext))
                {
                    if (IsLikelyPreviewSourcePath(file, dirPath)) candidates.Add(file);
                    continue;
                }
                if (depth != 0 || !ext.Equals(".json", StringComparison.OrdinalIgnoreCase)) continue;
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("default_mod.json", StringComparison.OrdinalIgnoreCase)) ExtractFilesFromModJson(file, replacedPaths);
                else if (fileName.StartsWith("group_", StringComparison.OrdinalIgnoreCase)) ExtractGroupFromJson(file, replacedPaths, entry.OptionGroups);
            }
            entry.DiscoveredEmbeddedImages = candidates
                .OrderByDescending(p => ScorePreviewSourcePath(p, dirPath))
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .ToList();
        }
        catch
        {
            // 忽略单个目录权限错误
        }
        // 优先保留 .mdl / .mtrl 路径用于装备部位与 Lumina 反查，防止海量 .tex 占满上限
        // Keep every core model/material path. Limit auxiliary paths to preserve scan performance.
        var corePaths = replacedPaths.Where(IsCoreModelOrMaterialPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        var auxiliaryLimit = Math.Max(0, 160 - corePaths.Count);
        var auxiliaryPaths = replacedPaths.Where(p => !IsCoreModelOrMaterialPath(p)).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Take(auxiliaryLimit);
        corePaths.AddRange(auxiliaryPaths);
        entry.ReplacedGamePaths = corePaths;
        return entry;
    }

    private static bool IsCoreModelOrMaterialPath(string path) => path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase);

    private static void ExtractFilesAndSwaps(JObject container, HashSet<string> target)
    {
        if (container["Files"] is JObject filesObj)
        {
            foreach (var prop in filesObj.Properties())
                target.Add(prop.Name);
        }
        if (container["FileSwaps"] is JObject swapsObj)
        {
            foreach (var prop in swapsObj.Properties())
                target.Add(prop.Name);
        }
    }

    private static void ExtractGroupObject(JObject obj, HashSet<string> target, List<ModOptionGroup> groups)
    {
        var groupName = obj.Value<string>("Name");
        var groupType = obj.Value<string>("Type") ?? "Single";

        var group = new ModOptionGroup
        {
            GroupName = string.IsNullOrWhiteSpace(groupName) ? "选项组" : groupName,
            Type = groupType
        };

        if (obj["Options"] is JArray optionsArr)
        {
            foreach (var optToken in optionsArr.OfType<JObject>())
            {
                var optName = optToken.Value<string>("Name");
                if (!string.IsNullOrWhiteSpace(optName))
                    group.Options.Add(optName);

                ExtractFilesAndSwaps(optToken, target);
            }
        }

        if (group.Options.Count > 0)
            groups.Add(group);
    }

    private static void ExtractFilesFromModJson(string jsonPath, HashSet<string> target)
    {
        try
        {
            ExtractFilesAndSwaps(JObject.Parse(File.ReadAllText(jsonPath)), target);
        }
        catch
        {
        }
    }

    private static void ExtractGroupFromJson(string jsonPath, HashSet<string> target, List<ModOptionGroup> groups)
    {
        try
        {
            ExtractGroupObject(JObject.Parse(File.ReadAllText(jsonPath)), target, groups);
        }
        catch
        {
        }
    }

    /// <summary>
    /// 从 Penumbra IPC 同步实时启停状态、优先级，并计算同游戏路径冲突。
    /// </summary>
    public void RefreshLivePenumbraStatesAndConflicts()
    {
        var currentCol = _modSource.GetCurrentCollection();
        if (currentCol == null)
        {
            CurrentCollectionId = Guid.Empty;
            CurrentCollectionName = "Penumbra 未连接";
            return;
        }

        CurrentCollectionId = currentCol.Value.Id;
        CurrentCollectionName = currentCol.Value.Name;

        List<ModEntry> snapshot;
        lock (_lock)
        {
            snapshot = _entries.ToList();
        }

        var pathToEnabledMods = new Dictionary<string, List<ModEntry>>(StringComparer.OrdinalIgnoreCase);
        var onlyWearable = _config.OnlyGlamourerWearableMods;

        foreach (var mod in snapshot)
        {
            mod.ConflictingModDirs.Clear();
            mod.IsShadowedByConflict = false;

            if (_modSource.TryGetModSettings(CurrentCollectionId, mod.DirectoryName, out var enabled, out var priority, out _))
            {
                mod.IsEnabled = enabled;
                mod.Priority = priority;
            }
            else
            {
                mod.IsEnabled = false;
                mod.Priority = 0;
            }

            if (!mod.IsEnabled) continue;

            // 开启精简收录时，冲突只在这批可试穿 Mod 之间计算，避免特效/音效等杂项的路径噪音。
            if (onlyWearable && !IsGlamourerWearable(mod)) continue;

            foreach (var gamePath in mod.ReplacedGamePaths)
            {
                if (!pathToEnabledMods.TryGetValue(gamePath, out var list))
                {
                    list = new List<ModEntry>();
                    pathToEnabledMods[gamePath] = list;
                }
                list.Add(mod);
            }
        }

        // 计算同路径冲突与被覆盖状态
        foreach (var (_, group) in pathToEnabledMods)
        {
            if (group.Count < 2) continue;
            var maxPriority = group.Max(m => m.Priority);

            foreach (var mod in group)
            {
                foreach (var other in group)
                {
                    if (other.DirectoryName.Equals(mod.DirectoryName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!mod.ConflictingModDirs.Contains(other.DirectoryName, StringComparer.OrdinalIgnoreCase))
                        mod.ConflictingModDirs.Add(other.DirectoryName);
                }

                if (mod.Priority < maxPriority)
                    mod.IsShadowedByConflict = true;
            }
        }

        Interlocked.Increment(ref _dataRevision);
    }

    private void LoadCacheFromDisk()
    {
        try
        {
            if (!File.Exists(_cacheFilePath)) return;
            var json = File.ReadAllText(_cacheFilePath);
            var list = JsonConvert.DeserializeObject<List<ModEntry>>(json);
            if (list == null) return;

            var backfilled = BackfillHairIds(list);
            if (backfilled > 0)
                _log.Information($"[Mixwell] 索引缓存回填 HairIds：{backfilled} 个发型 Mod（由 Slots 解析）。");

            // 零重扫回填：旧缓存没有逐种族发型或武器适用职业时，只读内存里的路径/原版物品反查结果。
            var (raceHairCount, weaponJobCount) = BackfillDerivedCatalogFields(list);
            if (raceHairCount > 0 || weaponJobCount > 0)
                _log.Information($"[Mixwell] 索引缓存内存回填：逐种族发型 {raceHairCount} 个，武器适用职业 {weaponJobCount} 个（未重扫硬盘）。");

            // 旧缓存文件无需删除：加载后按当前规则重新识别体型底座信息，并过滤非预览的贴图路径。
            foreach (var entry in list)
            {
                if (entry == null) continue;
                ClassifyBodyInfo(entry);
                if (entry.DiscoveredEmbeddedImages is { Count: > 0 })
                    entry.DiscoveredEmbeddedImages.RemoveAll(p => !IsLikelyPreviewSourcePath(p, entry.DirectoryName));
            }

            lock (_lock)
            {
                _entries = list;
                _entryByDir = list.ToDictionary(e => e.DirectoryName, StringComparer.OrdinalIgnoreCase);
                _entriesVersion++;
                _cachedSnapshot = null;
                _cachedAllEntriesSnapshot = null;
            }
            Interlocked.Increment(ref _dataRevision);
            var wearableCount = list.Count(IsGlamourerWearable);
            var onlyWearable = _config.OnlyGlamourerWearableMods;
            var includedCount = onlyWearable ? wearableCount : list.Count;
            LastStatusMessage = $"已从缓存加载：全库 {list.Count} 个，当前收录 {includedCount} 个（{(onlyWearable ? "仅可试穿" : "全库模式")}）";
            _log.Information($"[Mixwell] 索引缓存已加载：全库 {list.Count} 个，其中可试穿 Mod {wearableCount} 个，当前收录 {includedCount} 个（仅收录可试穿：{(onlyWearable ? "开" : "关")}）");
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[Mixwell] 读取索引缓存失败，将重新全量扫描。");
        }
    }

    /// <summary>
    /// 兼容旧缓存：HairIds 为空但 Slots 含 "发型 #123" 的条目，按 Slots 顺序回填发型编号（去重）。
    /// </summary>
    private static int BackfillHairIds(List<ModEntry> list)
    {
        int backfilled = 0;
        foreach (var entry in list)
        {
            entry.HairIds ??= new List<int>();
            if (entry.HairIds.Count > 0 || entry.Slots == null) continue;

            foreach (var slot in entry.Slots)
            {
                var match = HairSlotRegex.Match(slot ?? string.Empty);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var hairId) && !entry.HairIds.Contains(hairId))
                    entry.HairIds.Add(hairId);
            }
            if (entry.HairIds.Count > 0) backfilled++;
        }
        return backfilled;
    }

    /// <summary>
    /// 扫描后/加载缓存时幂等补齐派生字段：HairIdsByRace 来自 ReplacedGamePaths，WeaponJobIds 来自 VanillaItems
    /// 对应的 Lumina ClassJobCategory 反查缓存。整个过程只在内存中完成，不触发任何硬盘重扫。
    /// </summary>
    private void EnrichDerivedCatalogFields(ModEntry entry)
    {
        entry.HairIds ??= new List<int>();
        entry.WeaponJobIds ??= new List<uint>();
        entry.VanillaItems ??= new List<VanillaItemRef>();
        entry.ReplacedGamePaths ??= new List<string>();

        // 重新建一份忽略大小写的字典，避免旧 JSON 反序列化后 Key 大小写敏感或混入重复键。
        var byRace = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        if (entry.HairIdsByRace != null)
        {
            foreach (var (rawCode, ids) in entry.HairIdsByRace)
            {
                var code = RaceCatalog.NormalizeRaceCode(rawCode);
                if (code.Length == 0 || ids == null) continue;
                if (!byRace.TryGetValue(code, out var target)) { target = new List<int>(); byRace[code] = target; }
                foreach (var id in ids)
                    if (id > 0 && !target.Contains(id)) target.Add(id);
            }
        }

        foreach (var rawPath in entry.ReplacedGamePaths)
        {
            if (!RaceCatalog.TryExtractHairInfo(rawPath, out var raceCode, out var hairId)) continue;
            if (!byRace.TryGetValue(raceCode, out var ids)) { ids = new List<int>(); byRace[raceCode] = ids; }
            if (!ids.Contains(hairId)) ids.Add(hairId);
            if (!entry.HairIds.Contains(hairId)) entry.HairIds.Add(hairId);
        }
        entry.HairIdsByRace = byRace;

        if (entry.WeaponJobIds.Count == 0 && _luminaCatalog != null && entry.VanillaItems.Count > 0)
        {
            foreach (var jobId in _luminaCatalog.Jobs.ResolveJobsFromVanillaItems(entry.VanillaItems))
                if (!entry.WeaponJobIds.Contains(jobId)) entry.WeaponJobIds.Add(jobId);
        }
    }

    private (int RaceHairCount, int WeaponJobCount) BackfillDerivedCatalogFields(List<ModEntry> list)
    {
        int raceHairCount = 0, weaponJobCount = 0;
        foreach (var entry in list)
        {
            if (entry == null) continue;
            var hadRaceHair = entry.HairIdsByRace is { Count: > 0 };
            var hadWeaponJobs = entry.WeaponJobIds is { Count: > 0 };
            EnrichDerivedCatalogFields(entry);
            if (!hadRaceHair && entry.HairIdsByRace.Count > 0) raceHairCount++;
            if (!hadWeaponJobs && entry.WeaponJobIds.Count > 0) weaponJobCount++;
        }
        return (raceHairCount, weaponJobCount);
    }

    private void SaveCacheToDisk(List<ModEntry> list)
    {
        try
        {
            var json = JsonConvert.SerializeObject(list, Formatting.None);
            File.WriteAllText(_cacheFilePath, json);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[Mixwell] 写入索引缓存失败。");
        }
    }

    public void Dispose()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
    }
}
