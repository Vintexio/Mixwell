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
    private void DrawSavedGallery(float width, float height)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.Scale(14f, 12f));
        ImGui.BeginChild("##SavedGallery", new Vector2(width, height), false);
        bool characters = _activeGallery == "角色";
        if (ImGui.Button(characters ? "+ 保存当前角色" : "+ 保存当前搭配"))
        {
            if (characters) { _saveCardName = _objectTable.LocalPlayer?.Name.TextValue ?? "新角色卡"; _openSaveCardModal = true; }
            else { _savePresetName = string.Empty; _openSavePresetModal = true; }
        }
        ImGui.SameLine(0, Theme.Scale(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.ColMuted, characters ? "点击角色卡切换 500 层底模并保留身上服装" : "点击搭配卡一键换上整套穿搭");
        ImGui.Spacing();

        float availW = Math.Max(Theme.Scale(200f), ImGui.GetContentRegionAvail().X);
        float gap = Theme.Scale(12f);
        int cols = Math.Max(2, (int)Math.Floor((availW + gap) / (Theme.Scale(184f) + gap)));
        float cardW = Math.Max(Theme.Scale(130f), (availW - gap * (cols - 1)) / cols);
        float cardH = cardW * 4f / 3f;

        if (characters)
        {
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
                if (interaction.CardClicked)
                {
                    _config.ActiveCharacterCardId = card.Id;
                    _saveConfig();
                    if (!string.IsNullOrWhiteSpace(card.CustomizeJson))
                        _appearance.ApplyCustomizeJson(card.CustomizeJson, card.IncludeHair);
                    _wardrobe.ApplyCharacterCardBaseLayer(card.BoundModDirs, null, out var feedback);
                    ShowToast(feedback, false, 4);
                }
                if (ImGui.BeginPopupContextItem($"##char_ctx_{card.Id}"))
                {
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
        }
        else
        {
            var presets = _config.Presets.ToList();
            if (presets.Count == 0)
            {
                ImGui.Spacing();
                ImGui.TextColored(Theme.ColMuted, "还没有已保存的搭配，在衣橱试穿满意后点击「保存当前搭配」。");
            }
            for (int i = 0; i < presets.Count; i++)
            {
                var preset = presets[i];
                if (i % cols != 0) ImGui.SameLine(0, gap);
                ImGui.PushID(preset.Id);
                ImGui.BeginGroup();
                string? coverPath = null;
                var firstModDir = preset.EnabledMods.FirstOrDefault()?.ModDir;
                if (!string.IsNullOrWhiteSpace(firstModDir))
                {
                    var paths = _previewCache.GetPreviewPaths(firstModDir);
                    if (paths.Count > 0) coverPath = paths[0];
                }
                var coverTex = !string.IsNullOrWhiteSpace(coverPath) ? _coverCache.TryGetTexture(coverPath) : null;
                var interaction = ModCardWidget.DrawModCard(new ModCardViewModel
                {
                    Id = preset.Id,
                    Title = preset.Name,
                    CoverTexture = coverTex,
                    PlaceholderSubtext = string.IsNullOrWhiteSpace(preset.Note)
                        ? $"{preset.EnabledMods.Count} 件单品"
                        : preset.Note,
                }, cardW, cardH);
                if (interaction.CardClicked)
                {
                    _presetService.ApplyPreset(preset, out var feedback);
                    ShowToast(feedback);
                }
                if (ImGui.BeginPopupContextItem($"##preset_ctx_{preset.Id}"))
                {
                    if (ImGui.MenuItem("删除搭配"))
                    {
                        _config.Presets.RemoveAll(p => p.Id == preset.Id);
                        _saveConfig();
                        ShowToast($"已删除搭配「{preset.Name}」");
                    }
                    ImGui.EndPopup();
                }
                ImGui.EndGroup();
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

}
