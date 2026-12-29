using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;
using ModAtlas.Services;

namespace ModAtlas.UI;

/// <summary>
/// Mixwell 3.0 极简中文衣橱主窗口（调度层）：
/// 融合 POV+ Enhanced / AeroFlight 的一体化无红条顶栏、侧栏高亮竖条与分组弹窗卡片，
/// 底层视觉常量与 ImDrawList 精绘完全解耦在 Theme.cs 与 ModCardWidget.cs。
/// </summary>
public sealed partial class MinimalWardrobeWindow
{
    private void DrawPrimarySidebarPane(IReadOnlyList<ModEntry> allEntries, float width, float height)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSidebarBg);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Theme.Scale(4f, 4f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.Scale(6f, 6f));
        ImGui.BeginChild("##PrimarySidebar", new Vector2(width, height), false);

        var included = _v3.State.WardrobeIncludedDirs;
        var hidden = _v3.State.HiddenModDirs;
        var archived = _v3.State.ArchivedModDirs;
        var activeMods = allEntries.Where(m => included.Contains(m.DirectoryName) && !hidden.Contains(m.DirectoryName) && !archived.Contains(m.DirectoryName)).ToList();

        float itemW = Math.Max(Theme.Scale(60f), ImGui.GetContentRegionAvail().X);
        bool onRight = _v3.State.SidebarOnRight;

        foreach (var (key, label, _, _) in PrimarySlots)
        {
            bool active = _activeCustomCategoryId == null && _activePrimary == key;
            int count = key == "all" ? activeMods.Count : activeMods.Count(m => MatchesPrimarySlot(m, key));
            if (key != "all" && count == 0) continue;
            if (ModCardWidget.DrawCategoryTab($"p_{key}", label, active, itemW, isSecondary: false, icon: null, badgeCount: 0, accentOnRight: onRight))
            {
                _activePrimary = key;
                _activeCustomCategoryId = null;
                _activeSubCategory = "全部";
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var customCats = _v3.State.CustomCategories.Where(c => !c.IsDeleted).ToList();
        foreach (var cat in customCats)
        {
            bool active = _activeCustomCategoryId == cat.Id;
            if (ModCardWidget.DrawCategoryTab($"c_{cat.Id}", cat.Name, active, itemW, isSecondary: false, icon: null, badgeCount: 0, accentOnRight: onRight))
            {
                _activeCustomCategoryId = cat.Id;
                _activeSubCategory = "全部";
            }
            if (ModCardWidget.TryAcceptDropOnLastItem(DragPayloadModCard, out var droppedModDir)
                && !string.IsNullOrWhiteSpace(droppedModDir))
            {
                _v3.SetModInCustomCategory(cat.Id, droppedModDir, true);
                ShowToast($"已加入分类「{cat.Name}」", true);
            }
            if (ImGui.BeginPopupContextItem($"##cat_ctx_{cat.Id}"))
            {
                if (ImGui.MenuItem("重命名")) { _renameCatId = cat.Id; _renameCatName = cat.Name; _openRenameCatModal = true; }
                if (ImGui.MenuItem("上移")) _v3.MoveCategory(cat.Id, -1);
                if (ImGui.MenuItem("下移")) _v3.MoveCategory(cat.Id, 1);
                if (ImGui.MenuItem("删除分类"))
                {
                    _v3.DeleteCategory(cat.Id);
                    if (_activeCustomCategoryId == cat.Id) _activeCustomCategoryId = null;
                    ShowToast($"已删除分类「{cat.Name}」（Mod 保留）", true);
                }
                ImGui.EndPopup();
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        bool archiveActive = string.Equals(_activePrimary, "archive", StringComparison.OrdinalIgnoreCase);
        if (ModCardWidget.DrawCategoryTab("p_archive", "收纳", archiveActive, itemW, isSecondary: false, icon: null, accentOnRight: onRight))
        {
            _activePrimary = "archive";
            _activeCustomCategoryId = null;
            _activeSubCategory = "全部";
        }

        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColCyan);
        if (ImGui.Selectable("+ 新建分类", false, ImGuiSelectableFlags.None, new Vector2(itemW, Theme.Scale(24f))))
        {
            _newCatName = string.Empty;
            _openNewCatModal = true;
        }
        ImGui.PopStyleColor();

        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(1);
    }

    private void DrawSubCategoryPane(float width, float height)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSubSidebarBg);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Theme.Scale(4f, 4f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.Scale(6f, 6f));
        ImGui.BeginChild("##SubSidebar", new Vector2(width, height), false);

        float itemW = Math.Max(Theme.Scale(52f), ImGui.GetContentRegionAvail().X);
        bool onRight = _v3.State.SidebarOnRight;

        var list = new List<string> { "全部" };
        if (BuiltInSubCategories.TryGetValue(_activePrimary, out var builtIns))
            list.AddRange(builtIns.Select(b => b.Name));

        foreach (var customSub in _v3.State.SubcategoryOverrides.Values
            .Where(v => !string.IsNullOrWhiteSpace(v) && !list.Contains(v))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            list.Add(customSub);
        }

        foreach (var sub in list)
        {
            bool active = string.Equals(_activeSubCategory, sub, StringComparison.OrdinalIgnoreCase);
            if (ModCardWidget.DrawCategoryTab($"s_{sub}", sub, active, itemW, isSecondary: true, accentOnRight: onRight))
                _activeSubCategory = sub;
        }

        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColMuted);
        if (ImGui.Selectable("+ 添加", false, ImGuiSelectableFlags.None, new Vector2(itemW, Theme.Scale(22f))))
        {
            _newSubCatName = string.Empty;
            _openNewSubCatModal = true;
        }
        ImGui.PopStyleColor();

        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(1);
    }

    private void DrawCardGridPane(IReadOnlyList<ModEntry> allEntries, float width, float height, bool isCompactWidth)
    {
        ImGui.BeginChild("##CardGrid", new Vector2(width, height), false);

        if (_v3.State.WardrobeIncludedDirs.Count == 0 && _v3.State.Bundles.Count == 0)
        {
            var avail = ImGui.GetContentRegionAvail();
            ImGui.SetCursorPosY(avail.Y * 0.34f);
            CenterText("衣橱目前是空的", Theme.ColText);
            ImGui.Spacing();
            CenterText(isCompactWidth ? "点下方按钮从 Penumbra 挑选衣服" : "你可以点击下方按钮或顶栏「+ 收录」，从 Penumbra 挑选想穿的衣服", Theme.ColMuted);
            ImGui.Spacing();
            ImGui.Spacing();
            float btnW = Math.Min(avail.X - Theme.Scale(20f), Theme.Scale(204f));
            ImGui.SetCursorPosX((avail.X - btnW) * 0.5f);
            ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColCyan);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.ColCyan);
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColDarkText);
            if (ImGui.Button("+ 从 Penumbra 收录", new Vector2(btnW, Theme.Scale(38f)))) _openImportModal = true;
            ImGui.PopStyleColor(3);
            ImGui.EndChild();
            return;
        }

        var currentRace = GetCurrentRaceCode();
        bool isHeadOrHair = _activeCustomCategoryId == null && (_activePrimary == "head" || _activePrimary == "hair");
        if (isHeadOrHair)
        {
            var previewLabel = _hairRaceFilter switch
            {
                "__ALL__" => "种族：全部",
                "__CURRENT__" => string.IsNullOrWhiteSpace(currentRace) ? "种族：当前" : $"种族：当前（{RaceCatalog.GetRaceDisplayName(currentRace)}）",
                _ => $"种族：{RaceCatalog.GetRaceDisplayName(_hairRaceFilter)}",
            };
            ImGui.SetNextItemWidth(Theme.Scale(210f));
            if (ImGui.BeginCombo("##HairRaceFilter", previewLabel))
            {
                if (ImGui.Selectable(string.IsNullOrWhiteSpace(currentRace) ? "当前种族" : $"当前种族（{RaceCatalog.GetRaceDisplayName(currentRace)}）", _hairRaceFilter == "__CURRENT__")) _hairRaceFilter = "__CURRENT__";
                if (ImGui.Selectable("全部种族", _hairRaceFilter == "__ALL__")) _hairRaceFilter = "__ALL__";
                ImGui.Separator();
                var raceCodes = allEntries.Where(m => MatchesPrimarySlot(m, _activePrimary))
                    .SelectMany(m => m.HairIdsByRace?.Keys ?? Enumerable.Empty<string>())
                    .Select(RaceCatalog.NormalizeRaceCode).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(c => RaceCatalog.GetRaceDisplayName(c), StringComparer.OrdinalIgnoreCase);
                foreach (var code in raceCodes)
                    if (ImGui.Selectable(RaceCatalog.GetRaceDisplayName(code), string.Equals(_hairRaceFilter, code, StringComparison.OrdinalIgnoreCase))) _hairRaceFilter = code;
                ImGui.EndCombo();
            }
            ImGui.Spacing();
        }

        var scope = PrimarySlots.FirstOrDefault(p => p.Key == _activePrimary).Scope;
        var cards = BuildVisibleEntries(allEntries, scope, currentRace, isHeadOrHair);

        if (cards.Count == 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(Theme.ColMuted, "当前筛选条件下没有衣服。");
            ImGui.EndChild();
            return;
        }

        int cols = isCompactWidth ? Math.Clamp(_gridColumns, 1, 2) : Math.Clamp(_gridColumns, 1, 4);
        float gap = Theme.Scale(isCompactWidth ? 10f : Theme.CardGap);
        float cardW = Theme.Snap(Math.Max(Theme.Scale(96f), (ImGui.GetContentRegionAvail().X - gap * (cols - 1) - Theme.Scale(6f)) / cols));
        float cardH = Theme.Snap(cardW * Theme.CardAspectRatio);

        int rows = (cards.Count + cols - 1) / cols;
        var lockedBody = _wardrobe.IsSlotLocked(EquipSlot.Body) ? _wardrobe.GetActiveModForSlot(EquipSlot.Body) : null;
        var lockedLegs = _wardrobe.IsSlotLocked(EquipSlot.Legs) ? _wardrobe.GetActiveModForSlot(EquipSlot.Legs) : null;
        IReadOnlyList<string>? visibleOrder = _sortMode == 2 ? cards.Select(c => c.DirectoryName).ToList() : null;
        var clipper = new ImGuiListClipper();
        clipper.Begin(rows, cardH + gap);
        while (clipper.Step())
        {
            for (int r = (int)clipper.DisplayStart; r < clipper.DisplayEnd; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    int idx = r * cols + c;
                    if (idx >= cards.Count) break;
                    if (c > 0) ImGui.SameLine(0, gap);
                    string? familyWarning = lockedBody != null || lockedLegs != null
                        ? WardrobeSlotService.GetCrossBodyFamilyWarning(cards[idx], lockedBody, lockedLegs, scope)
                        : null;
                    DrawModCardItem(cards[idx], scope, currentRace, isHeadOrHair, cardW, cardH, visibleOrder, familyWarning);
                }
            }
        }
        clipper.End();

        DrawOptionsPopoverIfOpen(currentRace);
        ImGui.EndChild();
    }

    private void DrawModCardItem(ModEntry mod, WardrobeApplyScope scope, string? currentRace, bool isHeadOrHair, float cardW, float cardH, IReadOnlyList<string>? visibleOrder, string? familyWarning)
    {
        bool isWorn = _wardrobe.ActiveTemporaryMods.Values.Contains(mod.DirectoryName, StringComparer.OrdinalIgnoreCase);
        bool isPicked = _batchSelected.Contains(mod.DirectoryName);
        bool raceIncompatible = isHeadOrHair && !string.IsNullOrWhiteSpace(currentRace) && !_wardrobe.IsModCompatibleWithRace(mod, scope, currentRace);
        bool isMultiSlot = mod.VanillaItems != null && mod.VanillaItems.Select(i => i.EquipSlotCategory).Distinct().Count() >= 2;
        bool hasOptions = mod.OptionGroups != null && mod.OptionGroups.Count > 0;

        var previewPaths = _previewCache.GetPreviewPaths(mod.DirectoryName);
        if (previewPaths.Count == 0 && mod.DiscoveredEmbeddedImages.Count > 0)
            _previewCache.EnsureEmbeddedThumbnailsAsync(mod.DirectoryName, mod.DiscoveredEmbeddedImages);

        var coverTex = previewPaths.Count > 0 ? _coverCache.TryGetTexture(previewPaths[0]) : null;

        ImGui.PushID(mod.DirectoryName);
        ImGui.BeginGroup();
        var cardMin = ImGui.GetCursorScreenPos();
        bool dimForRaceHint = isHeadOrHair && _hairRaceFilter != "__CURRENT__" && !string.IsNullOrWhiteSpace(currentRace) && raceIncompatible;
        if (dimForRaceHint) ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.58f);
        var interaction = ModCardWidget.DrawModCard(new ModCardViewModel
        {
            Id = mod.DirectoryName,
            Title = mod.DisplayName,
            PlaceholderSubtext = mod.Author,
            CoverTexture = coverTex,
            IsWorn = isWorn,
            IsFavorite = _config.FavoriteModDirs.Contains(mod.DirectoryName),
            IsSelected = isPicked,
            IsMultiSlotSet = isMultiSlot,
            HasOptions = hasOptions,
            IsOptionsOpen = string.Equals(_optionsModDir, mod.DirectoryName, StringComparison.OrdinalIgnoreCase),
            IsRaceIncompatible = raceIncompatible,
            DragPayloadType = DragPayloadModCard,
            DragPayloadData = mod.DirectoryName,
            EnableDropTarget = _sortMode == 2,
        }, cardW, cardH);
        if (dimForRaceHint) ImGui.PopStyleVar();
        var afterCardPos = ImGui.GetCursorScreenPos();
        if (!string.IsNullOrWhiteSpace(familyWarning))
        {
            var draw = ImGui.GetWindowDrawList();
            draw.AddCircleFilled(new Vector2(cardMin.X + cardW - Theme.Scale(9f), cardMin.Y + Theme.Scale(9f)), Theme.Scale(3f), Theme.HexToU32(Theme.HexGold, 0xDD));
            if (interaction.Hovered)
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(familyWarning);
                ImGui.EndTooltip();
            }
        }

        bool hoverActionConsumed = DrawCardHoverActions(
            mod.DirectoryName, cardMin, cardW, cardH, interaction.Hovered, previewPaths.Count > 0, afterCardPos,
            out bool capClick, out bool prevClick, out bool moreClick);
        if (capClick)
        {
            foreach (var p in previewPaths) _coverCache.Invalidate(p);
            _lastCaptureModDir = mod.DirectoryName;
            bool ok = _autoCapture.StartSingleCapture(mod, out var fb, scope, alreadyWearing: isWorn);
            ShowToast(ok ? "已启动单拍封面" : fb);
        }
        else if (prevClick && previewPaths.Count > 0)
        {
            OpenHighResPreview(previewPaths, mod.DirectoryName);
        }
        else if (moreClick)
        {
            ImGui.OpenPopup("##CardCtx");
        }

        if (!string.IsNullOrWhiteSpace(interaction.DroppedPayloadData) && _sortMode == 2 && visibleOrder != null)
        {
            if (_v3.ReorderCustomSortOrder(interaction.DroppedPayloadData, mod.DirectoryName, visibleOrder))
                ShowToast("已调整自定义排序", true);
        }

        if (hoverActionConsumed)
        {
            // 已由悬停快捷按钮处理，不触发卡片左键穿戴
        }
        else if (interaction.GearClicked)
        {
            _optionsModDir = mod.DirectoryName;
            ImGui.OpenPopup("##OptionsPopover");
        }
        else if (interaction.CardClicked)
        {
            if (_batchMode || ImGui.IsKeyDown(ImGuiKey.ModCtrl))
            {
                _batchMode = true;
                if (!_batchSelected.Add(mod.DirectoryName)) _batchSelected.Remove(mod.DirectoryName);
            }
            else if (raceIncompatible)
            {
                ShowToast("当前种族不适配该物品，已拦截穿戴");
            }
            else
            {
                var applyScope = _activeCustomCategoryId != null ? WardrobeApplyScope.OutfitSet : scope;
                if (_wardrobe.ApplyModInScope(mod, applyScope, currentRace, out var fb, out var warn))
                {
                    if (isHeadOrHair && _activePrimary == "hair") _wardrobe.MarkActiveCharacterTweaked();
                    ShowToast(string.IsNullOrWhiteSpace(warn) ? fb : $"{fb}（{warn}）", false, 4);
                }
                else
                    ShowToast(fb, false, 4);
            }
        }

        ImGui.EndGroup();
        ImGui.OpenPopupOnItemClick("##CardCtx", ImGuiPopupFlags.MouseButtonRight);
        if (ImGui.BeginPopup("##CardCtx"))
        {
            if (ImGui.MenuItem("一键抓拍当前画面为封面"))
            {
                foreach (var p in previewPaths) _coverCache.Invalidate(p);
                _lastCaptureModDir = mod.DirectoryName;
                bool ok = _autoCapture.StartSingleCapture(mod, out var fb, scope, alreadyWearing: isWorn);
                ShowToast(ok ? "已启动单拍封面" : fb);
            }
            bool isFav = _config.FavoriteModDirs.Contains(mod.DirectoryName);
            if (ImGui.MenuItem(isFav ? "取消收藏" : "加入收藏"))
            {
                if (isFav) _config.FavoriteModDirs.Remove(mod.DirectoryName);
                else _config.FavoriteModDirs.Add(mod.DirectoryName);
                _saveConfig();
            }
            bool isPin = _config.PinnedModDirs.Contains(mod.DirectoryName, StringComparer.OrdinalIgnoreCase);
            if (ImGui.MenuItem(isPin ? "取消置顶" : "置顶显示"))
            {
                if (isPin) _config.PinnedModDirs.RemoveAll(d => string.Equals(d, mod.DirectoryName, StringComparison.OrdinalIgnoreCase));
                else _config.PinnedModDirs.Insert(0, mod.DirectoryName);
                _saveConfig();
            }
            if (_v3.State.CustomCategories.Any(c => !c.IsDeleted) && ImGui.BeginMenu("自定义分类"))
            {
                foreach (var cat in _v3.State.CustomCategories.Where(c => !c.IsDeleted))
                {
                    bool inCat = cat.ModDirs.Contains(mod.DirectoryName);
                    if (ImGui.MenuItem(cat.Name, string.Empty, inCat))
                        _v3.SetModInCustomCategory(cat.Id, mod.DirectoryName, !inCat);
                }
                ImGui.EndMenu();
            }
            if (BuiltInSubCategories.TryGetValue(_activePrimary, out var subDefs) && ImGui.BeginMenu("修改二级分类"))
            {
                foreach (var (subName, _) in subDefs)
                {
                    if (ImGui.MenuItem(subName))
                    {
                        _v3.SetSubcategory(mod.DirectoryName, subName);
                        ShowToast($"已归入「{subName}」", true);
                    }
                }
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("所属分类"))
            {
                foreach (var (sKey, sLabel, _, _) in PrimarySlots.Skip(1))
                {
                    bool visible = MatchesPrimarySlot(mod, sKey);
                    if (ImGui.Checkbox(sLabel, ref visible))
                        _v3.SetSlotVisibility(mod.DirectoryName, sKey, visible);
                }
                ImGui.EndMenu();
            }
            else if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("控制该 Mod 出现在衣橱的哪些分类页（不修改原文件）");
            }
            ImGui.Separator();
            if (ImGui.MenuItem("移出衣橱（不删文件）"))
            {
                _v3.SetIncluded(mod.DirectoryName, false);
                ShowToast($"已将「{mod.DisplayName}」移出衣橱", true);
            }
            if (_v3.IsArchived(mod.DirectoryName))
            {
                if (ImGui.MenuItem("移回衣橱")) { _v3.SetArchived(mod.DirectoryName, false); ShowToast($"已将「{mod.DisplayName}」移回衣橱", true); }
            }
            else if (ImGui.MenuItem("移入收纳"))
            {
                _v3.SetArchived(mod.DirectoryName, true);
                ShowToast($"已将「{mod.DisplayName}」移入收纳", true);
            }
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private List<ModEntry> BuildVisibleEntries(IReadOnlyList<ModEntry> all, WardrobeApplyScope scope, string? currentRace, bool isHeadOrHair)
    {
        var included = _v3.State.WardrobeIncludedDirs;
        var hidden = _v3.State.HiddenModDirs;
        var archived = _v3.State.ArchivedModDirs;

        var customCat = _activeCustomCategoryId != null
            ? _v3.State.CustomCategories.FirstOrDefault(c => c.Id == _activeCustomCategoryId && !c.IsDeleted)
            : null;

        IEnumerable<ModEntry> q = all.Where(m => included.Contains(m.DirectoryName) && !hidden.Contains(m.DirectoryName)
            && (string.Equals(_activePrimary, "archive", StringComparison.OrdinalIgnoreCase) ? archived.Contains(m.DirectoryName) : !archived.Contains(m.DirectoryName)));

        if (customCat != null)
        {
            q = q.Where(m => customCat.ModDirs.Contains(m.DirectoryName));
        }
        else if (_activePrimary != "all" && _activePrimary != "archive")
        {
            q = q.Where(m => MatchesPrimarySlot(m, _activePrimary));
            if (_activeSubCategory != "全部")
                q = q.Where(m => string.Equals(ResolveModSubCategory(m, _activePrimary), _activeSubCategory, StringComparison.OrdinalIgnoreCase));
        }

        if (_favoritesOnly)
            q = q.Where(m => _config.FavoriteModDirs.Contains(m.DirectoryName));

        if (!string.IsNullOrWhiteSpace(_search))
        {
            var term = _search.Trim();
            q = q.Where(m => m.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || m.Author.Contains(term, StringComparison.OrdinalIgnoreCase)
                || m.DirectoryName.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        if (isHeadOrHair)
        {
            if (_hairRaceFilter == "__CURRENT__" && !string.IsNullOrWhiteSpace(currentRace))
                q = q.Where(m => _wardrobe.IsModCompatibleWithRace(m, scope, currentRace));
            else if (_hairRaceFilter != "__ALL__")
                q = q.Where(m => _wardrobe.IsModCompatibleWithRace(m, scope, _hairRaceFilter));
        }

        var pinned = _config.PinnedModDirs;
        var customOrder = _v3.State.CustomSortOrder;

        return _sortMode switch
        {
            1 => q.OrderBy(m => pinned.Contains(m.DirectoryName, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
                  .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            2 => q.OrderBy(m => pinned.Contains(m.DirectoryName, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
                  .ThenBy(m =>
                  {
                      int i = customOrder.FindIndex(d => string.Equals(d, m.DirectoryName, StringComparison.OrdinalIgnoreCase));
                      return i < 0 ? int.MaxValue : i;
                  })
                  .ThenByDescending(m => m.LastWriteTimeUtc).ToList(),
            _ => q.OrderBy(m => pinned.Contains(m.DirectoryName, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
                  .ThenByDescending(m => m.LastWriteTimeUtc).ToList(),
        };
    }

    private bool MatchesPrimarySlot(ModEntry mod, string primaryKey)
    {
        return ModIndexService.IsVisibleInSlot(mod, primaryKey, _v3.State.SlotVisibilityOverrides);
    }

    private string ResolveModSubCategory(ModEntry mod, string primaryKey)
    {
        if (_v3.State.SubcategoryOverrides.TryGetValue(mod.DirectoryName, out var ov) && !string.IsNullOrWhiteSpace(ov))
            return ov;
        if (!BuiltInSubCategories.TryGetValue(primaryKey, out var rules)) return "其他";
        var text = $"{mod.DisplayName} {mod.DirectoryName} {mod.Description}";
        foreach (var (name, keywords) in rules)
        {
            if (keywords.Length > 0 && keywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase)))
                return name;
        }
        return "其他";
    }

    private void DrawOptionsPopoverIfOpen(string? currentRace)
    {
        if (string.IsNullOrWhiteSpace(_optionsModDir)) return;
        ImGui.SetNextWindowSizeConstraints(Theme.Scale(280f, 120f), Theme.Scale(420f, 480f));
        if (!ImGui.BeginPopup("##OptionsPopover"))
        {
            _optionsModDir = null;
            return;
        }

        var mod = _index.GetAllEntriesSnapshot().FirstOrDefault(m => string.Equals(m.DirectoryName, _optionsModDir, StringComparison.OrdinalIgnoreCase));
        if (mod == null) { ImGui.CloseCurrentPopup(); ImGui.EndPopup(); _optionsModDir = null; return; }

        ImGui.TextColored(Theme.ColText, mod.DisplayName);
        ImGui.SameLine(0, Theme.Scale(Theme.Space16));
        if (ImGui.SmallButton("恢复默认"))
        {
            _v3.Mutate(s => s.ModSavedOptions.Remove(mod.DirectoryName));
            ShowToast("已恢复该 Mod 记忆选项为默认", true);
        }
        ImGui.Separator();

        foreach (var grp in mod.OptionGroups)
        {
            if (grp.Options == null || grp.Options.Count == 0) continue;
            string currentVal = grp.Options[0];
            if (_v3.State.ModSavedOptions.TryGetValue(mod.DirectoryName, out var savedMap)
                && savedMap.TryGetValue(grp.GroupName, out var savedOpts)
                && savedOpts.Count > 0)
            {
                currentVal = savedOpts[0];
            }

            ImGui.SetNextItemWidth(Theme.Scale(210f));
            if (ImGui.BeginCombo($"{grp.GroupName}##opt_{grp.GroupName}", currentVal))
            {
                foreach (var opt in grp.Options)
                {
                    if (ImGui.Selectable(opt, string.Equals(opt, currentVal, StringComparison.OrdinalIgnoreCase)))
                    {
                        _v3.Mutate(s =>
                        {
                            if (!s.ModSavedOptions.TryGetValue(mod.DirectoryName, out var map))
                                s.ModSavedOptions[mod.DirectoryName] = map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                            map[grp.GroupName] = new List<string> { opt };
                        });
                        _wardrobe.UpdateActiveTemporarySubOption(mod, grp.GroupName, opt, currentRace, out var fb);
                        ShowToast(fb, false, 3);
                    }
                }
                ImGui.EndCombo();
            }
        }
        ImGui.EndPopup();
    }

}
