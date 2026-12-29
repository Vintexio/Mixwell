using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using ModAtlas.Core.Models;
using ModAtlas.Services;

namespace ModAtlas.UI;

/// <summary>
/// Mixwell 3.0 极简中文衣橱主窗口 — 角色画廊与搭配画廊（含左上角无框职业印记、全局优先与微调小圆点）。
/// </summary>
public sealed partial class MinimalWardrobeWindow
{
    private string? _activeBindPopoverPresetId;
    private string? _activeTweakPopoverPresetId;
    private string? _openCharDiffPopoverId;
    private string? _activeCharDiffPopoverId;
    private bool _openCharacterTweakPopover;

    private void DrawSavedGallery(float width, float height)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.Scale(14f, 12f));
        ImGui.BeginChild("##SavedGallery", new Vector2(width, height), false);
        bool characters = _activeGallery == "角色";
        if (characters)
        {
            if (ImGui.Button("+ 从 Glamourer 导入角色")) _openGlaImportModal = true;
            ImGui.SameLine(0, Theme.Scale(6f));
            if (ImGui.SmallButton("+ 保存当前角色"))
            {
                _saveCardName = _objectTable.LocalPlayer?.Name.TextValue ?? "新角色卡";
                _openSaveCardModal = true;
            }
        }
        else
        {
        }

        uint currentJob = _objectTable.LocalPlayer?.ClassJob.RowId ?? 0u;
        if (!characters)
        {
            var allPresets = _config.Presets ?? new List<ModPreset>();
            int boundCount = allPresets.Count(IsPresetBound);

            ImGui.SameLine(0, Theme.Scale(8f));
            bool allActive = !_outfitsBoundOnly;
            if (allActive) ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColCyanSoft);
            if (ImGui.SmallButton("全部")) _outfitsBoundOnly = false;
            if (allActive) ImGui.PopStyleColor();

            ImGui.SameLine(0, Theme.Scale(4f));
            bool boundActive = _outfitsBoundOnly;
            if (boundActive) ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColCyanSoft);
            if (ImGui.SmallButton($"已绑定 ({boundCount})")) _outfitsBoundOnly = true;
            if (boundActive) ImGui.PopStyleColor();

            var resident = _presetService.ResolvePresetForJob(currentJob);
            ImGui.SameLine(0, Theme.Scale(10f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(resident == null ? Theme.ColMuted : Theme.ColCyan, $"常驻：{resident?.Name ?? "无"}");

            ImGui.SameLine(0, Theme.Scale(8f));
            bool globalPrioActive = _config.GlobalBindingPriority;
            bool hasBoundPreset = allPresets.Any(IsPresetBound);
            bool showGlobalPriority = globalPrioActive || (resident != null && hasBoundPreset);
            if (showGlobalPriority && globalPrioActive) ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColCyanSoft);
            if (showGlobalPriority)
            {
                if (ImGui.SmallButton(globalPrioActive ? "全局优先 ●" : "全局优先"))
                {
                    _presetService.SetGlobalBindingPriority(!globalPrioActive, out var fb);
                    ShowToast(fb);
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("开启后全职业常驻临时压过各职业绑定，不删除原职业标记");
            }
            if (showGlobalPriority && globalPrioActive) ImGui.PopStyleColor();

            if (resident != null && !_presetService.IsWearingPreset(resident.Id))
            {
                ImGui.SameLine(0, Theme.Scale(6f));
                if (ImGui.SmallButton("还原常驻"))
                {
                    _presetService.RestoreBoundOutfitForCurrentJob(out var fb);
                    ShowToast(fb);
                }
            }
            ImGui.SameLine(0, Theme.Scale(10f));
            if (ImGui.SmallButton("+ 保存当前"))
            {
                ImGui.OpenPopup("##outfit_add_menu");
            }
            if (ImGui.BeginPopup("##outfit_add_menu"))
            {
                if (ImGui.MenuItem("保存当前搭配")) { _savePresetName = string.Empty; _openSavePresetModal = true; ImGui.CloseCurrentPopup(); }
                if (ImGui.MenuItem("从 Glamourer 导入搭配")) { _openGlaOutfitImportModal = true; ImGui.CloseCurrentPopup(); }
                ImGui.EndPopup();
            }
        }
        else
        {
            ImGui.SameLine(0, Theme.Scale(10f));
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.ColMuted, "点击切换角色 · 在 Penumbra 调好的底模与权重自动按角色记住");
        }
        ImGui.Spacing();

        float availW = Math.Max(Theme.Scale(200f), ImGui.GetContentRegionAvail().X);
        float gap = Theme.Scale(12f);
        int cols = Math.Max(2, (int)Math.Floor((availW + gap) / (Theme.Scale(184f) + gap)));
        float cardW = Math.Max(Theme.Scale(130f), (availW - gap * (cols - 1)) / cols);
        float cardH = cardW * 4f / 3f;

        if (characters)
        {
            if (!_defaultCardChecked)
            {
                _defaultCardChecked = true;
                if (_config.CharacterCards.Count == 0) _wardrobe.EnsureDefaultCharacterCardIfEmpty(_objectTable.LocalPlayer?.Name.TextValue);
            }
            var cards = _config.CharacterCards.ToList();
            if (cards.Count == 0)
            {
                ImGui.Spacing();
                ImGui.TextColored(Theme.ColMuted, "还没有角色卡，点击上方「+ 保存当前角色」创建第一张跨种族角色卡。");
            }
            for (int i = 0; i < cards.Count; i++)
            {
                var card = cards[i];
                if (i % cols != 0) ImGui.SameLine(0, gap);
                ImGui.PushID(card.Id);
                ImGui.BeginGroup();
                var cardMin = ImGui.GetCursorScreenPos();
                var coverTex = !string.IsNullOrWhiteSpace(card.CoverImagePath)
                    ? _coverCache.TryGetTexture(card.CoverImagePath)
                    : null;
                bool isActive = string.Equals(_config.ActiveCharacterCardId, card.Id, StringComparison.OrdinalIgnoreCase);
                var interaction = ModCardWidget.DrawModCard(new ModCardViewModel
                {
                    Id = card.Id,
                    Title = card.Name,
                    CoverTexture = coverTex,
                    IsWorn = isActive,
                    PlaceholderSubtext = string.IsNullOrWhiteSpace(card.Note)
                        ? card.RaceDisplayName
                        : $"{card.RaceDisplayName} · {card.Note}",
                }, cardW, cardH);
                var afterCardPos = ImGui.GetCursorScreenPos();
                bool charConsumed = false;
                if (isActive && _wardrobe.HasActiveCharacterTweak)
                {
                    var badgeSize = Theme.Scale(18f);
                    var radius = Theme.Scale(4f);
                    var p = cardMin + new Vector2(cardW - Theme.Scale(25f), Theme.Scale(7f));
                    ImGui.SetCursorScreenPos(p);
                    ImGui.InvisibleButton($"##char_tweak_{card.Id}", new Vector2(badgeSize, badgeSize));
                    bool hovered = ImGui.IsItemHovered();
                    var dl = ImGui.GetWindowDrawList();
                    var center = p + new Vector2(radius, radius);
                    dl.AddCircleFilled(center, Theme.Scale(hovered ? 8.5f : 7f), Theme.HexToU32(Theme.HexGold, hovered ? (byte)0x55 : (byte)0x30));
                    dl.AddCircleFilled(center, Theme.Scale(4f), Theme.HexToU32(Theme.HexGold, 0xFF));
                    if (hovered && ImGui.IsItemClicked()) { _openCharacterTweakPopover = true; charConsumed = true; }
                    ImGui.SetCursorScreenPos(afterCardPos);
                }
                bool charHoverConsumed = DrawCardHoverActions(
                    card.Id, cardMin, cardW, cardH, interaction.Hovered, !string.IsNullOrWhiteSpace(card.CoverImagePath), afterCardPos,
                    out bool charCapClick, out bool charPrevClick, out bool charMoreClick);
                if (charCapClick)
                {
                    CaptureCharacterCardCover(card);
                    charConsumed = true;
                }
                else if (charPrevClick)
                {
                    OpenHighResPreview(card.CoverImagePath);
                    charConsumed = true;
                }
                else if (charMoreClick)
                {
                    ImGui.OpenPopup($"##char_ctx_{card.Id}");
                    charConsumed = true;
                }
                if (interaction.CardClicked && !charConsumed && !charHoverConsumed)
                {
                    _wardrobe.SwitchCharacterCard(card, out var feedback);
                    ShowToast(feedback, false, 4);
                }
                if (ImGui.BeginPopupContextItem($"##char_ctx_{card.Id}"))
                {
                    if (ImGui.MenuItem("一键抓拍当前画面为封面"))
                        CaptureCharacterCardCover(card);
                    if (!string.IsNullOrWhiteSpace(card.CoverImagePath) && ImGui.MenuItem("查看高清大图"))
                        OpenHighResPreview(card.CoverImagePath);
                    ImGui.Separator();
                    if (ImGui.MenuItem($"查看已记底模 ({card.DiffMods.Count})"))
                        _openCharDiffPopoverId = card.Id;
                    if (isActive && _wardrobe.HasActiveCharacterTweak && ImGui.MenuItem("用当前发型/妆容更新此角色卡"))
                    {
                        _wardrobe.UpdateCharacterCardFromCurrent(card, out var fb);
                        ShowToast(fb);
                    }
                    if (ImGui.MenuItem("删除角色卡"))
                    {
                        _config.CharacterCards.RemoveAll(c => c.Id == card.Id);
                        if (string.Equals(_config.ActiveCharacterCardId, card.Id, StringComparison.OrdinalIgnoreCase))
                            _config.ActiveCharacterCardId = string.Empty;
                        _saveConfig();
                        ShowToast($"已删除角色卡「{card.Name}」");
                    }
                    ImGui.EndPopup();
                }
                ImGui.EndGroup();
                ImGui.PopID();
            }
            DrawCharacterDiffPopover();
            DrawCharacterTweakPopover();
        }
        else
        {
            var allPresets = (_config.Presets ?? new List<ModPreset>()).ToList();
            var visiblePresets = _outfitsBoundOnly
                ? allPresets.Where(IsPresetBound).ToList()
                : allPresets;

            if (visiblePresets.Count == 0)
            {
                ImGui.Spacing();
                ImGui.TextColored(Theme.ColMuted, _outfitsBoundOnly
                    ? "还没有已绑定的搭配，悬停搭配卡左上角即可一键绑定常驻或职业。"
                    : "还没有已保存的搭配，在衣橱试穿满意后点击「+ 保存当前搭配」。");
            }

            var resolvedResident = _presetService.ResolvePresetForJob(currentJob);
            for (int i = 0; i < visiblePresets.Count; i++)
            {
                var preset = visiblePresets[i];
                if (i % cols != 0) ImGui.SameLine(0, gap);
                ImGui.PushID(preset.Id);
                ImGui.BeginGroup();

                string? coverPath = string.IsNullOrWhiteSpace(preset.CoverImagePath) ? null : preset.CoverImagePath;
                var coverTex = !string.IsNullOrWhiteSpace(coverPath) ? _coverCache.TryGetTexture(coverPath) : null;

                var cardMin = ImGui.GetCursorScreenPos();
                bool isResident = resolvedResident != null
                    && string.Equals(resolvedResident.Id, preset.Id, StringComparison.OrdinalIgnoreCase);
                bool isWearing = _presetService.IsWearingPreset(preset.Id);

                var interaction = ModCardWidget.DrawModCard(new ModCardViewModel
                {
                    Id = preset.Id,
                    Title = preset.Name,
                    CoverTexture = coverTex,
                    IsWorn = isResident,
                    PlaceholderSubtext = string.IsNullOrWhiteSpace(preset.Note)
                        ? $"{preset.EnabledMods.Count} 件单品"
                        : preset.Note,
                }, cardW, cardH);
                var afterCardPos = ImGui.GetCursorScreenPos();

                bool badgeConsumed = DrawPresetBadges(preset, cardMin, cardW, cardH, isWearing, isResident, interaction.Hovered, afterCardPos);
                bool hoverConsumed = DrawCardHoverActions(
                    preset.Id, cardMin, cardW, cardH, interaction.Hovered, !string.IsNullOrWhiteSpace(coverPath), afterCardPos,
                    out bool presetCapClick, out bool presetPrevClick, out bool presetMoreClick);
                if (presetCapClick)
                {
                    CapturePresetCover(preset);
                }
                else if (presetPrevClick)
                {
                    OpenHighResPreview(coverPath);
                }
                else if (presetMoreClick)
                {
                    ImGui.OpenPopup($"##preset_ctx_{preset.Id}");
                }
                if (interaction.CardClicked && !badgeConsumed && !hoverConsumed)
                {
                    _presetService.ApplyPreset(preset, out var feedback);
                    ShowToast(feedback);
                }

                if (ImGui.BeginPopupContextItem($"##preset_ctx_{preset.Id}"))
                {
                    if (ImGui.MenuItem("一键抓拍当前画面为封面"))
                        CapturePresetCover(preset);
                    if (!string.IsNullOrWhiteSpace(coverPath) && ImGui.MenuItem("查看高清大图"))
                        OpenHighResPreview(coverPath);
                    ImGui.Separator();
                    if (ImGui.MenuItem("管理职业/职能绑定..."))
                        _openBindPopoverPresetId = preset.Id;
                    if (currentJob != 0)
                    {
                        var jobName = _index.Jobs?.GetJobName(currentJob) ?? $"职业 {currentJob}";
                        bool boundCurrent = preset.BoundJobIds?.Contains(currentJob) == true;
                        if (ImGui.MenuItem(boundCurrent ? $"取消绑定「{jobName}」" : $"绑定当前职业「{jobName}」"))
                        {
                            _presetService.ToggleJobBinding(preset, currentJob, out var fb);
                            ShowToast(fb);
                        }
                    }
                    bool boundAll = _presetService.IsBoundAllJobs(preset);
                    if (ImGui.MenuItem(boundAll ? "取消全职业常驻" : "设为全职业常驻"))
                    {
                        _presetService.ToggleAllJobsBinding(preset, out var fb);
                        ShowToast(fb);
                    }
                    ImGui.Separator();
                    if (ImGui.MenuItem("去 Glamourer 调色"))
                    {
                        if (!_presetService.IsWearingPreset(preset.Id)) _presetService.ApplyPreset(preset, out _);
                        try { _openGlamourerWindow?.Invoke(); } catch { }
                    }
                    if (preset.EnabledMods?.Count > 0 && ImGui.BeginMenu("在 Penumbra 定位衣服 Mod"))
                    {
                        foreach (var m in preset.EnabledMods)
                        {
                            if (m == null || string.IsNullOrWhiteSpace(m.ModDir)) continue;
                            if (ImGui.MenuItem(string.IsNullOrWhiteSpace(m.DisplayName) ? m.ModDir : m.DisplayName))
                                _penumbra?.TryOpenModInPenumbra(m.ModDir, m.DisplayName ?? string.Empty);
                        }
                        ImGui.EndMenu();
                    }
                    if (_presetService.HasUnsavedTweakDraft && ImGui.MenuItem("恢复上次未保存调色"))
                    {
                        _presetService.RestoreUnsavedTweakDraft(out var fb); ShowToast(fb);
                    }
                    ImGui.Separator();
                    if (ImGui.MenuItem("删除搭配"))
                    {
                        _config.Presets?.RemoveAll(p => p.Id == preset.Id);
                        _saveConfig();
                        ShowToast($"已删除搭配「{preset.Name}」");
                    }
                    ImGui.EndPopup();
                }

                ImGui.EndGroup();
                ImGui.PopID();
            }

            DrawPresetPopovers();
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    private void DrawCharacterDiffPopover()
    {
        if (_openCharDiffPopoverId != null)
        {
            _activeCharDiffPopoverId = _openCharDiffPopoverId;
            _openCharDiffPopoverId = null;
            ImGui.OpenPopup("##char_diff_pop");
        }
        if (!ImGui.BeginPopup("##char_diff_pop")) return;
        var card = _config.CharacterCards.FirstOrDefault(c => string.Equals(c.Id, _activeCharDiffPopoverId, StringComparison.OrdinalIgnoreCase));
        if (card != null)
        {
            ImGui.TextColored(Theme.ColCyan, $"「{card.Name}」已记底模 ({card.DiffMods.Count})");
            ImGui.Separator();
            if (card.DiffMods.Count == 0)
            {
                ImGui.TextColored(Theme.ColMuted, "尚未记录差异底模（切换后在 Penumbra 调整底模会自动记住）。");
            }
            else
            {
                foreach (var dm in card.DiffMods.ToList())
                {
                    ImGui.TextUnformatted($"{dm.DisplayName}  P{dm.Priority}  {(dm.Enabled ? "开" : "关")}");
                    ImGui.SameLine(0, Theme.Scale(8f));
                    if (ImGui.SmallButton($"×##{dm.ModDir}"))
                        _wardrobe.RemoveCharacterCardDiffMod(card, dm.ModDir);
                }
            }
        }
        ImGui.EndPopup();
    }

    private void DrawCharacterTweakPopover()
    {
        if (_openCharacterTweakPopover)
        {
            _openCharacterTweakPopover = false;
            ImGui.OpenPopup("##char_tweak_pop");
        }
        if (!ImGui.BeginPopup("##char_tweak_pop")) return;
        var card = (_config.CharacterCards ?? new List<CharacterCard>()).FirstOrDefault(c => string.Equals(c.Id, _config.ActiveCharacterCardId, StringComparison.OrdinalIgnoreCase));
        if (card != null)
        {
            if (ImGui.Button("更新到此角色卡（存新发型/妆容）", Theme.Scale(220f, 0f)))
            {
                _wardrobe.UpdateCharacterCardFromCurrent(card, out var fb);
                ShowToast(fb);
                ImGui.CloseCurrentPopup();
            }
            if (ImGui.Button("还原角色卡原发型/妆容", Theme.Scale(220f, 0f)))
            {
                _wardrobe.RevertActiveCharacterTweaks(out var fb);
                ShowToast(fb);
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.EndPopup();
    }

    private void CapturePresetCover(ModPreset preset)
    {
        if (!string.IsNullOrWhiteSpace(preset.CoverImagePath)) _coverCache.Invalidate(preset.CoverImagePath);
        if (_previewCache.TryCaptureGameWindowCenter($"preset_{preset.Id}", out var savedPath, PreviewCacheService.FullSlotTag, out var fail))
        {
            if (string.IsNullOrWhiteSpace(savedPath)) { ShowToast("未能生成搭配封面。", false, 3); return; }
            preset.CoverImagePath = savedPath;
            _coverCache.Invalidate(savedPath);
            _saveConfig();
            ShowToast($"已更新「{preset.Name}」封面");
        }
        else ShowToast($"抓拍失败：{fail}");
    }

    private void CaptureCharacterCardCover(CharacterCard card)
    {
        if (!string.IsNullOrWhiteSpace(card.CoverImagePath)) _coverCache.Invalidate(card.CoverImagePath);
        if (_previewCache.TryCaptureGameWindowCenter($"char_{card.Id}", out var savedPath, PreviewCacheService.FullSlotTag, out var fail))
        {
            if (string.IsNullOrWhiteSpace(savedPath)) { ShowToast("未能生成角色卡封面。", false, 3); return; }
            card.CoverImagePath = savedPath;
            _coverCache.Invalidate(savedPath);
            _saveConfig();
            ShowToast($"已更新「{card.Name}」封面");
        }
        else ShowToast($"抓拍失败：{fail}");
    }

    private bool DrawCardHoverActions(
        string id,
        Vector2 cardMin,
        float cardW,
        float cardH,
        bool cardHovered,
        bool hasCover,
        Vector2 afterCardPos,
        out bool captureClicked,
        out bool previewClicked,
        out bool moreClicked)
    {
        captureClicked = false;
        previewClicked = false;
        moreClicked = false;

        float btnSize = Theme.Scale(24f);
        float gap = Theme.Scale(5f);
        int count = hasCover ? 3 : 2;
        float totalW = count * btnSize + (count - 1) * gap;
        float startX = cardMin.X + cardW - totalW - Theme.Scale(7f);
        float y = cardMin.Y + cardH - Theme.Scale(52f);

        var mouse = ImGui.GetMousePos();
        bool inCard = mouse.X >= cardMin.X && mouse.X <= cardMin.X + cardW
            && mouse.Y >= cardMin.Y && mouse.Y <= cardMin.Y + cardH;
        if (!cardHovered && !inCard) return false;

        bool consumed = false;
        var dl = ImGui.GetWindowDrawList();
        float curX = startX;

        bool DrawIconBtn(string suffix, FontAwesomeIcon icon, string tip)
        {
            var p = new Vector2(curX, y);
            curX += btnSize + gap;
            ImGui.SetCursorScreenPos(p);
            ImGui.InvisibleButton($"##hov_{suffix}_{id}", new Vector2(btnSize, btnSize));
            bool hov = ImGui.IsItemHovered();
            bool clk = hov && ImGui.IsItemClicked(ImGuiMouseButton.Left);
            if (hov)
            {
                consumed = true;
                ImGui.SetTooltip(tip);
            }
            var center = p + new Vector2(btnSize * 0.5f, btnSize * 0.5f);
            dl.AddCircleFilled(center, btnSize * 0.5f, hov ? Theme.HexToU32(0x1E1D24, 0xEE) : Theme.HexToU32(0x141318, 0xCC));
            dl.AddCircle(center, btnSize * 0.5f, hov ? Theme.HexToU32(Theme.HexGold, 0xE0) : Theme.HexToU32(0xFFFFFF, 0x35), 0, 1f);
            ImGui.PushFont(UiBuilder.IconFont);
            var glyph = icon.ToIconString();
            var gs = ImGui.CalcTextSize(glyph);
            dl.AddText(center - gs * 0.5f, hov ? Theme.HexToU32(Theme.HexGold, 0xFF) : Theme.HexToU32(0xF5EFE6, 0xE6), glyph);
            ImGui.PopFont();
            return clk;
        }

        captureClicked = DrawIconBtn("cap", FontAwesomeIcon.Camera, "一键抓拍当前画面为封面");
        if (hasCover) previewClicked = DrawIconBtn("zoom", FontAwesomeIcon.SearchPlus, "查看高清大图");
        moreClicked = DrawIconBtn("more", FontAwesomeIcon.EllipsisH, "更多操作");

        ImGui.SetCursorScreenPos(afterCardPos);
        return consumed || captureClicked || previewClicked || moreClicked;
    }

    private bool IsPresetBound(ModPreset preset)
        => _presetService.IsBoundAllJobs(preset)
           || (preset.BoundJobIds?.Count > 0)
           || (preset.BoundRoleGroups?.Count > 0);

    private bool DrawPresetBadges(
        ModPreset preset,
        Vector2 cardMin,
        float cardW,
        float cardH,
        bool isWearing,
        bool isResident,
        bool cardHovered,
        Vector2 afterCardPos)
    {
        var dl = ImGui.GetWindowDrawList();
        bool consumed = false;
        bool anyBadgeHovered = false;

        bool boundAll = _presetService.IsBoundAllJobs(preset);
        bool suppressed = _config.GlobalBindingPriority && _presetService.GetPresetBoundToAllJobs() != null;

        var badges = new List<(string Kind, uint JobId, string Role, string Label)>();
        if (boundAll)
            badges.Add(("all", 0u, string.Empty, "全职业常驻"));
        foreach (var r in preset.BoundRoleGroups ?? new List<string>())
        {
            if (!string.Equals(r, JobCatalog.AllRoleGroup, StringComparison.OrdinalIgnoreCase))
                badges.Add(("role", 0u, r, RoleFullName(r)));
        }
        foreach (var j in preset.BoundJobIds ?? new List<uint>())
            badges.Add(("job", j, string.Empty, _index.Jobs?.GetJobName(j) ?? j.ToString()));

        bool hasOverflow = badges.Count > 3;
        int directCount = hasOverflow ? 2 : badges.Count;
        int overflowCount = hasOverflow ? badges.Count - 2 : 0;
        int slotsRendered = directCount + (hasOverflow ? 1 : 0);

        Vector2 startPos = cardMin + Theme.Scale(7f, 7f);
        float badgeSize = Theme.Scale(20f);
        float badgeStep = Theme.Scale(22f);
        float radius = badgeSize * 0.5f;
        uint darkGlass = Theme.HexToU32(0x141318, 0xCC);
        uint subtleBorder = Theme.HexToU32(0xFFFFFF, 0x26);

        for (int i = 0; i < directCount; i++)
        {
            var b = badges[i];
            Vector2 p = startPos + new Vector2(badgeStep * i, 0f);
            Vector2 center = p + new Vector2(radius, radius);

            ImGui.SetCursorScreenPos(p);
            ImGui.InvisibleButton($"##badge_{preset.Id}_{i}", new Vector2(badgeSize, badgeSize));
            bool hov = ImGui.IsItemHovered();
            bool clicked = hov && ImGui.IsItemClicked();
            anyBadgeHovered |= hov;

            dl.AddCircleFilled(center, radius, darkGlass);
            dl.AddCircle(center, radius, hov ? Theme.HexToU32(Theme.HexGold, 0xF0) : subtleBorder, 0, 1f);

            bool isSuppressedBadge = suppressed && b.Kind != "all";
            if (hov && b.Kind != "all")
            {
                DrawCenteredIcon(dl, center, FontAwesomeIcon.Times, Theme.HexToU32(Theme.HexGold, 0xFF));
            }
            else if (b.Kind == "all")
            {
                DrawCenteredIcon(dl, center, FontAwesomeIcon.Thumbtack, Theme.HexToU32(Theme.HexGold, 0xFF));
            }
            else if (b.Kind == "job")
            {
                var tex = _coverCache.TryGetGameIcon(62800u + b.JobId);
                uint tint = Theme.HexToU32(Theme.HexCyan, isSuppressedBadge ? (byte)0x55 : (byte)0xF0);
                if (tex != null && tex.TryGetWrap(out var wrap, out _))
                {
                    float pad = Theme.Scale(3.5f);
                    dl.AddImage(wrap.Handle, p + new Vector2(pad, pad), p + new Vector2(badgeSize - pad, badgeSize - pad), Vector2.Zero, Vector2.One, tint);
                }
                else
                {
                    var abbr = _index.Jobs?.GetAbbreviation(b.JobId) ?? b.JobId.ToString();
                    DrawCenteredText(dl, center, abbr.Length > 2 ? abbr[..2] : abbr, tint);
                }
            }
            else
            {
                uint tint = RoleMorandiColor(b.Role, isSuppressedBadge ? (byte)0x55 : (byte)0xF0);
                var roleTex = _coverCache.TryGetGameIcon(RoleIconId(b.Role));
                if (roleTex != null && roleTex.TryGetWrap(out var roleWrap, out _))
                    dl.AddImage(roleWrap.Handle, p, p + new Vector2(badgeSize, badgeSize), Vector2.Zero, Vector2.One, tint);
                else
                    DrawCenteredText(dl, center, b.Role[..1], tint);
            }

            if (hov)
            {
                string tip = b.Kind == "all"
                    ? "全职业常驻 · 点击取消"
                    : isSuppressedBadge
                        ? $"{b.Label}（已被全局优先暂时压制）· 点击取消"
                        : $"{b.Label} · 点击取消绑定";
                ImGui.SetTooltip(tip);
            }

            if (clicked)
            {
                if (b.Kind == "all")
                {
                    _presetService.ToggleAllJobsBinding(preset, out var fb);
                    ShowToast(fb);
                }
                else if (b.Kind == "job")
                {
                    _presetService.ToggleJobBinding(preset, b.JobId, out var fb);
                    ShowToast(fb);
                }
                else
                {
                    _presetService.ToggleRoleBinding(preset, b.Role, out var fb);
                    ShowToast(fb);
                }
                consumed = true;
            }
        }

        if (hasOverflow)
        {
            Vector2 p = startPos + new Vector2(badgeStep * directCount, 0f);
            Vector2 center = p + new Vector2(radius, radius);
            ImGui.SetCursorScreenPos(p);
            ImGui.InvisibleButton($"##overflow_{preset.Id}", new Vector2(badgeSize, badgeSize));
            bool hov = ImGui.IsItemHovered();
            anyBadgeHovered |= hov;

            dl.AddCircleFilled(center, radius, darkGlass);
            dl.AddCircle(center, radius, hov ? Theme.HexToU32(Theme.HexGold, 0xF0) : subtleBorder, 0, 1f);
            DrawCenteredText(dl, center, $"+{overflowCount}", Theme.HexToU32(Theme.HexCyan, 0xFF));

            if (hov) ImGui.SetTooltip($"还有 {overflowCount} 个职业/职能绑定 · 点击管理");
            if (hov && ImGui.IsItemClicked())
            {
                _openBindPopoverPresetId = preset.Id;
                consumed = true;
            }
        }

        // 悬停卡片或徽章时显示 ☆（未设为全局常驻）与 +（多选面板）
        if (cardHovered || anyBadgeHovered)
        {
            int nextSlot = slotsRendered;
            if (!boundAll)
            {
                Vector2 p = startPos + new Vector2(badgeStep * nextSlot, 0f);
                if (DrawCircleIconButton(dl, p, badgeSize, $"##alljobs_{preset.Id}", FontAwesomeIcon.Thumbtack, Theme.HexToU32(Theme.HexGold, 0x88), "设为全职业常驻", out bool allHov))
                {
                    _presetService.ToggleAllJobsBinding(preset, out var fb);
                    ShowToast(fb);
                    consumed = true;
                }
                anyBadgeHovered |= allHov;
                nextSlot++;
            }

            Vector2 plusPos = startPos + new Vector2(badgeStep * nextSlot, 0f);
            if (DrawCircleIconButton(dl, plusPos, badgeSize, $"##plus_{preset.Id}", FontAwesomeIcon.Plus, Theme.HexToU32(Theme.HexCyan, 0xD0), "管理职业/职能绑定", out bool plusHov))
            {
                _openBindPopoverPresetId = preset.Id;
                consumed = true;
            }
            anyBadgeHovered |= plusHov;
        }

        // 试穿中标记（仅当当前穿着此搭配，但此搭配不是当前职业的常驻搭配）
        if (isWearing && !isResident)
        {
            var pillText = "试穿中";
            var textSz = ImGui.CalcTextSize(pillText);
            float pillW = textSz.X + Theme.Scale(12f);
            float pillH = Theme.Scale(18f);
            Vector2 p = cardMin + new Vector2(cardW - pillW - Theme.Scale(7f), cardH - pillH - Theme.Scale(34f));
            dl.AddRectFilled(p, p + new Vector2(pillW, pillH), darkGlass, Theme.Scale(9f));
            dl.AddRect(p, p + new Vector2(pillW, pillH), subtleBorder, Theme.Scale(9f));
            dl.AddText(p + new Vector2((pillW - textSz.X) * 0.5f, (pillH - textSz.Y) * 0.5f), Theme.HexToU32(Theme.HexCyan, 0xE8), pillText);
        }

        // 右上角微调小圆点（仅当正在穿此搭配且在 Gla/Pen 里做过染色或变体改动）
        if (isWearing && _presetService.HasActivePresetTweak)
        {
            Vector2 p = cardMin + new Vector2(cardW - Theme.Scale(25f), Theme.Scale(7f));
            Vector2 center = p + new Vector2(radius, radius);
            ImGui.SetCursorScreenPos(p);
            ImGui.InvisibleButton($"##tweak_{preset.Id}", new Vector2(badgeSize, badgeSize));
            bool hov = ImGui.IsItemHovered();

            dl.AddCircleFilled(center, Theme.Scale(hov ? 8.5f : 7f), Theme.HexToU32(Theme.HexGold, hov ? (byte)0x55 : (byte)0x30));
            dl.AddCircleFilled(center, Theme.Scale(4f), Theme.HexToU32(Theme.HexGold, 0xFF));

            if (hov) ImGui.SetTooltip("相对此搭配有染色或变体改动，点击存回或还原");
            if (hov && ImGui.IsItemClicked())
            {
                _openTweakPopoverPresetId = preset.Id;
                consumed = true;
            }
        }

        ImGui.SetCursorScreenPos(afterCardPos);
        return consumed;
    }

    private static bool DrawCircleIconButton(
        ImDrawListPtr dl,
        Vector2 p,
        float size,
        string id,
        FontAwesomeIcon icon,
        uint iconColor,
        string tooltip,
        out bool hovered)
    {
        float radius = size * 0.5f;
        Vector2 center = p + new Vector2(radius, radius);

        ImGui.SetCursorScreenPos(p);
        ImGui.InvisibleButton(id, new Vector2(size, size));
        hovered = ImGui.IsItemHovered();
        bool clicked = hovered && ImGui.IsItemClicked();

        dl.AddCircleFilled(center, radius, Theme.HexToU32(0x141318, hovered ? (byte)0xE0 : (byte)0xA8));
        dl.AddCircle(center, radius, hovered ? Theme.HexToU32(Theme.HexGold, 0xE8) : Theme.HexToU32(0xFFFFFF, 0x26), 0, 1f);
        DrawCenteredIcon(dl, center, icon, hovered ? Theme.HexToU32(Theme.HexGold, 0xFF) : iconColor);

        if (hovered) ImGui.SetTooltip(tooltip);
        return clicked;
    }

    private static void DrawCenteredIcon(ImDrawListPtr dl, Vector2 center, FontAwesomeIcon icon, uint color)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        var s = icon.ToIconString();
        var sz = ImGui.CalcTextSize(s);
        dl.AddText(center - sz * 0.5f, color, s);
        ImGui.PopFont();
    }

    private static void DrawCenteredText(ImDrawListPtr dl, Vector2 center, string text, uint color)
    {
        var sz = ImGui.CalcTextSize(text);
        dl.AddText(center - sz * 0.5f, color, text);
    }

    private static uint RoleIconId(string role) => role switch
    {
        "Tank" => 62581u, "Healer" => 62582u, "Melee" => 62584u, "Ranged" => 62585u,
        "Caster" => 62586u, "Crafter" => 62108u, "Gatherer" => 62116u, _ => 0u,
    };

    private static string RoleFullName(string role) => role switch
    {
        "Tank" => "防护职业",
        "Healer" => "治疗职业",
        "Melee" => "近战输出",
        "Ranged" => "远程物理",
        "Caster" => "远程魔法",
        "Crafter" => "能工巧匠",
        "Gatherer" => "大地使者",
        _ => role,
    };

    private static uint RoleMorandiColor(string role, byte alpha) => role switch
    {
        "Tank" => Theme.HexToU32(0x7EA4C8, alpha),
        "Healer" => Theme.HexToU32(0x88B89A, alpha),
        "Melee" => Theme.HexToU32(0xC98484, alpha),
        "Ranged" => Theme.HexToU32(0xC9987A, alpha),
        "Caster" => Theme.HexToU32(0xA68EC9, alpha),
        "Crafter" => Theme.HexToU32(0xC4B084, alpha),
        "Gatherer" => Theme.HexToU32(0x9BB084, alpha),
        _ => Theme.HexToU32(Theme.HexCyan, alpha),
    };

    private void DrawPresetPopovers()
    {
        if (_openBindPopoverPresetId != null)
        {
            _activeBindPopoverPresetId = _openBindPopoverPresetId;
            _openBindPopoverPresetId = null;
            ImGui.OpenPopup("##bind_pop");
        }

        if (ImGui.BeginPopup("##bind_pop"))
        {
            var target = (_config.Presets ?? new List<ModPreset>())
                .FirstOrDefault(p => string.Equals(p.Id, _activeBindPopoverPresetId, StringComparison.OrdinalIgnoreCase));
            if (target != null)
            {
                ImGui.TextColored(Theme.ColCyan, target.Name);
                ImGui.SameLine(0, Theme.Scale(10f));
                bool isAll = _presetService.IsBoundAllJobs(target);
                if (isAll) ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColCyanSoft);
                if (ImGui.SmallButton(isAll ? "全局常驻 ✓" : "设为全局常驻"))
                {
                    _presetService.ToggleAllJobsBinding(target, out var fb);
                    ShowToast(fb);
                }
                if (isAll) ImGui.PopStyleColor();

                ImGui.SameLine(0, Theme.Scale(6f));
                if (ImGui.SmallButton("清空绑定"))
                {
                    _presetService.SetPresetBindings(target, new List<uint>(), new List<string>(), out var fb);
                    ShowToast(fb);
                }
                ImGui.Separator();
                ImGui.Spacing();

                // 4 行极简多选矩阵：行首职能总开关 + 单色职业剪影
                // 第 1 行：坦 + 治
                DrawRoleAndJobGroup(target, "Tank", new uint[] { 19, 21, 32, 37 });
                ImGui.SameLine(0, Theme.Scale(10f));
                DrawRoleAndJobGroup(target, "Healer", new uint[] { 24, 28, 33, 40 });

                // 第 2 行：近战
                DrawRoleAndJobGroup(target, "Melee", new uint[] { 20, 22, 30, 34, 39, 41 });

                // 第 3 行：远敏 + 法系
                DrawRoleAndJobGroup(target, "Ranged", new uint[] { 23, 31, 38 });
                ImGui.SameLine(0, Theme.Scale(10f));
                DrawRoleAndJobGroup(target, "Caster", new uint[] { 25, 27, 35, 42, 36 });

                // 第 4 行：生产 + 采集
                DrawRoleAndJobGroup(target, "Crafter", new uint[] { 8, 9, 10, 11, 12, 13, 14, 15 });
                ImGui.SameLine(0, Theme.Scale(10f));
                DrawRoleAndJobGroup(target, "Gatherer", new uint[] { 16, 17, 18 });
            }
            ImGui.EndPopup();
        }

        if (_openTweakPopoverPresetId != null)
        {
            _activeTweakPopoverPresetId = _openTweakPopoverPresetId;
            _openTweakPopoverPresetId = null;
            ImGui.OpenPopup("##tweak_pop");
        }

        if (ImGui.BeginPopup("##tweak_pop"))
        {
            var target = (_config.Presets ?? new List<ModPreset>())
                .FirstOrDefault(p => string.Equals(p.Id, _activeTweakPopoverPresetId, StringComparison.OrdinalIgnoreCase));
            if (target != null)
            {
                ImGui.TextColored(Theme.ColMuted, $"「{target.Name}」有未保存的微调");
                ImGui.Spacing();
                if (ImGui.Button("覆写保存到此搭配", Theme.Scale(170f, 0f)))
                {
                    _presetService.OverwritePresetFromCurrent(target, out var fb);
                    ShowToast(fb);
                    ImGui.CloseCurrentPopup();
                }
                if (ImGui.Button("另存为新配色", Theme.Scale(170f, 0f)))
                {
                    _presetService.SaveCurrentAsColorVariant(target, out var fb);
                    ShowToast(fb);
                    ImGui.CloseCurrentPopup();
                }
                if (ImGui.Button("丢弃改动并还原原版", Theme.Scale(170f, 0f)))
                {
                    _presetService.RevertActivePresetTweaks(out var fb);
                    ShowToast(fb);
                    ImGui.CloseCurrentPopup();
                }
                if (ImGui.SmallButton("去 Glamourer 调色"))
                {
                    try { _openGlamourerWindow?.Invoke(); } catch { }
                }
            }
            ImGui.EndPopup();
        }
    }

    private void DrawRoleAndJobGroup(ModPreset preset, string role, uint[] jobs)
    {
        ImGui.BeginGroup();
        ImGui.PushID(role);
        DrawRoleToggleCell(preset, role);
        foreach (var j in jobs)
        {
            ImGui.SameLine(0, Theme.Scale(3f));
            DrawJobToggleCell(preset, j);
        }
        ImGui.PopID();
        ImGui.EndGroup();
    }

    private void DrawRoleToggleCell(ModPreset preset, string role)
    {
        float size = Theme.Scale(24f);
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        bool boundHere = preset.BoundRoleGroups?.Any(g => string.Equals(g, role, StringComparison.OrdinalIgnoreCase)) == true;
        var owner = !boundHere ? _presetService.GetPresetBoundToRole(role) : null;

        ImGui.InvisibleButton($"##role_{role}", new Vector2(size, size));
        bool hov = ImGui.IsItemHovered();
        bool clicked = hov && ImGui.IsItemClicked();

        uint bg = boundHere
            ? Theme.HexToU32(Theme.HexCyanSoft, 0xF0)
            : hov ? Theme.HexToU32(Theme.HexCyanHover, 0xD0) : Theme.HexToU32(0x1E1D24, 0xCC);
        uint border = boundHere
            ? Theme.HexToU32(Theme.HexGold, 0xFF)
            : hov ? Theme.HexToU32(Theme.HexCyan, 0xB0) : Theme.HexToU32(0xFFFFFF, 0x20);
        dl.AddRectFilled(p, p + new Vector2(size, size), bg, Theme.Scale(5f));
        dl.AddRect(p, p + new Vector2(size, size), border, Theme.Scale(5f));
        var roleTex = _coverCache.TryGetGameIcon(RoleIconId(role));
        if (roleTex != null && roleTex.TryGetWrap(out var roleWrap, out _))
        {
            float pad = Theme.Scale(3.5f);
            dl.AddImage(roleWrap.Handle, p + new Vector2(pad, pad), p + new Vector2(size - pad, size - pad), Vector2.Zero, Vector2.One, boundHere ? 0xFFFFFFFF : 0xB5FFFFFF);
        }

        if (owner != null)
            dl.AddCircleFilled(p + new Vector2(size - Theme.Scale(4f), Theme.Scale(4f)), Theme.Scale(2.5f), Theme.HexToU32(Theme.HexGold, 0xE0));

        if (hov)
        {
            var name = RoleFullName(role);
            ImGui.SetTooltip(boundHere
                ? $"{name} · 点击取消绑定"
                : owner != null
                    ? $"{name}（当前绑在「{owner.Name}」，点击迁移至此）"
                    : $"{name} · 点击绑定整组职能");
        }

        if (clicked)
        {
            _presetService.ToggleRoleBinding(preset, role, out var fb);
            ShowToast(fb);
        }
    }

    private void DrawJobToggleCell(ModPreset preset, uint jobId)
    {
        float size = Theme.Scale(24f);
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        bool boundHere = preset.BoundJobIds?.Contains(jobId) == true;
        var owner = !boundHere ? _presetService.GetPresetBoundToJob(jobId) : null;

        ImGui.InvisibleButton($"##job_{jobId}", new Vector2(size, size));
        bool hov = ImGui.IsItemHovered();
        bool clicked = hov && ImGui.IsItemClicked();

        uint bg = boundHere
            ? Theme.HexToU32(Theme.HexCyanSoft, 0xF0)
            : hov ? Theme.HexToU32(Theme.HexCyanHover, 0xD0) : Theme.HexToU32(0x18171D, 0xAA);
        uint border = boundHere
            ? Theme.HexToU32(Theme.HexGold, 0xFF)
            : hov ? Theme.HexToU32(Theme.HexCyan, 0x90) : Theme.HexToU32(0xFFFFFF, 0x16);
        dl.AddRectFilled(p, p + new Vector2(size, size), bg, Theme.Scale(5f));
        dl.AddRect(p, p + new Vector2(size, size), border, Theme.Scale(5f));

        uint tint = boundHere
            ? Theme.HexToU32(Theme.HexGold, 0xFF)
            : hov ? Theme.HexToU32(Theme.HexCyan, 0xF0) : Theme.HexToU32(Theme.HexText, 0xB8);

        var tex = _coverCache.TryGetGameIcon(62100u + jobId) ?? _coverCache.TryGetGameIcon(62800u + jobId);
        if (tex != null && tex.TryGetWrap(out var wrap, out _))
        {
            float pad = Theme.Scale(3.5f);
            dl.AddImage(wrap.Handle, p + new Vector2(pad, pad), p + new Vector2(size - pad, size - pad), Vector2.Zero, Vector2.One, tint);
        }
        else
        {
            var abbr = _index.Jobs?.GetAbbreviation(jobId) ?? jobId.ToString();
            DrawCenteredText(dl, p + new Vector2(size * 0.5f, size * 0.5f), abbr.Length > 2 ? abbr[..2] : abbr, tint);
        }

        if (owner != null)
            dl.AddCircleFilled(p + new Vector2(size - Theme.Scale(4f), Theme.Scale(4f)), Theme.Scale(2.5f), Theme.HexToU32(Theme.HexGold, 0xE0));

        if (hov)
        {
            var name = _index.Jobs?.GetJobName(jobId) ?? $"职业 {jobId}";
            ImGui.SetTooltip(boundHere
                ? $"{name} · 点击取消绑定"
                : owner != null
                    ? $"{name}（当前绑在「{owner.Name}」，点击迁移至此）"
                    : $"{name} · 点击绑定");
        }

        if (clicked)
        {
            _presetService.ToggleJobBinding(preset, jobId, out var fb);
            ShowToast(fb);
        }
    }
}
