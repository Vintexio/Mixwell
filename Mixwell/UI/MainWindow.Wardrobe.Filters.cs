using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using ModAtlas.Core.Models;
using ModAtlas.Services;

namespace ModAtlas.UI;

public sealed partial class MainWindow
{
    // ===================== 主分类胶囊栏 =====================
    private List<string> GetOrderedCategories()
    {
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (_config.WardrobeCategoryOrder != null)
        {
            foreach (var cat in _config.WardrobeCategoryOrder)
            {
                if (string.IsNullOrEmpty(cat) || !WardrobeMainCategories.Contains(cat) || !seen.Add(cat)) continue;
                ordered.Add(cat);
            }
        }
        foreach (var cat in WardrobeMainCategories)
        {
            if (seen.Add(cat)) ordered.Add(cat);
        }
        return ordered;
    }

    private void MoveWardrobeCategory(int fromIndex, int toIndex)
    {
        var ordered = GetOrderedCategories();
        if (fromIndex < 0 || fromIndex >= ordered.Count) return;
        toIndex = Math.Clamp(toIndex, 0, ordered.Count - 1);
        if (fromIndex == toIndex) return;
        string moved = ordered[fromIndex];
        ordered.RemoveAt(fromIndex);
        ordered.Insert(toIndex, moved);
        _config.WardrobeCategoryOrder = ordered;
        _saveConfig();
    }

    private void DrawWardrobeCategoryBar()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        float x = 0f, y = 0f;
        float rowH = 26f, gap = 5f;
        Vector2 start = ImGui.GetCursorScreenPos();
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        var orderedCategories = GetOrderedCategories();

        for (int idx = 0; idx < orderedCategories.Count; idx++)
        {
            string cat = orderedCategories[idx];
            string label = cat == "⭐ 收藏" ? "收藏" : cat;
            bool active = _wardrobeCategory == cat;
            string drawLabel = cat == "⭐ 收藏" ? (active ? "★ 收藏" : "☆ 收藏") : label;
            float tw = ImGui.CalcTextSize(drawLabel).X;
            float w = tw + 22f;
            if (x > 0f && x + w > availW) { x = 0f; y += rowH + gap; }
            Vector2 p = new(start.X + x, start.Y + y);
            Vector2 sz = new(w, rowH);
            ImGui.SetCursorScreenPos(p);
            ImGui.PushID("wcat_" + cat);
            ImGui.InvisibleButton("##hit", sz);
            if (_guideTourActive && _guideStep == 4 && cat == "角色卡")
            {
                // 第 5 步（角色卡 & 身材联动）高亮角色卡分类胶囊这个真实控件。
                _guideTargetMin = ImGui.GetItemRectMin();
                _guideTargetMax = ImGui.GetItemRectMax();
                _guideTargetHasRect = true;
            }
            bool hovered = ImGui.IsItemHovered();
            bool clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

            // 拖拽换位：payload 标记类型，源索引记在 _dragCategoryIndex（下一帧按新顺序重绘）。
            if (ImGui.BeginDragDropSource(ImGuiDragDropFlags.SourceAllowNullId))
            {
                _dragCategoryIndex = idx;
                ImGui.SetDragDropPayload("MIXWELL_CAT", new byte[] { 1 }, 0); // 非空标记：ImGui 的 IsDataType 要求 DataSize > 0
                ImGui.TextUnformatted(drawLabel);
                ImGui.EndDragDropSource();
            }
            if (ImGui.BeginDragDropTarget())
            {
                var acceptedPayload = ImGui.AcceptDragDropPayload("MIXWELL_CAT");
                if (!acceptedPayload.IsNull)
                {
                    int fromIndex = _dragCategoryIndex;
                    if (fromIndex >= 0 && fromIndex < orderedCategories.Count && fromIndex != idx)
                        MoveWardrobeCategory(fromIndex, idx);
                }
                ImGui.EndDragDropTarget();
            }

            // 右键调整菜单：每个胶囊使用带分类名后缀的唯一弹窗 ID，并与 EndPopup 严格成对。
            if (ImGui.BeginPopupContextItem("##catOrder_" + cat))
            {
                try
                {
                    if (ImGui.MenuItem("⏮ 移到最前##catMoveFirst", string.Empty, false, idx > 0)) MoveWardrobeCategory(idx, 0);
                    if (ImGui.MenuItem("← 左移一格##catMoveLeft", string.Empty, false, idx > 0)) MoveWardrobeCategory(idx, idx - 1);
                    if (ImGui.MenuItem("→ 右移一格##catMoveRight", string.Empty, false, idx < orderedCategories.Count - 1)) MoveWardrobeCategory(idx, idx + 1);
                    if (ImGui.MenuItem("恢复默认顺序##catOrderReset"))
                    {
                        _config.WardrobeCategoryOrder ??= new List<string>();
                        _config.WardrobeCategoryOrder.Clear();
                        _saveConfig();
                    }
                }
                finally
                {
                    ImGui.EndPopup();
                }
            }

            float radius = rowH * 0.5f;
            if (active)
            {
                dl.AddRectFilled(p - new Vector2(1.5f, 1.5f), p + sz + new Vector2(1.5f, 1.5f), UiTheme.U32(UiTheme.WithAlpha(UiTheme.Primary, 0.16f)), radius + 1.5f);
                dl.AddRectFilled(p, p + sz, UiTheme.U32(UiTheme.Primary), radius);
            }
            else
            {
                uint bg = hovered ? UiTheme.U32(UiTheme.ChipHover) : UiTheme.U32(UiTheme.WithAlpha(UiTheme.ChipBg, 0.72f));
                dl.AddRectFilled(p, p + sz, bg, radius);
                dl.AddRect(p + new Vector2(0.5f, 0.5f), p + sz - new Vector2(0.5f, 0.5f), UiTheme.U32(UiTheme.WithAlpha(hovered ? UiTheme.Primary : UiTheme.BorderSoft, hovered ? 0.55f : 0.45f)), radius, ImDrawFlags.RoundCornersAll, 1f);
            }
            uint fg = active ? UiTheme.U32(UiTheme.OnAccent) : UiTheme.U32(hovered ? UiTheme.Text : UiTheme.TextMuted);
            Vector2 ts = ImGui.CalcTextSize(drawLabel);
            dl.AddText(new Vector2(p.X + (w - ts.X) * 0.5f, p.Y + (rowH - ts.Y) * 0.5f), fg, drawLabel);
            if (hovered && clicked)
            {
                if (_wardrobeCategory != cat)
                {
                    _wardrobeCategory = cat;
                    // 切换其他分类页时自动收起旧 Mod 的子选项浮窗，避免残留。
                    _subOptionOpen = false;
                }
            }
            ImGui.PopID();
            x += w + gap;
        }

        // 玩家自建分类 / 自定义标签胶囊（缓存自 _config.CustomTags，右键 Mod 卡片可增删标签）
        var customTags = GetCachedCustomTags();
        for (int tIdx = 0; tIdx < customTags.Count; tIdx++)
        {
            var (tagName, tagCount) = customTags[tIdx];
            string catKey = "#" + tagName;
            bool active = string.Equals(_wardrobeCategory, catKey, StringComparison.OrdinalIgnoreCase);
            string drawLabel = $"# {tagName} ({tagCount})";
            float tw = ImGui.CalcTextSize(drawLabel).X;
            float w = tw + 20f;
            if (x > 0f && x + w > availW) { x = 0f; y += rowH + gap; }
            Vector2 p = new(start.X + x, start.Y + y);
            Vector2 sz = new(w, rowH);
            ImGui.SetCursorScreenPos(p);
            ImGui.PushID("wctag_" + tagName);
            try
            {
                ImGui.InvisibleButton("##hit", sz);
                bool hovered = ImGui.IsItemHovered();
                bool clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);
                if (hovered) ImGui.SetTooltip($"自定义标签「{tagName}」· 共 {tagCount} 个 Mod\n左键筛选 · 右键可全局移除此标签");

                if (ImGui.BeginPopupContextItem("##ctagCtx_" + tagName))
                {
                    try
                    {
                        if (ImGui.MenuItem($"从全部 Mod 移除标签「{tagName}」##ctagDel_" + tagName))
                        {
                            RemoveCustomTagGlobally(tagName);
                            if (active) _wardrobeCategory = "我的搭配";
                        }
                    }
                    finally { ImGui.EndPopup(); }
                }

                float radius = rowH * 0.5f;
                if (active)
                {
                    dl.AddRectFilled(p, p + sz, UiTheme.U32(UiTheme.Primary), radius);
                }
                else
                {
                    uint bg = hovered ? UiTheme.U32(UiTheme.ChipHover) : UiTheme.U32(UiTheme.WithAlpha(UiTheme.TagBg, 0.72f));
                    dl.AddRectFilled(p, p + sz, bg, radius);
                    dl.AddRect(p + new Vector2(0.5f, 0.5f), p + sz - new Vector2(0.5f, 0.5f), UiTheme.U32(UiTheme.WithAlpha(hovered ? UiTheme.Primary : UiTheme.Cyan, 0.45f)), radius, ImDrawFlags.RoundCornersAll, 1f);
                }
                uint fg = active ? UiTheme.U32(UiTheme.OnAccent) : UiTheme.U32(hovered ? UiTheme.Text : UiTheme.TagText);
                Vector2 ts = ImGui.CalcTextSize(drawLabel);
                dl.AddText(new Vector2(p.X + (w - ts.X) * 0.5f, p.Y + (rowH - ts.Y) * 0.5f), fg, drawLabel);
                if (hovered && clicked && !active)
                {
                    _wardrobeCategory = catKey;
                    _subOptionOpen = false;
                }
            }
            finally { ImGui.PopID(); }
            x += w + gap;
        }

        float totalH = y + rowH;
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(1f, totalH));
    }

    private List<(string Tag, int Count)> GetCachedCustomTags()
    {
        long rev = _indexService.DataRevision;
        if (_wardrobeCustomTagsCacheRev == rev)
            return _wardrobeCustomTagsCache;

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var snap = _indexService.GetSnapshot();
        if (snap != null && _config.CustomTags != null && _config.CustomTags.Count > 0)
        {
            for (int i = 0; i < snap.Count; i++)
            {
                var dir = snap[i].DirectoryName;
                if (string.IsNullOrWhiteSpace(dir)) continue;
                if (!_config.CustomTags.TryGetValue(dir, out var tags) || tags == null) continue;
                for (int j = 0; j < tags.Count; j++)
                {
                    var t = (tags[j] ?? string.Empty).Trim();
                    if (t.Length == 0) continue;
                    counts[t] = counts.TryGetValue(t, out int c) ? c + 1 : 1;
                }
            }
        }
        _wardrobeCustomTagsCache = counts
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
        _wardrobeCustomTagsCacheRev = rev;
        return _wardrobeCustomTagsCache;
    }

    private void ToggleModCustomTag(ModEntry mod, string tagName)
    {
        var tag = (tagName ?? string.Empty).Trim();
        if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName) || tag.Length == 0) return;
        _config.CustomTags ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (!_config.CustomTags.TryGetValue(mod.DirectoryName, out var list) || list == null)
        {
            list = new List<string>();
            _config.CustomTags[mod.DirectoryName] = list;
        }
        int existing = list.FindIndex(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            list.RemoveAt(existing);
            if (list.Count == 0) _config.CustomTags.Remove(mod.DirectoryName);
            _saveConfig();
            SetToast($"已从「{mod.DisplayName}」移除标签 #{tag}");
        }
        else
        {
            list.Add(tag);
            _saveConfig();
            SetToast($"已为「{mod.DisplayName}」添加标签 #{tag}");
        }
    }

    private void RemoveCustomTagGlobally(string tagName)
    {
        if (string.IsNullOrWhiteSpace(tagName) || _config.CustomTags == null) return;
        int removed = 0;
        foreach (var key in _config.CustomTags.Keys.ToList())
        {
            var list = _config.CustomTags[key];
            if (list == null) continue;
            int n = list.RemoveAll(t => string.Equals(t, tagName, StringComparison.OrdinalIgnoreCase));
            if (n > 0)
            {
                removed += n;
                if (list.Count == 0) _config.CustomTags.Remove(key);
            }
        }
        if (removed > 0)
        {
            _saveConfig();
            SetToast($"已从 {removed} 个 Mod 移除自定义标签 #{tagName}");
        }
    }

    // ===================== 分类 / 搜索筛选 =====================
    private List<ModEntry> GetModsInCategory(string category, bool applySearch)
    {
        if (!applySearch)
        {
            string catKey = $"{_indexService.DataRevision}|{_config.OnlyGlamourerWearableMods}|{category}";
            if (string.Equals(_wardrobeCategoryModsCacheKey, catKey, StringComparison.Ordinal))
                return _wardrobeCategoryModsCache;

            var cached = new List<ModEntry>();
            var snap = _indexService.GetSnapshot();
            if (snap != null)
            {
                for (int i = 0; i < snap.Count; i++)
                {
                    var mod = snap[i];
                    if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName)) continue;
                    if (!ModMatchesCategory(mod, category)) continue;
                    cached.Add(mod);
                }
            }
            _wardrobeCategoryModsCache = cached;
            _wardrobeCategoryModsCacheKey = catKey;
            return cached;
        }

        var baseList = GetModsInCategory(category, false);
        var q = (_wardrobeSearch ?? string.Empty).Trim();
        if (q.Length == 0) return baseList;
        var result = new List<ModEntry>();
        for (int i = 0; i < baseList.Count; i++)
        {
            if (ModMatchesSearch(baseList[i]))
                result.Add(baseList[i]);
        }
        return result;
    }

    private bool ModMatchesCategory(ModEntry mod, string category)
    {
        if (category == "⭐ 收藏") return true;
        if (!string.IsNullOrEmpty(category) && category[0] == '#')
        {
            string wantedTag = category[1..];
            return _config.CustomTags != null
                && _config.CustomTags.TryGetValue(mod.DirectoryName, out var tags)
                && tags != null
                && tags.Any(t => string.Equals(t, wantedTag, StringComparison.OrdinalIgnoreCase));
        }
        return mod.Categories != null && mod.Categories.Contains(category);
    }

    private List<ModEntry> GetFilteredMods(string category)
    {
        bool needsBodyFamily = _wardrobeBodyCompatOnly || (!string.IsNullOrEmpty(_wardrobeBodyFilter) && IsBodyFilterCategory(category));
        string activeFamily = needsBodyFamily ? _wardrobe.GetCurrentActiveBodyFamily() : string.Empty;
        string cacheKey = $"{_indexService.DataRevision}|{_config.OnlyGlamourerWearableMods}|{category}|{_wardrobeSearch}|{_wardrobeRaceFilter}|{_wardrobeJobFilter}|{_wardrobeBodyCompatOnly}|{_wardrobeBodyFilter}|{activeFamily}|{_config.WardrobeSortMode}|{_wardrobeRandomPick}";
        if (string.Equals(_wardrobeFilteredCacheKey, cacheKey, StringComparison.Ordinal))
            return _wardrobeFilteredCache;

        IEnumerable<ModEntry> query = GetModsInCategory(category, true);
        if (category == "⭐ 收藏")
        {
            var fav = _config.FavoriteModDirs;
            query = query.Where(m => fav.Contains(m.DirectoryName));
        }
        if (category == "发型" && _wardrobeRaceFilter.Length > 0)
        {
            string wanted = RaceCatalog.NormalizeRaceCode(_wardrobeRaceFilter);
            query = query.Where(m => HairSupportsRace(m, wanted));
        }
        if (category == "武器" && _wardrobeJobFilter != 0)
        {
            uint job = _wardrobeJobFilter;
            query = query.Where(m => WeaponSupportsJob(m, job));
        }
        if (_wardrobeBodyCompatOnly && string.IsNullOrEmpty(_wardrobeBodyFilter))
        {
            if (!string.Equals(activeFamily, "Unknown", StringComparison.OrdinalIgnoreCase))
                query = query.Where(m => _wardrobe.IsModCompatibleWithBodyFamily(m, activeFamily));
        }
        else if (!string.IsNullOrEmpty(_wardrobeBodyFilter) && IsBodyFilterCategory(category))
        {
            query = query.Where(m => ModMatchesBodyFilter(m, _wardrobeBodyFilter, activeFamily));
        }

        // 统一排序：置顶永远最前（按 PinnedModDirs 的索引升序），其余按排序模式排列。
        var pinnedDirs = _config.PinnedModDirs;
        int PinnedRank(ModEntry mod)
        {
            int pinnedIndex = GetPinnedIndex(pinnedDirs, mod.DirectoryName);
            return pinnedIndex >= 0 ? pinnedIndex : int.MaxValue;
        }

        List<ModEntry> sorted = _config.WardrobeSortMode switch
        {
            1 => query.OrderBy(PinnedRank).ThenByDescending(m => m.LastWriteTimeUtc).ToList(),
            2 => query.OrderBy(PinnedRank).ThenBy(m => (m.DisplayName ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase).ToList(),
            _ => query.OrderBy(PinnedRank)
                .ThenBy(m => _config.FavoriteModDirs != null && _config.FavoriteModDirs.Contains(m.DirectoryName) ? 0 : 1)
                .ToList(),
        };

        ApplyRandomFirst(sorted, m => m.DirectoryName, m => IsModPinned(m));
        _wardrobeFilteredCache = sorted;
        _wardrobeFilteredCacheKey = cacheKey;
        _wardrobeFilteredCacheVersion++;
        return sorted;
    }

    private static int GetPinnedIndex(IReadOnlyList<string>? pinned, string? key)
    {
        if (pinned == null || string.IsNullOrWhiteSpace(key)) return -1;
        for (int i = 0; i < pinned.Count; i++)
        {
            string? item = pinned[i];
            if (!string.IsNullOrWhiteSpace(item) && string.Equals(item, key, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    private bool IsModPinned(ModEntry mod)
        => mod != null && GetPinnedIndex(_config.PinnedModDirs, mod.DirectoryName) >= 0;

    private bool IsModWornInCategory(ModEntry mod, string category)
    {
        if (mod == null) return false;
        var scope = ScopeForCategory(category);
        if (scope.HasValue)
        {
            return _wardrobe.ActiveTemporaryMods.TryGetValue(scope.Value, out var activeDir)
                && string.Equals(activeDir, mod.DirectoryName, StringComparison.OrdinalIgnoreCase);
        }
        foreach (var kv in _wardrobe.ActiveTemporaryMods)
        {
            if (string.Equals(kv.Value, mod.DirectoryName, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool HairSupportsRace(ModEntry mod, string normalizedRace)
    {
        if (mod.HairIdsByRace == null || mod.HairIdsByRace.Count == 0) return true;
        foreach (var kv in mod.HairIdsByRace)
        {
            if (kv.Value == null || kv.Value.Count == 0) continue;
            if (string.Equals(RaceCatalog.NormalizeRaceCode(kv.Key), normalizedRace, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool WeaponSupportsJob(ModEntry mod, uint jobId)
    {
        if (mod.WeaponJobIds == null || mod.WeaponJobIds.Count == 0) return true;
        return mod.WeaponJobIds.Contains(jobId);
    }

    private static string GetModNote(Configuration config, ModEntry mod)
        => config.ModNotes != null && config.ModNotes.TryGetValue(mod.DirectoryName, out var n) ? (n ?? string.Empty) : string.Empty;

    private List<uint> GetBoundJobsOfMod(ModEntry mod)
    {
        var list = new List<uint>();
        if (_config.JobWeaponBindings == null) return list;
        foreach (var kv in _config.JobWeaponBindings)
            if (string.Equals(kv.Value, mod.DirectoryName, StringComparison.OrdinalIgnoreCase)) list.Add(kv.Key);
        return list;
    }

    private static bool IsBodyFilterCategory(string category)
        => category is "套装" or "上衣" or "下装" or "手部" or "脚部" or "头部" or "饰品" or "⭐ 收藏"
        || (!string.IsNullOrEmpty(category) && category[0] == '#');

    private static (string Family, string SubType) ResolveModBodyInfo(ModEntry mod)
    {
        if (mod == null) return ("Unknown", string.Empty);
        string fam = mod.BodyFamily ?? "Unknown";
        string sub = mod.BodySubType ?? string.Empty;
        if (string.Equals(fam, "Unknown", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(sub))
        {
            if (ModIndexService.TryDetectBodyInfo($"{mod.DisplayName} {mod.Author} {mod.Description} {mod.DirectoryName}", out var liveFam, out var liveSub))
            {
                if (string.Equals(fam, "Unknown", StringComparison.OrdinalIgnoreCase)) fam = liveFam;
                if (string.IsNullOrEmpty(sub)) sub = liveSub;
            }
        }
        return (fam, sub);
    }

    private bool ModMatchesBodyFilter(ModEntry mod, string filter, string activeFamily)
    {
        if (mod == null || string.IsNullOrEmpty(filter)) return true;
        if (string.Equals(filter, "compat", StringComparison.Ordinal))
        {
            if (string.Equals(activeFamily, "Unknown", StringComparison.OrdinalIgnoreCase)) return true;
            return _wardrobe.IsModCompatibleWithBodyFamily(mod, activeFamily);
        }

        var (fam, rawSub) = ResolveModBodyInfo(mod);
        string sub = NormalizeFilterSubType(rawSub);
        if (filter.StartsWith("family:", StringComparison.Ordinal))
        {
            string targetFam = filter["family:".Length..];
            if (string.Equals(targetFam, "Universal", StringComparison.OrdinalIgnoreCase))
                return string.Equals(fam, "Universal", StringComparison.OrdinalIgnoreCase);
            if (string.Equals(fam, targetFam, StringComparison.OrdinalIgnoreCase)
                || string.Equals(fam, "Universal", StringComparison.OrdinalIgnoreCase))
                return true;
            if (mod.OptionGroups != null)
            {
                foreach (var g in mod.OptionGroups)
                {
                    if (g?.Options == null) continue;
                    foreach (var o in g.Options)
                    {
                        if (ModIndexService.TryDetectBodyInfo(o, out var optFam, out _)
                            && string.Equals(optFam, targetFam, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            return false;
        }

        if (filter.StartsWith("sub:", StringComparison.Ordinal))
        {
            string targetSub = filter["sub:".Length..];
            if (string.Equals(sub, targetSub, StringComparison.OrdinalIgnoreCase)) return true;
            if (ModIndexService.TryDetectBodyInfo($"{mod.DisplayName} {mod.Author} {mod.Description}", out _, out var textSub)
                && string.Equals(NormalizeFilterSubType(textSub), targetSub, StringComparison.OrdinalIgnoreCase))
                return true;
            if (mod.OptionGroups != null)
            {
                foreach (var g in mod.OptionGroups)
                {
                    if (g?.Options == null) continue;
                    foreach (var o in g.Options)
                    {
                        if (ModIndexService.TryDetectBodyInfo(o, out _, out var optSub)
                            && string.Equals(NormalizeFilterSubType(optSub), targetSub, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            return false;
        }

        return true;
    }

    private static string NormalizeFilterSubType(string? rawSub)
    {
        if (string.IsNullOrWhiteSpace(rawSub)) return string.Empty;
        string s = rawSub.Trim().TrimEnd('+').Trim();
        if (s.Equals("Bibo", StringComparison.OrdinalIgnoreCase)) return "Bibo+";
        if (s.StartsWith("Rue", StringComparison.OrdinalIgnoreCase)) return "Rue";
        if (s.StartsWith("NeoLithe", StringComparison.OrdinalIgnoreCase) || s.StartsWith("Neobelly", StringComparison.OrdinalIgnoreCase)) return "NeoLithe";
        if (s.StartsWith("Uranus", StringComparison.OrdinalIgnoreCase) || s.Equals("Urs", StringComparison.OrdinalIgnoreCase)) return "Uranus";
        if (s.StartsWith("YAB", StringComparison.OrdinalIgnoreCase)) return "YAB";
        if (s.StartsWith("Nymph", StringComparison.OrdinalIgnoreCase)) return "Nymph";
        if (s.StartsWith("Titan", StringComparison.OrdinalIgnoreCase)) return "TitanFirm";
        if (s.StartsWith("Gen3", StringComparison.OrdinalIgnoreCase) || s.Equals("Genesis", StringComparison.OrdinalIgnoreCase)) return "Gen3";
        if (s.StartsWith("TBSE", StringComparison.OrdinalIgnoreCase) || s.Equals("HR3", StringComparison.OrdinalIgnoreCase)) return "TBSE";
        return s;
    }

    private void DrawWardrobeBodyFilterBar()
    {
        var allMods = GetModsInCategory(_wardrobeCategory, false);
        if (allMods.Count == 0) return;

        string activeFamily = _wardrobe.GetCurrentActiveBodyFamily();
        string statsKey = $"{_indexService.DataRevision}|{_config.OnlyGlamourerWearableMods}|{_wardrobeCategory}|{activeFamily}";
        if (!string.Equals(_wardrobeBodyStatsCacheKey, statsKey, StringComparison.Ordinal))
        {
            _wardrobeBodyCompatCount = string.Equals(activeFamily, "Unknown", StringComparison.OrdinalIgnoreCase)
                ? allMods.Count
                : allMods.Count(m => _wardrobe.IsModCompatibleWithBodyFamily(m, activeFamily));
            _wardrobeBodyFamCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var subMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < allMods.Count; i++)
            {
                var (fam, rawSub) = ResolveModBodyInfo(allMods[i]);
                string sub = NormalizeFilterSubType(rawSub);
                if (!string.Equals(fam, "Unknown", StringComparison.OrdinalIgnoreCase))
                    _wardrobeBodyFamCounts[fam] = _wardrobeBodyFamCounts.TryGetValue(fam, out var fc) ? fc + 1 : 1;
                if (!string.IsNullOrEmpty(sub))
                    subMap[sub] = subMap.TryGetValue(sub, out var sc) ? sc + 1 : 1;
            }
            _wardrobeBodySubCounts = subMap
                .Where(k => k.Value >= 2)
                .OrderByDescending(k => k.Value)
                .ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                .Select(k => (k.Key, k.Value))
                .ToList();
            _wardrobeBodyStatsCacheKey = statsKey;
        }

        int compatCount = _wardrobeBodyCompatCount;
        var famCounts = _wardrobeBodyFamCounts;

        float barH = ImGui.GetFrameHeight() + 14f;
        bool bodyOpen = ImGui.BeginChild("##SubFilterHScroll_Body", new Vector2(ImGui.GetContentRegionAvail().X, barH), false, ImGuiWindowFlags.HorizontalScrollbar);
        try
        {
            if (bodyOpen)
            {
                ScrollSubFilterHorizontallyOnWheel();

                DrawFilterCapsule("按兼容筛选", _wardrobeBodyFilterMode == 0, () => _wardrobeBodyFilterMode = 0, "把同一底座互相兼容的体型（如 Bibo+/YAB/Urs/Rue/NeoLithe）放一起筛选", "bmode_compat");
                DrawFilterCapsule("按每种体型", _wardrobeBodyFilterMode == 1, () => _wardrobeBodyFilterMode = 1, "按具体的每种细分体型（如 Urs / Rue / Bibo+ / TitanFirm）单独筛选", "bmode_sub");
                ImGui.TextDisabled("|");
                ImGui.SameLine(0f, 5f);

                DrawFilterCapsule("全部 (" + allMods.Count + ")", string.IsNullOrEmpty(_wardrobeBodyFilter), () =>
                {
                    _wardrobeBodyFilter = string.Empty;
                    _wardrobeBodyCompatOnly = false;
                }, "显示当前分类下全部 Mod", "b_all");

                if (_wardrobeBodyFilterMode == 0)
                {
                    string curTip = string.Equals(activeFamily, "Unknown", StringComparison.OrdinalIgnoreCase)
                        ? "当前未检测到固定素体，暂不过滤"
                        : "只显示与当前素体（" + activeFamily + "）兼容的 Mod";
                    string curTitle = string.Equals(activeFamily, "Unknown", StringComparison.OrdinalIgnoreCase)
                        ? "★ 兼容当前"
                        : "★ 兼容" + activeFamily + " (" + compatCount + ")";
                    DrawFilterCapsule(curTitle, string.Equals(_wardrobeBodyFilter, "compat", StringComparison.Ordinal), () =>
                    {
                        _wardrobeBodyFilter = "compat";
                        _wardrobeBodyCompatOnly = true;
                    }, curTip, "b_compat");

                    (string Key, string Label, string Tip)[] compatGroups =
                    {
                        ("Bibo", "Bibo兼容组", "Bibo+ / YAB / Urs / Rue / NeoLithe / Nymph+ / Eve / Lavabod 等互通"),
                        ("Gen3", "Gen3兼容组", "Gen3 / TitanFirm / Genesis / Delphinium / Shapely"),
                        ("TBSE", "TBSE兼容组", "TBSE / HR3"),
                        ("Universal", "多体型通用", "同时自带多套底座或标注通用的 Mod"),
                    };
                    foreach (var (key, label, tip) in compatGroups)
                    {
                        int cnt = famCounts.TryGetValue(key, out var c) ? c : 0;
                        if (cnt == 0) continue;
                        string fk = "family:" + key;
                        DrawFilterCapsule(label + " (" + cnt + ")", string.Equals(_wardrobeBodyFilter, fk, StringComparison.OrdinalIgnoreCase), () =>
                        {
                            _wardrobeBodyFilter = fk;
                            _wardrobeBodyCompatOnly = false;
                        }, tip, "bfam_" + key);
                    }
                }
                else
                {
                    foreach (var (subKey, subCnt) in _wardrobeBodySubCounts)
                    {
                        string fk = "sub:" + subKey;
                        DrawFilterCapsule(subKey + " (" + subCnt + ")", string.Equals(_wardrobeBodyFilter, fk, StringComparison.OrdinalIgnoreCase), () =>
                        {
                            _wardrobeBodyFilter = fk;
                            _wardrobeBodyCompatOnly = false;
                        }, "只显示「" + subKey + "」体型的 Mod", "bsub_" + subKey);
                    }
                }
            }
        }
        finally
        {
            ImGui.EndChild();
        }
        ImGui.Dummy(new Vector2(1f, 1f));
    }

    private void DrawWardrobeSubFilterBar()
    {
        var jobs = _indexService.Jobs;
        if (_wardrobeCategory == "发型")
        {
            var allHair = GetModsInCategory("发型", false);
            string cur = RaceCatalog.NormalizeRaceCode(_wardrobeCurrentRaceCode);
            string hairKey = $"{_indexService.DataRevision}|{_config.OnlyGlamourerWearableMods}|{cur}|{string.Join(",", _config.HairRaceFilterOrder ?? new List<string>())}";
            if (!string.Equals(_wardrobeHairStatsCacheKey, hairKey, StringComparison.Ordinal))
            {
                var raceCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < allHair.Count; i++)
                {
                    var m = allHair[i];
                    if (m.HairIdsByRace == null) continue;
                    foreach (var kv in m.HairIdsByRace)
                    {
                        if (kv.Value == null || kv.Value.Count == 0) continue;
                        var rc = RaceCatalog.NormalizeRaceCode(kv.Key);
                        raceCounts[rc] = raceCounts.TryGetValue(rc, out var c) ? c + 1 : 1;
                    }
                }
                var defaultOrdered = new List<(string Code, string Name, int Count)>();
                if (raceCounts.Count > 0)
                {
                    if (cur.Length > 0 && raceCounts.TryGetValue(cur, out var curCount))
                        defaultOrdered.Add((cur, RaceCatalog.GetRaceDisplayName(cur), curCount));
                    foreach (var kv in raceCounts.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal))
                    {
                        if (string.Equals(kv.Key, cur, StringComparison.OrdinalIgnoreCase)) continue;
                        defaultOrdered.Add((kv.Key, RaceCatalog.GetRaceDisplayName(kv.Key), kv.Value));
                    }
                }
                _wardrobeHairOrderedCache = ApplyCustomSubFilterOrder(
                    defaultOrdered,
                    _config.HairRaceFilterOrder,
                    x => x.Code,
                    StringComparer.OrdinalIgnoreCase);
                _wardrobeHairStatsCacheKey = hairKey;
            }
            var ordered = _wardrobeHairOrderedCache;

            float barH = ImGui.GetFrameHeight() + 14f;
            bool hairOpen = ImGui.BeginChild("##SubFilterHScroll_Hair", new Vector2(ImGui.GetContentRegionAvail().X, barH), false, ImGuiWindowFlags.HorizontalScrollbar);
            try
            {
                if (hairOpen)
                {
                    ScrollSubFilterHorizontallyOnWheel();
                    DrawFilterCapsule("全部 (" + allHair.Count + ")", _wardrobeRaceFilter.Length == 0, () => _wardrobeRaceFilter = string.Empty, "显示全部种族可用的发型（滚轮可左右滑动）", "all");
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        var item = ordered[i];
                        bool isCur = cur.Length > 0 && string.Equals(item.Code, cur, StringComparison.OrdinalIgnoreCase);
                        string label = isCur ? "★ " + item.Name + " (" + item.Count + ")" : item.Name + " (" + item.Count + ")";
                        string code = item.Code;
                        DrawSortableFilterCapsule(
                            i,
                            ordered.Count,
                            label,
                            string.Equals(_wardrobeRaceFilter, code, StringComparison.OrdinalIgnoreCase),
                            () => _wardrobeRaceFilter = code,
                            (isCur ? "当前角色的种族：" + item.Name + "（" + code + "）" : "只看适配 " + item.Name + " 的发型") + "\n可拖拽或右键调整排序，滚轮可左右滑动",
                            "race_" + code,
                            "MIXWELL_RACE",
                            (fromIdx, toIdx) =>
                            {
                                _config.HairRaceFilterOrder = ReorderSubFilterKeys(ordered.Select(x => x.Code).ToList(), fromIdx, toIdx);
                                _saveConfig();
                            },
                            () =>
                            {
                                _config.HairRaceFilterOrder ??= new List<string>();
                                _config.HairRaceFilterOrder.Clear();
                                _saveConfig();
                            });
                    }
                }
            }
            finally
            {
                ImGui.EndChild();
            }
            if (ordered.Count == 0) ImGui.TextDisabled("库中暂无带种族信息的发型 Mod。");
            ImGui.Dummy(new Vector2(1f, 1f));
        }
        else if (_wardrobeCategory == "武器")
        {
            var allWeapons = GetModsInCategory("武器", false);
            uint curJob = _wardrobeCurrentJobId;
            string weaponKey = $"{_indexService.DataRevision}|{_config.OnlyGlamourerWearableMods}|{curJob}|{string.Join(",", _config.WeaponJobFilterOrder ?? new List<uint>())}";
            if (!string.Equals(_wardrobeWeaponStatsCacheKey, weaponKey, StringComparison.Ordinal))
            {
                var jobCounts = new Dictionary<uint, int>();
                for (int i = 0; i < allWeapons.Count; i++)
                {
                    var m = allWeapons[i];
                    if (m.WeaponJobIds == null) continue;
                    foreach (var j in m.WeaponJobIds)
                    {
                        if (j == 0) continue;
                        jobCounts[j] = jobCounts.TryGetValue(j, out var c) ? c + 1 : 1;
                    }
                }
                var defaultOrdered = new List<(uint Job, string Name, int Count)>();
                if (curJob != 0 && jobCounts.TryGetValue(curJob, out var curCount))
                    defaultOrdered.Add((curJob, _wardrobeCurrentJobName, curCount));
                foreach (var kv in jobCounts.OrderByDescending(k => k.Value).ThenBy(k => k.Key))
                {
                    if (kv.Key == curJob) continue;
                    defaultOrdered.Add((kv.Key, jobs != null ? jobs.GetJobName(kv.Key) : kv.Key.ToString(), kv.Value));
                }
                _wardrobeWeaponOrderedCache = ApplyCustomSubFilterOrder(
                    defaultOrdered,
                    _config.WeaponJobFilterOrder,
                    x => x.Job,
                    EqualityComparer<uint>.Default);
                _wardrobeWeaponStatsCacheKey = weaponKey;
            }
            var ordered = _wardrobeWeaponOrderedCache;

            float barH = ImGui.GetFrameHeight() + 14f;
            bool weaponOpen = ImGui.BeginChild("##SubFilterHScroll_Weapon", new Vector2(ImGui.GetContentRegionAvail().X, barH), false, ImGuiWindowFlags.HorizontalScrollbar);
            try
            {
                if (weaponOpen)
                {
                    ScrollSubFilterHorizontallyOnWheel();
                    DrawFilterCapsule("全部 (" + allWeapons.Count + ")", _wardrobeJobFilter == 0, () => _wardrobeJobFilter = 0, "显示全部职业的武器（滚轮可左右滑动）", "all");
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        var item = ordered[i];
                        bool isCur = curJob != 0 && item.Job == curJob;
                        string label = isCur ? "★ " + item.Name + " (" + item.Count + ")" : item.Name + " (" + item.Count + ")";
                        uint job = item.Job;
                        DrawSortableFilterCapsule(
                            i,
                            ordered.Count,
                            label,
                            _wardrobeJobFilter == job,
                            () => _wardrobeJobFilter = job,
                            (isCur ? "当前角色的职业：" + item.Name : "只看 " + item.Name + " 的武器") + "\n可拖拽或右键调整排序，滚轮可左右滑动",
                            "job_" + job,
                            "MIXWELL_JOB",
                            (fromIdx, toIdx) =>
                            {
                                _config.WeaponJobFilterOrder = ReorderSubFilterKeys(ordered.Select(x => x.Job).ToList(), fromIdx, toIdx);
                                _saveConfig();
                            },
                            () =>
                            {
                                _config.WeaponJobFilterOrder ??= new List<uint>();
                                _config.WeaponJobFilterOrder.Clear();
                                _saveConfig();
                            });
                    }
                }
            }
            finally
            {
                ImGui.EndChild();
            }
            if (ordered.Count == 0) ImGui.TextDisabled("库中暂无带职业信息的武器 Mod。");
            ImGui.Dummy(new Vector2(1f, 0f));

            if (curJob != 0 && _wardrobe.ActiveTemporaryMods.TryGetValue(WardrobeApplyScope.Weapon, out var activeWeaponDir) && !string.IsNullOrWhiteSpace(activeWeaponDir))
            {
                var activeWeapon = _indexService.GetSnapshot()?.FirstOrDefault(m => string.Equals(m.DirectoryName, activeWeaponDir, StringComparison.OrdinalIgnoreCase));
                bool boundToCur = _config.JobWeaponBindings.TryGetValue(curJob, out var boundDir) && string.Equals(boundDir, activeWeaponDir, StringComparison.OrdinalIgnoreCase);
                if (boundToCur)
                {
                    ImGui.TextColored(UiTheme.Emerald, "✓ 手上这把「" + (activeWeapon?.DisplayName ?? activeWeaponDir) + "」已绑定给 " + _wardrobeCurrentJobName);
                }
                else
                {
                    using (UiTheme.PushButton(ButtonKind.Primary))
                    {
                        if (ImGui.Button("绑定当前职业##BindCurWeapon_" + curJob, new Vector2(0f, 0f)))
                        {
                            bool ok = _wardrobe.BindWeaponToJob(curJob, activeWeaponDir, out var fb);
                            SetToast(fb, !ok);
                        }
                    }
                    ImGui.SameLine();
                    ImGui.TextDisabled("把这把武器固定为「" + _wardrobeCurrentJobName + "」的默认武器");
                }
            }
        }
    }

    private static List<TItem> ApplyCustomSubFilterOrder<TItem, TKey>(
        List<TItem> defaultOrdered,
        List<TKey>? customOrder,
        Func<TItem, TKey> keySelector,
        IEqualityComparer<TKey> comparer) where TKey : notnull
    {
        if (customOrder == null || customOrder.Count == 0 || defaultOrdered.Count <= 1)
            return defaultOrdered;

        var byKey = new Dictionary<TKey, TItem>(comparer);
        foreach (var item in defaultOrdered)
            byKey.TryAdd(keySelector(item), item);

        var result = new List<TItem>(defaultOrdered.Count);
        var added = new HashSet<TKey>(comparer);
        foreach (var k in customOrder)
        {
            if (byKey.TryGetValue(k, out var item) && added.Add(k))
                result.Add(item);
        }
        foreach (var item in defaultOrdered)
        {
            if (added.Add(keySelector(item)))
                result.Add(item);
        }
        return result;
    }

    private static List<TKey> ReorderSubFilterKeys<TKey>(List<TKey> keys, int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= keys.Count) return keys;
        toIndex = Math.Clamp(toIndex, 0, keys.Count - 1);
        if (fromIndex == toIndex) return keys;
        var moved = keys[fromIndex];
        keys.RemoveAt(fromIndex);
        keys.Insert(toIndex, moved);
        return keys;
    }

    private static void ScrollSubFilterHorizontallyOnWheel()
    {
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && MathF.Abs(ImGui.GetIO().MouseWheel) > 0.01f)
        {
            float nextX = Math.Clamp(ImGui.GetScrollX() - ImGui.GetIO().MouseWheel * 48f, 0f, ImGui.GetScrollMaxX());
            ImGui.SetScrollX(nextX);
        }
    }

    private void DrawFilterCapsule(string label, bool active, Action onClick, string tooltip, string idSuffix = "")
    {
        using (UiTheme.PushPillButton(active ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button(label + "##wfilter_" + idSuffix, new Vector2(0f, 0f))) onClick();
        }
        if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(tooltip)) ImGui.SetTooltip(tooltip);
        ImGui.SameLine(0f, 5f);
    }

    private void DrawSortableFilterCapsule(
        int index,
        int totalCount,
        string label,
        bool active,
        Action onClick,
        string tooltip,
        string idSuffix,
        string dragType,
        Action<int, int> onMove,
        Action onReset)
    {
        using (UiTheme.PushPillButton(active ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button(label + "##wfilter_" + idSuffix, new Vector2(0f, 0f))) onClick();
        }
        if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(tooltip)) ImGui.SetTooltip(tooltip);

        if (ImGui.BeginDragDropSource(ImGuiDragDropFlags.SourceAllowNullId))
        {
            _dragSubFilterIndex = index;
            ImGui.SetDragDropPayload(dragType, new byte[] { 1 }, 0);
            ImGui.TextUnformatted(label);
            ImGui.EndDragDropSource();
        }
        if (ImGui.BeginDragDropTarget())
        {
            var payload = ImGui.AcceptDragDropPayload(dragType);
            if (!payload.IsNull && _dragSubFilterIndex >= 0 && _dragSubFilterIndex < totalCount && _dragSubFilterIndex != index)
                onMove(_dragSubFilterIndex, index);
            ImGui.EndDragDropTarget();
        }

        if (ImGui.BeginPopupContextItem("##subFilterOrder_" + idSuffix))
        {
            try
            {
                if (ImGui.MenuItem("⏮ 移到最前##subFirst_" + idSuffix, string.Empty, false, index > 0)) onMove(index, 0);
                if (ImGui.MenuItem("← 左移一格##subLeft_" + idSuffix, string.Empty, false, index > 0)) onMove(index, index - 1);
                if (ImGui.MenuItem("→ 右移一格##subRight_" + idSuffix, string.Empty, false, index < totalCount - 1)) onMove(index, index + 1);
                if (ImGui.MenuItem("恢复默认顺序##subReset_" + idSuffix)) onReset();
            }
            finally
            {
                ImGui.EndPopup();
            }
        }

        ImGui.SameLine(0f, 5f);
    }

    // ===================== 搜索框 =====================
    private string GetWardrobeSortLabel() => _config.WardrobeSortMode switch
    {
        1 => "排序：最新 ▾",
        2 => "排序：名称 ▾",
        _ => "排序：默认 ▾",
    };

    private void DrawWardrobeSearchRow()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        bool isModGallery = _wardrobeCategory != "我的搭配" && _wardrobeCategory != "角色卡";
        bool showSort = _wardrobeCategory != "角色卡";
        const string compatLabel = "兼容当前体型##WardrobeBodyCompat";
        float itemSpacing = ImGui.GetStyle().ItemSpacing.X;
        float framePadX = ImGui.GetStyle().FramePadding.X;
        float framePadY = ImGui.GetStyle().FramePadding.Y;
        string sortLabel = GetWardrobeSortLabel();
        float sortPadX = _config.WardrobeCompactSidebar ? 5f : framePadX;
        float sortBtnW = ImGui.CalcTextSize(sortLabel).X + sortPadX * 2f;
        float clearBtnW = _wardrobeSearch.Length > 0 ? ImGui.CalcTextSize("清除").X + framePadX * 2f : 0f;
        float compatW = isModGallery ? ImGui.CalcTextSize("兼容当前体型").X + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X : 0f;
        // 同一行里跟在别的控件后面的按钮，需要额外占一个 ItemSpacing。
        float clearReserveW = clearBtnW > 0f ? clearBtnW + itemSpacing : 0f;
        float sortReserveW = showSort ? sortBtnW + itemSpacing : 0f;
        float compatReserveW = compatW > 0f ? compatW + itemSpacing : 0f;

        // 搜索框与排序开关始终留在第一行；竖版空间不够时优先把「兼容当前体型」折行，
        // 仍不够再让清除依次折到下一行并紧凑并排，避免按钮挤出侧栏。
        float minSearchW = MathF.Min(70f, MathF.Max(1f, availW - sortReserveW));
        float rowReservedW = sortReserveW;
        bool wrapClear = clearReserveW > 0f && availW < minSearchW + rowReservedW + clearReserveW;
        if (clearReserveW > 0f && !wrapClear) rowReservedW += clearReserveW;
        bool wrapCompat = compatReserveW > 0f && availW < minSearchW + rowReservedW + compatReserveW;
        if (compatReserveW > 0f && !wrapCompat) rowReservedW += compatReserveW;

        float desiredSearchW = MathF.Min(availW, _config.WardrobeCompactSidebar ? availW : 340f);
        float searchW = MathF.Min(desiredSearchW, MathF.Max(minSearchW, availW - rowReservedW));

        void DrawSearchClear()
        {
            using (UiTheme.PushPillButton(ButtonKind.Chip))
            {
                if (ImGui.Button("清除##WardrobeSearchClear")) _wardrobeSearch = string.Empty;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("清除搜索关键词");
        }

        void DrawCompatCheckbox()
        {
            bool compatChecked = _wardrobeBodyCompatOnly || string.Equals(_wardrobeBodyFilter, "compat", StringComparison.Ordinal);
            if (ImGui.Checkbox(compatLabel, ref compatChecked))
            {
                _wardrobeBodyCompatOnly = compatChecked;
                _wardrobeBodyFilter = compatChecked ? "compat" : string.Empty;
            }
            if (ImGui.IsItemHovered())
            {
                string tip = "自动检测你当前启用的底模，只显示同底座兼容或通用/多体型的 Mod（比如 Bibo+/YAB/Lavabod/Eve 同系放行），避免混搭出现接缝裂缝。";
                if (_wardrobeBodyCompatOnly)
                {
                    string activeFamily = _wardrobe.GetCurrentActiveBodyFamily();
                    tip += string.Equals(activeFamily, "Unknown", StringComparison.OrdinalIgnoreCase)
                        ? "\n当前未检测到特定底模，暂不过滤。"
                        : "\n当前底模家族：" + activeFamily;
                }
                ImGui.SetTooltip(tip);
            }
        }

        ImGui.SetNextItemWidth(searchW);
        string hint = _wardrobeCategory == "我的搭配" ? "搜索套装名称 / 备注 / 绑定职业..."
            : _wardrobeCategory == "角色卡" ? "搜索角色卡名称 / 备注 / 种族..."
            : "搜索 Mod 名称 / 文件夹 / 备注 / 职业...";
        ImGui.InputTextWithHint("##WardrobeSearch", hint, ref _wardrobeSearch, 80);
        if (_wardrobeSearch.Length > 0 && !wrapClear)
        {
            ImGui.SameLine();
            DrawSearchClear();
        }
        if (showSort)
        {
            ImGui.SameLine();
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(sortPadX, framePadY));
            using (UiTheme.PushPillButton(ButtonKind.Chip))
            {
                if (ImGui.Button(sortLabel + "##WardrobeSortBtn", new Vector2(sortBtnW, 0f))) ImGui.OpenPopup("WardrobeSortPopup");
            }
            ImGui.PopStyleVar();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("卡片排序：置顶始终最前；其余可按默认（收藏优先）、最近更新或名称排序。");
            if (ImGui.BeginPopup("WardrobeSortPopup"))
            {
                try
                {
                    if (ImGui.MenuItem("默认（置顶 / 收藏优先）##WardrobeSortDefault", string.Empty, _config.WardrobeSortMode == 0))
                    {
                        _config.WardrobeSortMode = 0;
                        _saveConfig();
                        ImGui.CloseCurrentPopup();
                    }
                    if (ImGui.MenuItem("最近更新（新→旧）##WardrobeSortRecent", string.Empty, _config.WardrobeSortMode == 1))
                    {
                        _config.WardrobeSortMode = 1;
                        _saveConfig();
                        ImGui.CloseCurrentPopup();
                    }
                    if (ImGui.MenuItem("名称 A-Z##WardrobeSortName", string.Empty, _config.WardrobeSortMode == 2))
                    {
                        _config.WardrobeSortMode = 2;
                        _saveConfig();
                        ImGui.CloseCurrentPopup();
                    }
                }
                finally
                {
                    ImGui.EndPopup();
                }
            }
        }
        if (isModGallery && !wrapCompat)
        {
            ImGui.SameLine();
            DrawCompatCheckbox();
        }

        if (wrapClear || wrapCompat)
        {
            ImGui.NewLine();
            float usedW = 0f;
            void PlaceWrapped(float controlW)
            {
                if (usedW <= 0f)
                {
                    usedW = controlW;
                }
                else if (usedW + itemSpacing + controlW <= availW + 0.5f)
                {
                    ImGui.SameLine();
                    usedW += itemSpacing + controlW;
                }
                else
                {
                    ImGui.NewLine();
                    usedW = controlW;
                }
            }
            if (wrapClear)
            {
                PlaceWrapped(clearBtnW);
                DrawSearchClear();
            }
            if (isModGallery && wrapCompat)
            {
                PlaceWrapped(compatW);
                DrawCompatCheckbox();
            }
        }
    }

    private bool ModMatchesSearch(ModEntry mod)
    {
        var q = (_wardrobeSearch ?? string.Empty).Trim();
        if (q.Length == 0) return true;
        if (ContainsIgnore(mod.DisplayName, q)) return true;
        if (ContainsIgnore(mod.DirectoryName, q)) return true;
        if (ContainsIgnore(GetModNote(_config, mod), q)) return true;
        if (_indexService.Jobs != null)
        {
            foreach (var j in mod.WeaponJobIds ?? new List<uint>())
            {
                if (ContainsIgnore(_indexService.Jobs.GetJobName(j), q) || ContainsIgnore(_indexService.Jobs.GetAbbreviation(j), q) || ContainsIgnore(RoleGroupCn(_indexService.Jobs.GetRoleGroup(j)), q)) return true;
            }
            foreach (var kv in _config.JobWeaponBindings ?? new Dictionary<uint, string>())
            {
                if (!string.Equals(kv.Value, mod.DirectoryName, StringComparison.OrdinalIgnoreCase)) continue;
                if (ContainsIgnore(_indexService.Jobs.GetJobName(kv.Key), q) || ContainsIgnore(_indexService.Jobs.GetAbbreviation(kv.Key), q)) return true;
            }
        }
        foreach (var c in mod.Categories ?? new List<string>()) if (ContainsIgnore(c, q)) return true;
        foreach (var t in GetCustomTags(mod.DirectoryName)) if (ContainsIgnore(t, q)) return true;
        return false;
    }

    private bool PresetMatchesSearch(ModPreset p)
    {
        var q = (_wardrobeSearch ?? string.Empty).Trim();
        if (q.Length == 0) return true;
        if (ContainsIgnore(p.Name, q) || ContainsIgnore(p.Note, q)) return true;
        if (_indexService.Jobs != null)
        {
            foreach (var g in p.BoundRoleGroups ?? new List<string>())
                if (ContainsIgnore(RoleGroupCn(g), q) || ContainsIgnore(g, q)) return true;
            foreach (var j in p.BoundJobIds ?? new List<uint>())
                if (ContainsIgnore(_indexService.Jobs.GetJobName(j), q) || ContainsIgnore(_indexService.Jobs.GetAbbreviation(j), q)) return true;
        }
        return false;
    }

    private bool CharacterCardMatchesSearch(CharacterCard c)
    {
        var q = (_wardrobeSearch ?? string.Empty).Trim();
        if (q.Length == 0) return true;
        return ContainsIgnore(c.Name, q) || ContainsIgnore(c.Note, q) || ContainsIgnore(c.RaceDisplayName, q) || ContainsIgnore(c.RaceCode, q);
    }

    private static bool ContainsIgnore(string? text, string q)
        => !string.IsNullOrEmpty(text) && text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;

}
