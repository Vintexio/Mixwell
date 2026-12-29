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
        DrawSimplePopups();
    }

    private static string ExtractPenumbraParentFolder(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return string.Empty;
        var norm = rawPath.Replace('\\', '/').Trim('/');
        int lastSlash = norm.LastIndexOf('/');
        return lastSlash > 0 ? norm[..lastSlash] : string.Empty;
    }

    private void DrawImportModal()
    {
        if (_openImportModal)
        {
            ImGui.OpenPopup("从 Penumbra 收录##ImportModal");
            _openImportModal = false;
            _importPenumbraFolders = PenumbraSortOrderReader.ReadFromConfigDirectory(_penumbraConfigDir);
        }
        ImGui.SetNextWindowSize(Theme.Scale(880f, 600f), ImGuiCond.Appearing);
        bool open = true;
        if (!ImGui.BeginPopupModal("从 Penumbra 收录##ImportModal", ref open)) return;

        var all = _index.GetAllEntriesSnapshot();
        var notIncluded = all.Where(m => !_v3.State.WardrobeIncludedDirs.Contains(m.DirectoryName)).ToList();
        var wearable = notIncluded.Where(m => ModIndexService.IsGlamourerWearable(m) && !ModIndexService.IsPureWeaponMod(m)).ToList();
        int skippedCount = notIncluded.Count - wearable.Count;

        ImGui.TextColored(Theme.ColMuted, $"未收录 {notIncluded.Count} 个  ·  可试穿 {wearable.Count} 个  ·  自动跳过非穿搭/武器 {skippedCount} 个");
        ImGui.Spacing();

        // 顶部搜索与过滤行
        ImGui.SetNextItemWidth(Theme.Scale(260f));
        ImGui.InputTextWithHint("##ImportSearch", "搜索 Penumbra Mod 名称...", ref _importSearch, 128);
        ImGui.SameLine();
        ImGui.Checkbox("仅显示可试穿服装", ref _importWearableOnly);
        ImGui.SameLine();
        if (ImGui.Button(_importShowSkipped ? "收起说明" : "跳过说明")) _importShowSkipped = !_importShowSkipped;

        if (_importShowSkipped)
            ImGui.TextColored(Theme.ColMuted, $"自动跳过动作/音频/UI/特效/纯底模/纯武器共 {skippedCount} 个，取消勾选「仅显示可试穿服装」可手动强收。");

        // 部位筛选胶囊（不含武器）
        ImGui.Spacing();
        foreach (var (sKey, sLabel, _, _) in PrimarySlots)
        {
            bool activeSlot = _importSlotFilter == sKey;
            ImGui.PushStyleColor(ImGuiCol.Button, activeSlot ? Theme.ColCyanSoft : Theme.ColSectionBg);
            ImGui.PushStyleColor(ImGuiCol.Text, activeSlot ? Theme.ColGold : Theme.ColMuted);
            if (ImGui.SmallButton($"{sLabel}##imp_slot_{sKey}"))
                _importSlotFilter = sKey;
            ImGui.PopStyleColor(2);
            ImGui.SameLine(0, Theme.Scale(4f));
        }
        ImGui.NewLine();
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

        var candidates = basePool
            .Where(m =>
            {
                if (_importSelectedFolder == "__UNCAT__")
                    return string.IsNullOrEmpty(folderByMod[m.DirectoryName]);
                if (_importSelectedFolder != "__ALL__")
                {
                    var f = folderByMod[m.DirectoryName];
                    if (!(f.Equals(_importSelectedFolder, StringComparison.OrdinalIgnoreCase)
                          || f.StartsWith(_importSelectedFolder + "/", StringComparison.OrdinalIgnoreCase)))
                        return false;
                }
                return true;
            })
            .Where(m => _importSlotFilter == "all" || ModIndexService.IsVisibleInSlot(m, _importSlotFilter))
            .Where(m => string.IsNullOrWhiteSpace(_importSearch)
                || m.DisplayName.Contains(_importSearch, StringComparison.OrdinalIgnoreCase)
                || m.DirectoryName.Contains(_importSearch, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.LastWriteTimeUtc)
            .ToList();

        float bodyH = Math.Max(Theme.Scale(200f), ImGui.GetContentRegionAvail().Y - Theme.Scale(46f));
        float treeW = Theme.Scale(220f);

        // 左侧：Penumbra 真实虚拟文件夹树
        ImGui.BeginChild("##ImportFolderTree", new Vector2(treeW, bodyH), true);
        if (ImGui.Selectable($"全部文件夹##imp_all", _importSelectedFolder == "__ALL__"))
            _importSelectedFolder = "__ALL__";
        if (uncategorizedCount > 0 || !_importWearableOnly)
        {
            if (ImGui.Selectable($"未分类##imp_uncat", _importSelectedFolder == "__UNCAT__"))
                _importSelectedFolder = "__UNCAT__";
        }
        var sortedFolders = folderCounts.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var folderPath in sortedFolders)
        {
            if (_importWearableOnly && (!folderCounts.TryGetValue(folderPath, out var fc) || fc == 0))
                continue;
            int depth = folderPath.Count(c => c == '/');
            string leaf = depth > 0 ? folderPath[(folderPath.LastIndexOf('/') + 1)..] : folderPath;
            string indent = depth > 0 ? new string(' ', depth * 2) + "└ " : string.Empty;
            bool isSel = string.Equals(_importSelectedFolder, folderPath, StringComparison.OrdinalIgnoreCase);
            if (ImGui.Selectable($"{indent}{leaf}##imp_f_{folderPath}", isSel))
                _importSelectedFolder = folderPath;
        }
        ImGui.EndChild();

        ImGui.SameLine(0, Theme.Scale(8f));

        // 右侧：高对比勾选框 + 缩略图 + [Pen] 定位按钮
        ImGui.BeginChild("##ImportList", new Vector2(0, bodyH), true);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.18f, 0.18f, 0.21f, 1f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(0.26f, 0.25f, 0.29f, 1f));
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.ColGold);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Theme.ColGold);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);

        float rowH = Theme.Scale(44f);
        float thumbW = Theme.Scale(28f);
        float thumbH = Theme.Scale(36f);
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
                ImGui.SetCursorPosY(rowStartY + Theme.Scale(8f));
                if (ImGui.Checkbox("##chk", ref chk))
                {
                    if (chk) _importChecked.Add(mod.DirectoryName);
                    else _importChecked.Remove(mod.DirectoryName);
                }

                // 缩略图
                ImGui.SameLine(0, Theme.Scale(6f));
                ImGui.SetCursorPosY(rowStartY + Theme.Scale(4f));
                var pPaths = _previewCache.GetPreviewPaths(mod.DirectoryName);
                if (pPaths.Count == 0 && mod.DiscoveredEmbeddedImages.Count > 0)
                    _previewCache.EnsureEmbeddedThumbnailsAsync(mod.DirectoryName, mod.DiscoveredEmbeddedImages);
                var tex = pPaths.Count > 0 ? _coverCache.TryGetTexture(pPaths[0]) : null;
                var imgMin = ImGui.GetCursorScreenPos();
                var imgMax = imgMin + new Vector2(thumbW, thumbH);
                var rowDl = ImGui.GetWindowDrawList();
                if (tex != null)
                {
                    rowDl.AddImageRounded(tex.Handle, imgMin, imgMax, Vector2.Zero, Vector2.One, 0xFFFFFFFFu, Theme.Scale(4f));
                }
                else
                {
                    rowDl.AddRectFilled(imgMin, imgMax, Theme.HexToU32(0x232227, 0xFF), Theme.Scale(4f));
                    rowDl.AddRect(imgMin, imgMax, Theme.HexToU32(0xFFFFFF, 0x18), Theme.Scale(4f));
                }
                ImGui.Dummy(new Vector2(thumbW, thumbH));

                // 名称 + 日期
                ImGui.SameLine(0, Theme.Scale(8f));
                ImGui.SetCursorPosY(rowStartY + Theme.Scale(11f));
                float penBtnW = Theme.Scale(46f);
                float nameMaxW = Math.Max(Theme.Scale(80f), ImGui.GetContentRegionAvail().X - penBtnW - Theme.Scale(10f));
                ImGui.TextUnformatted(ModCardWidget.TruncateWithEllipsis($"{mod.DisplayName}  ({mod.LastWriteTimeUtc.ToLocalTime():MM-dd})", nameMaxW));

                // [Pen] 一键定位到 Penumbra
                if (_penumbra != null)
                {
                    ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - penBtnW);
                    ImGui.SetCursorPosY(rowStartY + Theme.Scale(9f));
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
                }
            });
            _v3.AcknowledgePenumbraDirs(all.Select(m => m.DirectoryName));
            _importChecked.Clear();
            ShowToast($"已收录 {toAdd.Count} 件衣服到衣橱", true);
            ImGui.CloseCurrentPopup();
        }
        ImGui.PopStyleColor(3);
        ImGui.SameLine();
        if (ImGui.Button("取消", new Vector2(Theme.Scale(72f), 0))) ImGui.CloseCurrentPopup();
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
