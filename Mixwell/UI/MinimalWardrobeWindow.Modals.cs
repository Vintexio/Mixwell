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
    private void DrawModals()
    {
        DrawImportModal();
        DrawSettingsModal();
        DrawGlamourerImportModal();
        DrawGlamourerOutfitImportModal();
        DrawSimplePopups();
        DrawSlotDrawerPopups();
        DrawHighResPreviewModal();
    }

    private void DrawSlotDrawerPopups()
    {
        if (!string.IsNullOrWhiteSpace(_pendingSlotDrawerPopupKey))
        {
            ImGui.OpenPopup($"##SlotDrawer_{_pendingSlotDrawerPopupKey}");
            _pendingSlotDrawerPopupKey = null;
        }
        string key = _drawerSlot is EquipSlot.Ears or EquipSlot.Neck or EquipSlot.Wrists or EquipSlot.RFinger or EquipSlot.LFinger ? "Accessories" : _drawerSlot.ToString();
        string popupId = $"##SlotDrawer_{key}";
        ImGui.SetNextWindowSizeConstraints(new Vector2(Theme.Scale(336f), 0f), new Vector2(Theme.Scale(420f), Theme.Scale(480f)));
        if (!ImGui.BeginPopup(popupId)) return;
        if (key == "Accessories")
        {
            var tabs = new[] { (EquipSlot.Ears, "耳"), (EquipSlot.Neck, "颈"), (EquipSlot.Wrists, "腕"), (EquipSlot.RFinger, "右戒"), (EquipSlot.LFinger, "左戒") };
            foreach (var (slot, label) in tabs)
            {
                bool activeTab = _drawerSlot == slot;
                if (activeTab) ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColGold);
                if (activeTab) ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColDarkText);
                if (ImGui.SmallButton($"{label}##drawer_tab_{slot}"))
                {
                    _drawerSlot = slot;
                    _drawerVariantsOpen = false;
                    _drawerSearch = string.Empty;
                }
                if (activeTab) ImGui.PopStyleColor(2);
                ImGui.SameLine(0, Theme.Scale(3f));
            }
            ImGui.NewLine();
        }
        DrawSlotDrawerActionRow(_drawerSlot);
        ImGui.Separator();
        DrawFavoritePieceGrid(_drawerSlot);
        ImGui.EndPopup();
    }

    private void DrawSlotDrawerActionRow(EquipSlot slot)
    {
        bool locked = _wardrobe.IsSlotLocked(slot);
        if (ImGui.SmallButton(locked ? "已锁定" : "锁定"))
        {
            _wardrobe.ToggleSlotLock(slot);
            ShowToast(locked ? $"已解锁 {SlotLabel(slot)}" : $"已锁定 {SlotLabel(slot)}", false, 2);
        }
        ImGui.SameLine();
        var active = _wardrobe.GetActiveModForSlot(slot);
        bool canFavorite = active != null;
        ImGui.BeginDisabled(!canFavorite);
        if (ImGui.SmallButton("收藏这件") && active != null)
        {
            var settings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (_penumbra?.GetCurrentCollection() is { } col)
                _penumbra.TryGetModSettings(col.Id, active.DirectoryName, out _, out _, out settings);
            var cover = _previewCache.GetPreviewPaths(active.DirectoryName).FirstOrDefault();
            _v3.AddOrUpdateFavoritePiece(slot.ToString(), active.DirectoryName, active.DisplayName, settings, cover);
            ShowToast($"已收藏到 {SlotLabel(slot)} 单品抽屉", false, 3);
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.SmallButton("脱掉"))
        {
            if (_wardrobe.HideSlotOnPlayer(slot)) ShowToast($"已脱掉 {SlotLabel(slot)}", false, 2);
        }
        if (active != null && active.OptionGroups != null && active.OptionGroups.Count > 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton(_drawerVariantsOpen ? "变体 ▴" : "变体 ▾")) _drawerVariantsOpen = !_drawerVariantsOpen;
            if (_drawerVariantsOpen) DrawInlineVariantOptions(active);
        }
    }

    private void DrawInlineVariantOptions(ModEntry mod)
    {
        ImGui.BeginChild("##InlineVariants", new Vector2(0, Theme.Scale(132f)), true);
        foreach (var grp in mod.OptionGroups)
        {
            if (grp.Options == null || grp.Options.Count == 0) continue;
            var savedValues = _v3.State.ModSavedOptions.TryGetValue(mod.DirectoryName, out var saved) && saved.TryGetValue(grp.GroupName, out var values)
                ? values : new List<string>();
            if (string.Equals(grp.Type, "Multi", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var option in grp.Options)
                {
                    bool enabled = savedValues.Contains(option, StringComparer.OrdinalIgnoreCase);
                    if (ImGui.Checkbox($"{option}##drawer_multi_{grp.GroupName}_{option}", ref enabled))
                    {
                        var updated = savedValues.Where(x => !string.Equals(x, option, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (enabled) updated.Add(option);
                        _v3.Mutate(s => { if (!s.ModSavedOptions.TryGetValue(mod.DirectoryName, out var map)) s.ModSavedOptions[mod.DirectoryName] = map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase); map[grp.GroupName] = updated; });
                        _modSourceRedrawAfterMultiOption(mod, grp.GroupName, updated);
                        ShowToast("已更新多选变体。", false, 2);
                        savedValues = updated;
                    }
                }
                continue;
            }
            string current = savedValues.Count > 0 ? savedValues[0] : grp.Options[0];
            ImGui.SetNextItemWidth(Theme.Scale(210f));
            if (ImGui.BeginCombo($"{grp.GroupName}##drawer_opt_{grp.GroupName}", current))
            {
                foreach (var option in grp.Options)
                    if (ImGui.Selectable(option, string.Equals(option, current, StringComparison.OrdinalIgnoreCase)))
                    {
                        _v3.Mutate(s => { if (!s.ModSavedOptions.TryGetValue(mod.DirectoryName, out var map)) s.ModSavedOptions[mod.DirectoryName] = map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase); map[grp.GroupName] = new List<string> { option }; });
                        _wardrobe.UpdateActiveTemporarySubOption(mod, grp.GroupName, option, GetCurrentRaceCode(), out var fb);
                        ShowToast(fb, false, 2);
                    }
                ImGui.EndCombo();
            }
        }
        if (_penumbra != null && ImGui.SmallButton("在 Penumbra 中打开")) _penumbra.TryOpenModInPenumbra(mod.DirectoryName, mod.DisplayName);
        ImGui.EndChild();
    }

    private void _modSourceRedrawAfterMultiOption(ModEntry mod, string groupName, IReadOnlyList<string> options)
    {
        if (_penumbra?.GetCurrentCollection() is { } collection)
            _penumbra.TrySetModSettings(collection.Id, mod.DirectoryName, groupName, options);
        _penumbra?.RedrawSelf();
    }

    private void DrawFavoritePieceGrid(EquipSlot slot)
    {
        var pieces = _v3.GetFavoritePiecesForSlot(slot.ToString());
        if (pieces.Count > 12)
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##FavoritePieceSearch", "搜索收藏单品...", ref _drawerSearch, 64);
        }
        var term = _drawerSearch.Trim();
        var filtered = pieces.Where(p => string.IsNullOrWhiteSpace(term) || p.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) || p.ModDir.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        ImGui.BeginChild("##FavoritePieceGrid", new Vector2(0, Theme.Scale(280f)), true);
        if (filtered.Count == 0)
        {
            ImGui.TextColored(Theme.ColMuted, "暂无收藏单品，试穿到喜欢的部位后点上方「收藏这件」");
        }
        else
        {
            for (int i = 0; i < filtered.Count; i++)
            {
                var piece = filtered[i];
                if (i % 3 != 0) ImGui.SameLine(0, Theme.Scale(6f));
                ImGui.BeginGroup();
                ImGui.PushID(piece.Id);
                var tex = _coverCache.TryGetTexture(piece.CoverImagePath);
                if (tex != null) ImGui.Image(tex.Handle, Theme.Scale(92f, 92f));
                else ImGui.Dummy(Theme.Scale(92f, 92f));
                if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                {
                    if (_wardrobe.ApplyFavoritePiece(piece))
                    {
                        ShowToast($"已替换 {SlotLabel(slot)}：{piece.DisplayName}", false, 3);
                        if (!ImGui.IsKeyDown(ImGuiKey.ModShift)) ImGui.CloseCurrentPopup();
                    }
                }
                ImGui.OpenPopupOnItemClick("##FavoritePieceCtx", ImGuiPopupFlags.MouseButtonRight);
                if (ImGui.BeginPopup("##FavoritePieceCtx"))
                {
                    if (ImGui.MenuItem(piece.Pinned ? "取消置顶" : "置顶")) _v3.ToggleFavoritePiecePinned(piece.Id);
                    if (ImGui.MenuItem("抓拍当前画面为封面"))
                    {
                        var mod = _index.GetAllEntriesSnapshot().FirstOrDefault(m => string.Equals(m.DirectoryName, piece.ModDir, StringComparison.OrdinalIgnoreCase));
                        if (mod != null)
                        {
                            _favoriteContextId = piece.Id;
                            _lastCaptureModDir = piece.ModDir;
                            bool ok = _autoCapture.StartSingleCapture(mod, out var feedback, WardrobeApplyScope.OutfitSet, alreadyWearing: true);
                            ShowToast(ok ? "已开始抓拍封面" : feedback, false, 3);
                        }
                    }
                    if (ImGui.MenuItem("移出收藏")) _v3.RemoveFavoritePiece(piece.Id);
                    ImGui.EndPopup();
                }
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Theme.Scale(92f));
                ImGui.TextUnformatted(piece.DisplayName);
                ImGui.PopTextWrapPos();
                ImGui.PopID();
                ImGui.EndGroup();
            }
        }
        ImGui.EndChild();
    }

    private static string SlotLabel(EquipSlot slot) => slot switch
    {
        EquipSlot.Head => "头", EquipSlot.Body => "身", EquipSlot.Hands => "手", EquipSlot.Legs => "腿", EquipSlot.Feet => "脚",
        EquipSlot.Ears => "耳", EquipSlot.Neck => "颈", EquipSlot.Wrists => "腕", EquipSlot.RFinger => "右戒", EquipSlot.LFinger => "左戒", _ => slot.ToString()
    };

    private void DrawHighResPreviewModal()
    {
        if (_highResPreviewOpen)
        {
            _highResPreviewOpen = false;
            ImGui.OpenPopup("##HighResCoverPreview");
        }
        if (!ImGui.BeginPopupModal("##HighResCoverPreview", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar)) return;
        bool shouldClose = ImGui.IsKeyPressed(ImGuiKey.Escape);
        if (_highResPreviewPaths.Count > 1)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.LeftArrow)) _highResPreviewIndex = (_highResPreviewIndex - 1 + _highResPreviewPaths.Count) % _highResPreviewPaths.Count;
            if (ImGui.IsKeyPressed(ImGuiKey.RightArrow)) _highResPreviewIndex = (_highResPreviewIndex + 1) % _highResPreviewPaths.Count;
            _highResPreviewPath = _highResPreviewPaths[_highResPreviewIndex];
            if (ImGui.SmallButton("< 上一张")) _highResPreviewIndex = (_highResPreviewIndex - 1 + _highResPreviewPaths.Count) % _highResPreviewPaths.Count;
            ImGui.SameLine();
            ImGui.TextUnformatted($"{_highResPreviewIndex + 1} / {_highResPreviewPaths.Count}");
            ImGui.SameLine();
            if (ImGui.SmallButton("下一张 >")) _highResPreviewIndex = (_highResPreviewIndex + 1) % _highResPreviewPaths.Count;
            _highResPreviewPath = _highResPreviewPaths[_highResPreviewIndex];
        }
        var tex = !string.IsNullOrWhiteSpace(_highResPreviewPath) ? _coverCache.TryGetTexture(_highResPreviewPath) : null;
        if (tex != null)
        {
            float maxW = Theme.Scale(720f), maxH = Theme.Scale(820f);
            float scale = Math.Min(1f, Math.Min(maxW / Math.Max(1, tex.Width), maxH / Math.Max(1, tex.Height)));
            if (scale <= 0f) scale = 1f;
            ImGui.Image(tex.Handle, new Vector2(tex.Width * scale, tex.Height * scale));
        }
        else ImGui.TextUnformatted("封面图片暂不可用");
        ImGui.Spacing();
        if (_highResPreviewPaths.Count > 1 && !string.IsNullOrWhiteSpace(_highResPreviewModDir))
        {
            if (ImGui.SmallButton("设为默认封面"))
            {
                if (_previewCache.SetPreferredPreview(_highResPreviewModDir, _highResPreviewPath ?? string.Empty))
                {
                    _coverCache.Invalidate(_highResPreviewPath ?? string.Empty);
                    var refreshed = _previewCache.GetPreviewPaths(_highResPreviewModDir);
                    if (refreshed.Count > 0)
                    {
                        _highResPreviewPaths = refreshed.ToList();
                        _highResPreviewIndex = 0;
                        _highResPreviewPath = _highResPreviewPaths[0];
                    }
                    ShowToast("已设为默认封面", false);
                }
            }
            ImGui.SameLine();
        }
        if (ImGui.SmallButton("关闭 (Esc)")) shouldClose = true;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows))
            shouldClose = true;
        if (shouldClose) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private List<(Guid Id, string Name, bool HasCustomize, string RaceDisplayName)> _glaDesignCache = new();
    private string _glaSearchFilter = string.Empty;
    private bool _glaImportModalWasOpen;
    private bool _glaIncludeCPlus = true;
    private int _glaPreviewAliveCount;
    private List<string> _glaPreviewMissingMods = new();
    private bool _glaShowAllDesigns;
    private string _glaPreviewError = string.Empty;

    private void RefreshGlamourerDesignCache()
    {
        _glaDesignCache = _appearance is GlamourerAdapter ga
            ? ga.GetGlamourerDesigns().Select(d => { var i = ga.InspectGlamourerDesign(d.Id, d.Name); return (d.Id, d.Name, i?.HasCustomize == true, i?.RaceDisplayName ?? string.Empty); }).ToList()
            : new List<(Guid Id, string Name, bool HasCustomize, string RaceDisplayName)>();
    }

    private void DrawGlamourerImportModal()
    {
        if (_openGlaImportModal)
        {
            _wardrobe.BeginGlamourerImportPreview();
            RefreshGlamourerDesignCache();
            _glaSelectedInspect = null;
            _glaSelectedDesignId = Guid.Empty;
            _glaPreviewAliveCount = 0;
            _glaPreviewMissingMods.Clear();
            _glaPreviewError = string.Empty;
            _glaSearchFilter = string.Empty;
            _glaImportModalWasOpen = true;
            ImGui.OpenPopup("##GlaImportModal");
            _openGlaImportModal = false;
        }

        ImGui.SetNextWindowSize(Theme.Scale(520f, 440f), ImGuiCond.Appearing);
        bool open = true;
        if (ImGui.BeginPopupModal("##GlaImportModal", ref open, ImGuiWindowFlags.NoResize))
        {
            ImGui.TextColored(Theme.ColCyan, "从 Glamourer 试看并导入角色");
            ImGui.TextColored(Theme.ColMuted, "想新建角色？先在 Glamourer 捏好并保存为 Design，点刷新即可导入。点击列表可实时上身试看。");
            ImGui.Spacing();

            ImGui.SetNextItemWidth(Theme.Scale(390f));
            ImGui.InputTextWithHint("##gla_search", "搜索 Glamourer Design 名称...", ref _glaSearchFilter, 128);
            ImGui.SameLine(0, Theme.Scale(8f));
            if (ImGui.Button("刷新", Theme.Scale(72f, 0f))) RefreshGlamourerDesignCache();
            ImGui.Spacing();
            ImGui.Checkbox("显示全部设计（含纯衣服）", ref _glaShowAllDesigns);

            float listH = Theme.Scale(215f);
            ImGui.BeginChild("##gla_list", new Vector2(0, listH), true);
            if (_glaDesignCache.Count == 0)
            {
                ImGui.TextColored(Theme.ColMuted, "未读取到 Glamourer Design（请确认 Glamourer 已启用并至少保存了 1 个 Design）。");
            }
            else if (_appearance is GlamourerAdapter ga)
            {
                foreach (var d in _glaDesignCache)
                {
                    if (!_glaShowAllDesigns && !d.HasCustomize) continue;
                    if (!string.IsNullOrWhiteSpace(_glaSearchFilter)
                        && !d.Name.Contains(_glaSearchFilter, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var tag = d.HasCustomize ? d.RaceDisplayName : "纯衣服";
                    if (ImGui.Selectable($"{d.Name}  [{tag}]##gla_{d.Id}", _glaSelectedDesignId == d.Id))
                    {
                        _glaSelectedDesignId = d.Id;
                        _glaSelectedInspect = ga.InspectGlamourerDesign(d.Id, d.Name);
                        if (_glaSelectedInspect != null)
                        {
                            var (applied, alive, missing, error) = _wardrobe.PreviewGlamourerDesignForCharacter(_glaSelectedInspect, _glaIncludeHair);
                            _glaPreviewAliveCount = alive;
                            _glaPreviewMissingMods = missing;
                            _glaPreviewError = error ?? string.Empty;
                        }
                    }
                }
            }
            ImGui.EndChild();
            ImGui.Spacing();

            if (_glaSelectedInspect != null)
            {
                if (!string.IsNullOrWhiteSpace(_glaPreviewError))
                    ImGui.TextColored(Theme.ColGold, _glaPreviewError);
                else if (!_glaSelectedInspect.HasCustomize)
                    ImGui.TextColored(Theme.ColMuted, "提示：该 Design 未包含捏脸（Customize）数据，可能是纯衣服设计。");
                else if (_glaPreviewMissingMods.Count > 0)
                    ImGui.TextColored(Theme.ColGold, $"⚠ 跳过 {_glaPreviewMissingMods.Count} 个已失效旧 Mod：{string.Join("、", _glaPreviewMissingMods.Take(3))}");
                else if (_glaPreviewAliveCount > 0)
                    ImGui.TextColored(Theme.ColCyan, $"✓ 已临时提权预览 {_glaPreviewAliveCount} 个关联 Mod（被覆盖的原件已浮出）");
                else
                    ImGui.TextColored(Theme.ColMuted, $"✓ 已实时试看「{_glaSelectedInspect.Name}」{_glaSelectedInspect.RaceDisplayName}");
            }

            ImGui.Checkbox("含发型", ref _glaIncludeHair);
            if (_glaPreviewAliveCount > 0)
            {
                ImGui.SameLine(0, Theme.Scale(14f));
                ImGui.Checkbox($"沿用该 Design 仍存在的 {_glaPreviewAliveCount} 个旧 Mod 关联", ref _glaImportAliveMods);
            }
            bool hasActiveCPlus = _wardrobe.TryGetActiveCustomizePlusProfile(out _, out var cplusName);
            if (hasActiveCPlus)
                ImGui.Checkbox($"同时记住当前 C+ 身材（{cplusName}）", ref _glaIncludeCPlus);

            ImGui.Spacing();
            bool canImport = _glaSelectedInspect != null && _glaSelectedInspect.HasCustomize;
            if (!canImport) ImGui.BeginDisabled();
            if (ImGui.Button("收录为角色卡", Theme.Scale(140f, 0f)))
            {
                _wardrobe.ImportGlamourerCharacterCard(_glaSelectedInspect!, _glaIncludeHair, hasActiveCPlus && _glaIncludeCPlus, _glaPreviewAliveCount > 0 && _glaImportAliveMods, out var fb);
                ShowToast(fb, false, 4);
                _glaImportModalWasOpen = false;
                ImGui.CloseCurrentPopup();
            }
            if (!canImport) ImGui.EndDisabled();

            ImGui.SameLine(0, Theme.Scale(10f));
            if (ImGui.Button("取消并还原", Theme.Scale(110f, 0f)))
            {
                _wardrobe.EndGlamourerImportPreview(false);
                _glaImportModalWasOpen = false;
                ImGui.CloseCurrentPopup();
            }

            ImGui.EndPopup();
        }

        if (_glaImportModalWasOpen && (!open || !ImGui.IsPopupOpen("##GlaImportModal")))
        {
            _glaImportModalWasOpen = false;
            _wardrobe.EndGlamourerImportPreview(false);
        }
    }

    private void RefreshGlamourerOutfitDesignCache()
    {
        _glaOutfitDesignCache = new Dictionary<Guid, GlamourerOutfitDesignInspectResult>();
        if (_appearance is not GlamourerAdapter ga) return;
        foreach (var d in ga.GetGlamourerDesigns())
        {
            var inspected = ga.InspectGlamourerOutfitDesign(d.Id, d.Name);
            if (inspected != null) _glaOutfitDesignCache[d.Id] = inspected;
        }
    }

    private void DrawGlamourerOutfitImportModal()
    {
        if (_openGlaOutfitImportModal)
        {
            _presetService.BeginGlamourerOutfitImportPreview();
            RefreshGlamourerOutfitDesignCache();
            _glaOutfitSelectedDesignId = Guid.Empty;
            _glaOutfitSelectedInspect = null;
            _glaOutfitSlotSelections.Clear();
            _glaOutfitName = string.Empty;
            _glaOutfitSearch = string.Empty;
            _glaOutfitMissingMods.Clear();
            _glaOutfitImportModalWasOpen = true;
            ImGui.OpenPopup("##GlaOutfitImportModal");
            _openGlaOutfitImportModal = false;
        }

        ImGui.SetNextWindowSize(Theme.Scale(680f, 470f), ImGuiCond.Appearing);
        bool open = true;
        if (ImGui.BeginPopupModal("##GlaOutfitImportModal", ref open, ImGuiWindowFlags.NoResize))
        {
            ImGui.TextColored(Theme.ColCyan, "从 Glamourer 导入衣服搭配");
            ImGui.TextColored(Theme.ColMuted, "点击左侧设计实时试穿（绝不动脸和头发）；若旧设计只存了装备和染色，可在右侧按部位选回被覆盖的 Mod。");
            ImGui.Spacing();

            ImGui.SetNextItemWidth(Theme.Scale(360f));
            ImGui.InputTextWithHint("##gla_outfit_search", "搜索 Glamourer 衣服设计名称...", ref _glaOutfitSearch, 128);
            ImGui.SameLine(0, Theme.Scale(8f));
            if (ImGui.Button("刷新##gla_outfit_refresh", Theme.Scale(72f, 0f))) RefreshGlamourerOutfitDesignCache();
            ImGui.SameLine(0, Theme.Scale(12f));
            ImGui.Checkbox("显示全部设计（含纯捏脸）", ref _glaOutfitShowAll);
            ImGui.Spacing();

            float contentH = Theme.Scale(290f);
            float leftW = Theme.Scale(255f);

            ImGui.BeginChild("##gla_outfit_left", new Vector2(leftW, contentH), true);
            if (_glaOutfitDesignCache.Count == 0)
            {
                ImGui.TextColored(Theme.ColMuted, "未读取到 Glamourer Design。");
            }
            else
            {
                foreach (var d in _glaOutfitDesignCache.Values.OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase))
                {
                    if (!_glaOutfitShowAll && !d.HasEquipment) continue;
                    if (!string.IsNullOrWhiteSpace(_glaOutfitSearch)
                        && !d.DisplayName.Contains(_glaOutfitSearch, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string tag = d.HasEquipment ? $"{d.EquippedSlots.Count} 件" : "纯捏脸";
                    if (ImGui.Selectable($"{d.DisplayName}  [{tag}]##gla_out_{d.DesignId}", _glaOutfitSelectedDesignId == d.DesignId))
                    {
                        _glaOutfitSelectedDesignId = d.DesignId;
                        _glaOutfitSelectedInspect = d;
                        _glaOutfitName = d.DisplayName;
                        _glaOutfitSlotSelections = _presetService.BuildDefaultSlotModSelections(d);
                        var (_, _, missing) = _presetService.PreviewGlamourerOutfitDesign(d, _glaOutfitSlotSelections);
                        _glaOutfitMissingMods = missing;
                    }
                }
            }
            ImGui.EndChild();

            ImGui.SameLine(0, Theme.Scale(10f));

            ImGui.BeginChild("##gla_outfit_right", new Vector2(0, contentH), true);
            if (_glaOutfitSelectedInspect == null)
            {
                ImGui.TextColored(Theme.ColMuted, "← 请先在左侧选择一个 Glamourer 衣服设计试穿。");
            }
            else if (!_glaOutfitSelectedInspect.HasEquipment)
            {
                ImGui.TextColored(Theme.ColMuted, "该 Design 未包含装备数据（可能是纯捏脸角色设计，请去「角色」页导入）。");
            }
            else
            {
                ImGui.TextColored(Theme.ColCyan, $"部位 Mod 找回（{_glaOutfitSelectedInspect.EquippedSlots.Count} 个部位）");
                ImGui.Separator();
                ImGui.Spacing();

                foreach (var slot in _glaOutfitSelectedInspect.EquippedSlots)
                {
                    var candidates = _presetService.GetCandidateModsForOutfitSlot(slot.ItemId);
                    _glaOutfitSlotSelections.TryGetValue(slot.SlotKey, out var selectedDir);
                    string previewText = string.IsNullOrWhiteSpace(selectedDir)
                        ? "仅原版装备"
                        : candidates.FirstOrDefault(m => string.Equals(m.DirectoryName, selectedDir, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? selectedDir;

                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(slot.SlotLabel);
                    ImGui.SameLine(Theme.Scale(52f));
                    ImGui.SetNextItemWidth(-1f);
                    if (ImGui.BeginCombo($"##slot_mod_{slot.SlotKey}", previewText))
                    {
                        bool vanillaSel = string.IsNullOrWhiteSpace(selectedDir);
                        if (ImGui.Selectable("仅原版装备", vanillaSel))
                        {
                            _glaOutfitSlotSelections[slot.SlotKey] = null;
                            var (_, _, missing) = _presetService.PreviewGlamourerOutfitDesign(_glaOutfitSelectedInspect, _glaOutfitSlotSelections);
                            _glaOutfitMissingMods = missing;
                        }
                        foreach (var cand in candidates)
                        {
                            bool isSel = string.Equals(selectedDir, cand.DirectoryName, StringComparison.OrdinalIgnoreCase);
                            string label = cand.IsEnabled ? $"{cand.DisplayName}（当前已开）" : cand.DisplayName;
                            if (ImGui.Selectable($"{label}##{cand.DirectoryName}", isSel))
                            {
                                _glaOutfitSlotSelections[slot.SlotKey] = cand.DirectoryName;
                                var (_, _, missing) = _presetService.PreviewGlamourerOutfitDesign(_glaOutfitSelectedInspect, _glaOutfitSlotSelections);
                                _glaOutfitMissingMods = missing;
                            }
                        }
                        ImGui.EndCombo();
                    }
                }

                if (_glaOutfitMissingMods.Count > 0)
                {
                    ImGui.Spacing();
                    ImGui.TextColored(Theme.ColGold, $"⚠ 跳过 {_glaOutfitMissingMods.Count} 个已失效旧关联 Mod：{string.Join("、", _glaOutfitMissingMods.Take(3))}");
                }
            }
            ImGui.EndChild();

            ImGui.Spacing();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("搭配名称");
            ImGui.SameLine(0, Theme.Scale(8f));
            ImGui.SetNextItemWidth(Theme.Scale(280f));
            ImGui.InputTextWithHint("##gla_outfit_name", "输入保存的搭配名称...", ref _glaOutfitName, 64);

            ImGui.SameLine(0, Theme.Scale(12f));
            bool canImport = _glaOutfitSelectedInspect != null && _glaOutfitSelectedInspect.HasEquipment;
            if (!canImport) ImGui.BeginDisabled();
            if (ImGui.Button("确认导入为搭配卡", Theme.Scale(145f, 0f)))
            {
                var created = _presetService.ConfirmImportGlamourerOutfit(_glaOutfitSelectedInspect!, _glaOutfitName, _glaOutfitSlotSelections, out var fb);
                ShowToast(fb, false, 4);
                if (created != null)
                {
                    _glaOutfitImportModalWasOpen = false;
                    ImGui.CloseCurrentPopup();
                }
            }
            if (!canImport) ImGui.EndDisabled();

            ImGui.SameLine(0, Theme.Scale(8f));
            if (ImGui.Button("取消（还原穿搭）", Theme.Scale(125f, 0f)))
            {
                _presetService.EndGlamourerOutfitImportPreview(false);
                _glaOutfitImportModalWasOpen = false;
                ImGui.CloseCurrentPopup();
            }

            ImGui.EndPopup();
        }

        if (_glaOutfitImportModalWasOpen && (!open || !ImGui.IsPopupOpen("##GlaOutfitImportModal")))
        {
            _glaOutfitImportModalWasOpen = false;
            _presetService.EndGlamourerOutfitImportPreview(false);
        }
    }

    private static string ExtractPenumbraParentFolder(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return string.Empty;
        var norm = rawPath.Replace('\\', '/').Trim('/');
        int lastSlash = norm.LastIndexOf('/');
        return lastSlash > 0 ? norm[..lastSlash] : string.Empty;
    }

    private static string FormatImportMetaLine(ModEntry mod)
    {
        var tags = new List<string>(2);
        if (mod.HairIds != null && mod.HairIds.Count > 0 && (mod.VanillaItems == null || mod.VanillaItems.Count == 0))
        {
            tags.Add("发型");
        }
        else if (mod.VanillaItems != null && mod.VanillaItems.Count > 0)
        {
            var slotCats = mod.VanillaItems.Select(i => i.EquipSlotCategory).Distinct().ToList();
            if (slotCats.Count >= 2)
            {
                tags.Add("套装");
            }
            else
            {
                var slotName = mod.VanillaItems[0].SlotName;
                if (!string.IsNullOrWhiteSpace(slotName))
                    tags.Add(slotName);
            }
        }
        else if (mod.Categories != null && mod.Categories.Count > 0)
        {
            tags.Add(mod.Categories[0]);
        }

        if (!string.IsNullOrWhiteSpace(mod.Author))
            tags.Add(mod.Author.Trim());

        if (mod.LastWriteTimeUtc > DateTime.MinValue)
            tags.Add(mod.LastWriteTimeUtc.ToLocalTime().ToString("MM-dd"));

        return string.Join("  ·  ", tags);
    }

    private static WardrobeApplyScope ResolveImportPreviewScope(ModEntry mod)
    {
        if (mod.HairIds != null && mod.HairIds.Count > 0 && (mod.VanillaItems == null || mod.VanillaItems.Count == 0))
            return WardrobeApplyScope.Hair;
        return WardrobeApplyScope.OutfitSet;
    }

    private void EndImportPreviewIfNeeded(bool keepIfIncluded)
    {
        if (!_importDidPreview) return;
        bool shouldKeep = keepIfIncluded
            && !string.IsNullOrWhiteSpace(_importPreviewModDir)
            && _v3.State.WardrobeIncludedDirs.Contains(_importPreviewModDir);
        if (!shouldKeep)
            _wardrobe.RestoreBeforeWardrobe(out _);
        _importPreviewModDir = null;
        _importDidPreview = false;
    }

    private void DrawImportFolderNode(
        string folderPath,
        int depth,
        Dictionary<string, List<string>> childrenByParent,
        Dictionary<string, int> folderCounts)
    {
        if (_importWearableOnly && (!folderCounts.TryGetValue(folderPath, out var fc) || fc == 0))
            return;

        string leaf = depth > 0 ? folderPath[(folderPath.LastIndexOf('/') + 1)..] : folderPath;
        bool hasChildren = childrenByParent.TryGetValue(folderPath, out var children) && children.Count > 0;
        bool isExpanded = _importExpandedFolders.Contains(folderPath);
        bool isSel = string.Equals(_importSelectedFolder, folderPath, StringComparison.OrdinalIgnoreCase);

        float indentPx = depth * Theme.Scale(14f);
        if (indentPx > 0f) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + indentPx);

        ImGui.PushID($"fnode_{folderPath}");
        if (hasChildren)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0, 0, 0, 0));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.ColCardHover);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, Theme.ColCardHover);
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColMuted);
            if (ImGui.SmallButton(isExpanded ? "▾##exp" : "▸##exp"))
            {
                if (isExpanded) _importExpandedFolders.Remove(folderPath);
                else _importExpandedFolders.Add(folderPath);
            }
            ImGui.PopStyleColor(4);
            ImGui.SameLine(0, Theme.Scale(2f));
        }
        else
        {
            ImGui.Dummy(new Vector2(Theme.Scale(16f), Theme.Scale(1f)));
            ImGui.SameLine(0, Theme.Scale(2f));
        }

        if (ImGui.Selectable($"{leaf}##sel", isSel))
            _importSelectedFolder = folderPath;
        ImGui.PopID();

        if (hasChildren && isExpanded)
        {
            foreach (var child in children!)
                DrawImportFolderNode(child, depth + 1, childrenByParent, folderCounts);
        }
    }

    private void DrawImportModal()
    {
        if (_openImportModal)
        {
            ImGui.OpenPopup("从 Penumbra 收录##ImportModal");
            _openImportModal = false;
            _importPenumbraFolders = PenumbraSortOrderReader.ReadFromConfigDirectory(_penumbraConfigDir);
            _importPreviewModDir = null;
            _importDidPreview = false;
            if (string.IsNullOrWhiteSpace(_importSelectedFolder))
                _importSelectedFolder = "__RECENT__";
        }
        ImGui.SetNextWindowSize(Theme.Scale(880f, 600f), ImGuiCond.Appearing);
        bool open = true;
        if (!ImGui.BeginPopupModal("从 Penumbra 收录##ImportModal", ref open))
            return;

        if (!open)
        {
            EndImportPreviewIfNeeded(keepIfIncluded: false);
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var all = _index.GetAllEntriesSnapshot();
        var notIncluded = all.Where(m => !_v3.State.WardrobeIncludedDirs.Contains(m.DirectoryName)).ToList();
        var wearable = notIncluded.Where(m => ModIndexService.IsGlamourerWearable(m) && !ModIndexService.IsPureWeaponMod(m)).ToList();
        int skippedCount = notIncluded.Count - wearable.Count;

        ImGui.TextColored(Theme.ColMuted, $"未收录 {notIncluded.Count} 个  ·  可试穿 {wearable.Count} 个  ·  自动跳过非穿搭/武器 {skippedCount} 个");
        ImGui.Spacing();

        // 顶部搜索与过滤行（已移除多余部位筛选胶囊）
        ImGui.SetNextItemWidth(Theme.Scale(280f));
        ImGui.InputTextWithHint("##ImportSearch", "搜索 Penumbra Mod 名称或作者...", ref _importSearch, 128);
        ImGui.SameLine();
        ImGui.Checkbox("仅显示可试穿服装", ref _importWearableOnly);
        ImGui.SameLine();
        if (ImGui.Button(_importShowSkipped ? "收起说明" : "跳过说明")) _importShowSkipped = !_importShowSkipped;

        if (_importShowSkipped)
            ImGui.TextColored(Theme.ColMuted, $"自动跳过动作/音频/UI/特效/纯底模/纯武器共 {skippedCount} 个，取消勾选「仅显示可试穿服装」可手动强收。");

        ImGui.Spacing();

        var basePool = (_importWearableOnly ? wearable : notIncluded).ToList();
        var folderByMod = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var folderCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int uncategorizedCount = 0;
        foreach (var m in basePool)
        {
            string folder = _importPenumbraFolders.TryGetValue(m.DirectoryName, out var raw)
                ? ExtractPenumbraParentFolder(raw)
                : string.Empty;
            folderByMod[m.DirectoryName] = folder;
            if (string.IsNullOrEmpty(folder))
            {
                uncategorizedCount++;
            }
            else
            {
                var parts = folder.Split('/', StringSplitOptions.RemoveEmptyEntries);
                string acc = string.Empty;
                for (int p = 0; p < parts.Length; p++)
                {
                    acc = p == 0 ? parts[p] : $"{acc}/{parts[p]}";
                    folderCounts[acc] = folderCounts.TryGetValue(acc, out var cnt) ? cnt + 1 : 1;
                }
            }
        }

        // 构建可折叠父子树结构
        var rootFolders = new List<string>();
        var childrenByParent = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var folderPath in folderCounts.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (_importWearableOnly && (!folderCounts.TryGetValue(folderPath, out var fc) || fc == 0))
                continue;
            int slash = folderPath.LastIndexOf('/');
            if (slash < 0)
            {
                rootFolders.Add(folderPath);
            }
            else
            {
                var parent = folderPath[..slash];
                if (!childrenByParent.TryGetValue(parent, out var list))
                {
                    list = new List<string>();
                    childrenByParent[parent] = list;
                }
                list.Add(folderPath);
            }
        }

        var searchTerm = _importSearch.Trim();
        IEnumerable<ModEntry> filtered = basePool;
        if (!string.IsNullOrEmpty(searchTerm))
        {
            filtered = filtered.Where(m =>
                m.DisplayName.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)
                || m.DirectoryName.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(m.Author) && m.Author.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)));
        }

        if (_importSelectedFolder == "__UNCAT__")
        {
            filtered = filtered.Where(m => string.IsNullOrEmpty(folderByMod[m.DirectoryName]));
        }
        else if (_importSelectedFolder != "__ALL__" && _importSelectedFolder != "__RECENT__")
        {
            filtered = filtered.Where(m =>
            {
                var f = folderByMod[m.DirectoryName];
                return f.Equals(_importSelectedFolder, StringComparison.OrdinalIgnoreCase)
                    || f.StartsWith(_importSelectedFolder + "/", StringComparison.OrdinalIgnoreCase);
            });
        }

        var ordered = filtered.OrderByDescending(m => m.LastWriteTimeUtc);
        var candidates = (_importSelectedFolder == "__RECENT__" && string.IsNullOrEmpty(searchTerm)
            ? ordered.Take(50)
            : ordered).ToList();

        float previewBarH = !string.IsNullOrWhiteSpace(_importPreviewModDir) ? Theme.Scale(34f) : 0f;
        float bodyH = Math.Max(Theme.Scale(200f), ImGui.GetContentRegionAvail().Y - Theme.Scale(46f) - previewBarH);
        float treeW = Theme.Scale(224f);

        // 左侧：快捷入口（最近新装 / 未分类根目录 / 全部）+ 默认折叠的 Penumbra 文件夹树
        ImGui.BeginChild("##ImportFolderTree", new Vector2(treeW, bodyH + previewBarH), true);
        if (ImGui.Selectable("最近新装（前 50）##imp_recent", _importSelectedFolder == "__RECENT__"))
            _importSelectedFolder = "__RECENT__";
        if (ImGui.Selectable($"未分类 / 根目录 ({uncategorizedCount})##imp_uncat", _importSelectedFolder == "__UNCAT__"))
            _importSelectedFolder = "__UNCAT__";
        if (ImGui.Selectable($"全部 ({basePool.Count})##imp_all", _importSelectedFolder == "__ALL__"))
            _importSelectedFolder = "__ALL__";

        if (rootFolders.Count > 0)
        {
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            foreach (var root in rootFolders)
                DrawImportFolderNode(root, 0, childrenByParent, folderCounts);
        }
        ImGui.EndChild();

        ImGui.SameLine(0, Theme.Scale(8f));

        // 右侧：预览提示条 + 干净列表（无图不画灰框，部位+作者，行内 [试穿] + [Pen]）
        ImGui.BeginGroup();
        if (!string.IsNullOrWhiteSpace(_importPreviewModDir))
        {
            var prevName = all.FirstOrDefault(m => string.Equals(m.DirectoryName, _importPreviewModDir, StringComparison.OrdinalIgnoreCase))?.DisplayName
                ?? _importPreviewModDir;
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.ColGold, $"正在试穿预览：{ModCardWidget.TruncateWithEllipsis(prevName, Theme.Scale(380f))}");
            ImGui.SameLine();
            if (ImGui.SmallButton("还原穿搭##imp_restore"))
                EndImportPreviewIfNeeded(keepIfIncluded: false);
            ImGui.Spacing();
        }

        ImGui.BeginChild("##ImportList", new Vector2(0, bodyH), true);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.18f, 0.18f, 0.21f, 1f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(0.26f, 0.25f, 0.29f, 1f));
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.ColGold);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Theme.ColGold);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);

        float rowH = Theme.Scale(46f);
        float thumbW = Theme.Scale(28f);
        float thumbH = Theme.Scale(36f);
        var currentRace = GetCurrentRaceCode();
        var clipper = new ImGuiListClipper();
        clipper.Begin(candidates.Count, rowH);
        while (clipper.Step())
        {
            for (int i = (int)clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                var mod = candidates[i];
                ImGui.PushID(mod.DirectoryName);
                float rowStartY = ImGui.GetCursorPosY();
                bool chk = _importChecked.Contains(mod.DirectoryName);
                ImGui.SetCursorPosY(rowStartY + Theme.Scale(10f));
                if (ImGui.Checkbox("##chk", ref chk))
                {
                    if (chk) _importChecked.Add(mod.DirectoryName);
                    else _importChecked.Remove(mod.DirectoryName);
                }

                // 有随包图才显示缩略图（悬停放大），没图不画空灰框
                var pPaths = _previewCache.GetPreviewPaths(mod.DirectoryName);
                if (pPaths.Count == 0 && mod.DiscoveredEmbeddedImages.Count > 0)
                    _previewCache.EnsureEmbeddedThumbnailsAsync(mod.DirectoryName, mod.DiscoveredEmbeddedImages);
                var tex = pPaths.Count > 0 ? _coverCache.TryGetTexture(pPaths[0]) : null;
                if (tex != null)
                {
                    ImGui.SameLine(0, Theme.Scale(6f));
                    ImGui.SetCursorPosY(rowStartY + Theme.Scale(5f));
                    var imgMin = ImGui.GetCursorScreenPos();
                    var imgMax = imgMin + new Vector2(thumbW, thumbH);
                    ImGui.GetWindowDrawList().AddImageRounded(tex.Handle, imgMin, imgMax, Vector2.Zero, Vector2.One, 0xFFFFFFFFu, Theme.Scale(4f));
                    ImGui.Dummy(new Vector2(thumbW, thumbH));
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        ImGui.Image(tex.Handle, Theme.Scale(180f, 240f));
                        ImGui.EndTooltip();
                    }
                }

                // 名称 + 次行（部位 · 作者 · 日期）
                ImGui.SameLine(0, Theme.Scale(8f));
                float textX = ImGui.GetCursorPosX();
                float tryBtnW = Theme.Scale(56f);
                float penBtnW = _penumbra != null ? Theme.Scale(44f) : 0f;
                float rightBtnsW = tryBtnW + (penBtnW > 0 ? penBtnW + Theme.Scale(6f) : 0f) + Theme.Scale(12f);
                float nameMaxW = Math.Max(Theme.Scale(100f), ImGui.GetWindowContentRegionMax().X - textX - rightBtnsW);

                ImGui.SetCursorPos(new Vector2(textX, rowStartY + Theme.Scale(4f)));
                ImGui.TextUnformatted(ModCardWidget.TruncateWithEllipsis(mod.DisplayName, nameMaxW));
                var metaLine = FormatImportMetaLine(mod);
                if (!string.IsNullOrEmpty(metaLine))
                {
                    ImGui.SetCursorPos(new Vector2(textX, rowStartY + Theme.Scale(23f)));
                    ImGui.TextColored(Theme.ColMuted, ModCardWidget.TruncateWithEllipsis(metaLine, nameMaxW));
                }

                // [试穿] 按钮（临时穿到角色身上看效果，满意再勾）
                float btnAnchorX = ImGui.GetWindowContentRegionMax().X - tryBtnW - (penBtnW > 0 ? penBtnW + Theme.Scale(6f) : 0f);
                ImGui.SetCursorPos(new Vector2(Math.Max(textX + Theme.Scale(60f), btnAnchorX), rowStartY + Theme.Scale(10f)));
                bool wasPreviewing = string.Equals(_importPreviewModDir, mod.DirectoryName, StringComparison.OrdinalIgnoreCase);
                if (wasPreviewing)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColGold);
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.ColCyan);
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColDarkText);
                }
                if (ImGui.SmallButton(wasPreviewing ? "试穿中##try" : "试穿##try"))
                {
                    if (wasPreviewing)
                    {
                        EndImportPreviewIfNeeded(keepIfIncluded: false);
                    }
                    else
                    {
                        var scope = ResolveImportPreviewScope(mod);
                        if (_wardrobe.ApplyModInScope(mod, scope, currentRace, out var fb, out _))
                        {
                            _importPreviewModDir = mod.DirectoryName;
                            _importDidPreview = true;
                        }
                        else
                        {
                            ShowToast(fb, false, 4);
                        }
                    }
                }
                if (wasPreviewing) ImGui.PopStyleColor(3);
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(wasPreviewing ? "点击还原试穿前的穿搭" : "临时穿到身上看效果，满意再勾选收录");
                    ImGui.EndTooltip();
                }

                // [Pen] 一键定位到 Penumbra
                if (_penumbra != null)
                {
                    ImGui.SameLine(0, Theme.Scale(6f));
                    if (ImGui.SmallButton("Pen##openpen"))
                        _penumbra.TryOpenModInPenumbra(mod.DirectoryName, mod.DisplayName);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        ImGui.TextUnformatted("在 Penumbra 中定位并查看此 Mod");
                        ImGui.EndTooltip();
                    }
                }

                ImGui.SetCursorPosY(rowStartY + rowH);
                ImGui.PopID();
            }
        }
        clipper.End();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(4);
        ImGui.EndChild();
        ImGui.EndGroup();

        ImGui.Spacing();
        if (ImGui.Button("全选当前筛选", new Vector2(Theme.Scale(116f), 0)))
        {
            foreach (var c in candidates) _importChecked.Add(c.DirectoryName);
        }
        ImGui.SameLine();
        if (ImGui.Button("清空勾选", new Vector2(Theme.Scale(88f), 0))) _importChecked.Clear();
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColCyan);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.ColCyan);
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColDarkText);
        if (ImGui.Button($"确认收录 ({_importChecked.Count})", new Vector2(Theme.Scale(140f), 0)) && _importChecked.Count > 0)
        {
            var toAdd = _importChecked.ToList();
            _v3.Mutate(s =>
            {
                foreach (var d in toAdd)
                {
                    s.WardrobeIncludedDirs.Add(d);
                    s.HiddenModDirs.Remove(d);
                    s.ArchivedModDirs.Remove(d);
                }
            });
            _v3.AcknowledgePenumbraDirs(all.Select(m => m.DirectoryName));
            _importChecked.Clear();
            EndImportPreviewIfNeeded(keepIfIncluded: true);
            ShowToast($"已收录 {toAdd.Count} 件衣服到衣橱", true);
            ImGui.CloseCurrentPopup();
        }
        ImGui.PopStyleColor(3);
        ImGui.SameLine();
        if (ImGui.Button("取消", new Vector2(Theme.Scale(72f), 0)))
        {
            EndImportPreviewIfNeeded(keepIfIncluded: false);
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    /// <summary>
    /// AeroFlight / POV+ 风格分组卡片式设置弹窗，所有常用选项一目了然。
    /// </summary>
    private void DrawSettingsModal()
    {
        if (_openSettingsModal) { ImGui.OpenPopup("Mixwell 设置##SettingsModal"); _openSettingsModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(460f, 400f), ImGuiCond.Appearing);
        bool open = true;
        if (!ImGui.BeginPopupModal("Mixwell 设置##SettingsModal", ref open)) return;

        // 区块 1：界面与布局
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSectionBg);
        ImGui.BeginChild("##SetLayout", new Vector2(0, Theme.Scale(142f)), true);
        ImGui.TextColored(Theme.ColCyan, "界面与布局");
        ImGui.Spacing();
        bool portrait = _v3.State.PortraitMode;
        if (ImGui.Checkbox("竖版贴边模式（纤细长条，适合摆在屏幕右侧）", ref portrait))
            TogglePortraitMode(portrait);
        bool onRight = _v3.State.SidebarOnRight;
        if (ImGui.Checkbox("分类栏放在右侧（取消则放左侧）", ref onRight))
        {
            _v3.Mutate(s => s.SidebarOnRight = onRight);
            ShowToast(onRight ? "已切换到右侧分类栏" : "已切换到左侧分类栏", true);
        }
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.ColMuted, "每行卡片数量");
        ImGui.SameLine();
        if (ImGui.RadioButton("2 列大图", _gridColumns == 2)) _gridColumns = 2;
        ImGui.SameLine();
        if (ImGui.RadioButton("3 列标准", _gridColumns == 3)) _gridColumns = 3;
        ImGui.SameLine();
        if (ImGui.RadioButton("4 列紧凑", _gridColumns == 4)) _gridColumns = 4;
        ImGui.EndChild();
        ImGui.PopStyleColor();

        ImGui.Spacing();

        // 区块 2：数据与索引
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSectionBg);
        ImGui.BeginChild("##SetData", new Vector2(0, Theme.Scale(102f)), true);
        ImGui.TextColored(Theme.ColCyan, "数据与索引");
        ImGui.Spacing();
        if (ImGui.Button("刷新 Penumbra 后台索引", new Vector2(Theme.Scale(180f), 0)))
        {
            _index.StartBackgroundScan(forceFullRescan: false);
            ShowToast("已开始后台增量刷新 Penumbra 索引");
        }
        ImGui.SameLine();
        if (ImGui.Button("打开已隐藏回收站", new Vector2(Theme.Scale(150f), 0)))
        {
            ImGui.CloseCurrentPopup();
            _openRecycleModal = true;
        }
        ImGui.TextColored(Theme.ColDim, "移出衣橱不会删除 Penumbra 原文件，随时可 Ctrl+Z 撤回。");
        ImGui.EndChild();
        ImGui.PopStyleColor();

        ImGui.Spacing();

        // 区块 3：兼容入口
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSectionBg);
        ImGui.BeginChild("##SetCompat", new Vector2(0, Theme.Scale(82f)), true);
        ImGui.TextColored(Theme.ColMuted, "兼容与回退");
        ImGui.Spacing();
        if (ImGui.Button("打开旧版主界面（v0.2.9.3 回退入口）", new Vector2(Theme.Scale(260f), 0)))
        {
            _openLegacyWindow();
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();

        ImGui.Spacing();
        if (ImGui.Button("完成", new Vector2(Theme.Scale(88f), 0))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawSimplePopups()
    {
        if (_openNewCatModal) { ImGui.OpenPopup("新建自定义分类##NewCat"); _openNewCatModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(340f, 130f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("新建自定义分类##NewCat", ImGuiWindowFlags.NoResize))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##NewCatInput", "输入分类名称，例如：古风 / 拍照...", ref _newCatName, 32);
            ImGui.Spacing();
            if (ImGui.Button("确定", new Vector2(Theme.Scale(88f), 0)) && !string.IsNullOrWhiteSpace(_newCatName))
            {
                _v3.AddCategory(_newCatName.Trim());
                ShowToast($"已新建分类「{_newCatName.Trim()}」", true);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openRenameCatModal) { ImGui.OpenPopup("重命名分类##RenameCat"); _openRenameCatModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(340f, 130f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("重命名分类##RenameCat", ImGuiWindowFlags.NoResize))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##RenameCatInput", ref _renameCatName, 32);
            ImGui.Spacing();
            if (ImGui.Button("保存", new Vector2(Theme.Scale(88f), 0)) && !string.IsNullOrWhiteSpace(_renameCatName))
            {
                _v3.RenameCategory(_renameCatId, _renameCatName.Trim());
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openNewSubCatModal) { ImGui.OpenPopup("添加二级分类##NewSubCat"); _openNewSubCatModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(340f, 130f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("添加二级分类##NewSubCat", ImGuiWindowFlags.NoResize))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##NewSubCatInput", "输入细分款式名...", ref _newSubCatName, 24);
            ImGui.Spacing();
            if (ImGui.Button("确定", new Vector2(Theme.Scale(88f), 0)) && !string.IsNullOrWhiteSpace(_newSubCatName))
            {
                _activeSubCategory = _newSubCatName.Trim();
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openSavePresetModal) { ImGui.OpenPopup("保存为我的搭配##SavePreset"); _openSavePresetModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(380f, 160f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("保存为我的搭配##SavePreset", ImGuiWindowFlags.NoResize))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##SavePresetInput", ref _savePresetName, 64);
            ImGui.Checkbox("同时保存当前发型", ref _savePresetIncludeHair);
            ImGui.Spacing();
            if (ImGui.Button("保存", new Vector2(Theme.Scale(88f), 0)) && !string.IsNullOrWhiteSpace(_savePresetName))
            {
                _presetService.SaveCurrentOutfit(_savePresetName.Trim(), _savePresetIncludeHair, out var fb);
                ShowToast(fb);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openSaveCardModal)
        {
            _saveCardBoundMods.Clear();
            _saveCardModFilter = string.Empty;
            ImGui.OpenPopup("保存当前角色卡##SaveCard");
            _openSaveCardModal = false;
        }
        ImGui.SetNextWindowSize(Theme.Scale(420f, 360f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("保存当前角色卡##SaveCard", ImGuiWindowFlags.NoResize))
        {
            ImGui.TextUnformatted("角色卡名称");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##SaveCardInput", ref _saveCardName, 48);
            ImGui.Spacing();

            ImGui.TextColored(Theme.ColMuted, $"绑定 500 层底模/面雕（已选 {_saveCardBoundMods.Count} 项，可选）");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##SaveCardModFilter", "搜索 Penumbra 全库 Mod（面雕/耳尾/底模）...", ref _saveCardModFilter, 64);

            ImGui.BeginChild("##SaveCardModList", new Vector2(-1, Theme.Scale(175f)), true);
            var term = _saveCardModFilter.Trim();
            foreach (var entry in _index.GetAllEntriesSnapshot())
            {
                if (!string.IsNullOrEmpty(term)
                    && !entry.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                    && !entry.DirectoryName.Contains(term, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool isBound = _saveCardBoundMods.Contains(entry.DirectoryName);
                if (ImGui.Checkbox($"{entry.DisplayName}##scb_{entry.DirectoryName}", ref isBound))
                {
                    if (isBound) _saveCardBoundMods.Add(entry.DirectoryName);
                    else _saveCardBoundMods.Remove(entry.DirectoryName);
                }
            }
            ImGui.EndChild();

            ImGui.Spacing();
            if (ImGui.Button("保存", new Vector2(Theme.Scale(88f), 0)) && !string.IsNullOrWhiteSpace(_saveCardName))
            {
                var raceCode = GetCurrentRaceCode() ?? string.Empty;
                var card = new CharacterCard
                {
                    Name = _saveCardName.Trim(),
                    RaceCode = raceCode,
                    RaceDisplayName = string.IsNullOrWhiteSpace(raceCode) ? string.Empty : RaceCatalog.GetRaceDisplayName(raceCode),
                    CustomizeJson = _appearance.CaptureCustomizeJson() ?? string.Empty,
                    IncludeHair = true,
                    BoundModDirs = _saveCardBoundMods.ToList(),
                };
                _config.CharacterCards.Add(card);
                _config.ActiveCharacterCardId = card.Id;
                _saveConfig();
                ShowToast($"已保存角色卡「{card.Name}」");
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openMergeModal) { ImGui.OpenPopup("合并为套装##MergeBundle"); _openMergeModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(380f, 160f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("合并为套装##MergeBundle", ImGuiWindowFlags.NoResize))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##MergeNameInput", ref _mergeName, 64);
            ImGui.Checkbox("合并后隐藏原单卡（不删文件）", ref _mergeHideOriginals);
            ImGui.Spacing();
            if (ImGui.Button("确认合并", new Vector2(Theme.Scale(100f), 0)) && !string.IsNullOrWhiteSpace(_mergeName))
            {
                _v3.MergeBundle(_mergeName.Trim(), _batchSelected, _mergeHideOriginals);
                _batchSelected.Clear();
                _batchMode = false;
                ShowToast($"已合并套装「{_mergeName.Trim()}」", true);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openExternalRestoreConfirm) { ImGui.OpenPopup("检测到 Glamourer 外部修改##ExtRestore"); _openExternalRestoreConfirm = false; }
        ImGui.SetNextWindowSize(Theme.Scale(420f, 165f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("检测到 Glamourer 外部修改##ExtRestore", ImGuiWindowFlags.NoResize))
        {
            ImGui.TextWrapped("你在试穿期间于 Glamourer 手动修改过外观。为防止覆盖你的新捏脸/修改，已暂停自动还原。");
            ImGui.Spacing();
            if (ImGui.Button("仍然强行还原", new Vector2(Theme.Scale(120f), 0)))
            {
                _wardrobe.RestoreBeforeWardrobe(out var fb, forceOverwriteExternal: true);
                ShowToast(fb);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("保留当前修改", new Vector2(Theme.Scale(120f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openRecycleModal) { ImGui.OpenPopup("已隐藏回收站##Recycle"); _openRecycleModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(480f, 380f), ImGuiCond.Appearing);
        bool recOpen = true;
        if (ImGui.BeginPopupModal("已隐藏回收站##Recycle", ref recOpen))
        {
            var hidden = _v3.State.HiddenModDirs.ToList();
            ImGui.BeginChild("##RecycleList", new Vector2(0, -Theme.Scale(40f)), true);
            if (hidden.Count == 0) ImGui.TextColored(Theme.ColMuted, "回收站为空。");
            foreach (var dir in hidden)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(dir);
                ImGui.SameLine(Math.Max(ImGui.GetCursorPosX() + Theme.Scale(12f), ImGui.GetContentRegionAvail().X - Theme.Scale(64f)));
                if (ImGui.Button($"恢复##rec_{dir}", new Vector2(Theme.Scale(60f), 0))) _v3.SetHidden(dir, false);
            }
            ImGui.EndChild();
            ImGui.Spacing();
            if (ImGui.Button("关闭", new Vector2(Theme.Scale(80f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openPresetsModal) { ImGui.OpenPopup("我的搭配##Presets"); _openPresetsModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(520f, 420f), ImGuiCond.Appearing);
        bool preOpen = true;
        if (ImGui.BeginPopupModal("我的搭配##Presets", ref preOpen))
        {
            ImGui.BeginChild("##PresetList", new Vector2(0, -Theme.Scale(40f)), true);
            if (_config.Presets.Count == 0) ImGui.TextColored(Theme.ColMuted, "还没有保存过搭配。试穿满意后可点底部「存为搭配」。");
            foreach (var preset in _config.Presets)
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSectionBg);
                ImGui.BeginChild($"##pcard_{preset.Id}", new Vector2(0, Theme.Scale(44f)), true, ImGuiWindowFlags.NoScrollbar);
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Theme.ColText, preset.Name);
                ImGui.SameLine(Math.Max(ImGui.GetCursorPosX() + Theme.Scale(12f), ImGui.GetWindowWidth() - Theme.Scale(96f)));
                ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColCyanSoft);
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColCyan);
                if (ImGui.Button($"穿戴##p_{preset.Id}", new Vector2(Theme.Scale(76f), 0)))
                {
                    _presetService.ApplyPreset(preset, out var fb);
                    ShowToast(fb);
                }
                ImGui.PopStyleColor(2);
                ImGui.EndChild();
                ImGui.PopStyleColor();
            }
            ImGui.EndChild();
            ImGui.Spacing();
            if (ImGui.Button("关闭", new Vector2(Theme.Scale(80f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

}
