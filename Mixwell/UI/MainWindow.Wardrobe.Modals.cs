using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using ModAtlas.Core.Models;
using ModAtlas.Services;

namespace ModAtlas.UI;

// ModAtlas Stage 2：衣橱工作区模式切换、外观弹层、子选项抽屉、备注/重命名/绑定职业/保存弹窗、身上生效清单与 Lightbox 调度。
public sealed partial class MainWindow
{
    // 0 = 时尚衣橱（默认侧边竖版），2 = 自动提权；其他值一律归回 0
    private int _workspaceMode = 0;

    private bool _openAppearancePopup;
    private bool _openWornPreviewPopup;
    // 👠 高跟快捷浮窗
    private bool _openHeelPopup;
    private float _heelSliderOffset;

    // 🎨 精调 4-Tab 浮窗（开关与隐藏 / 7.0 双通道染色 / 眼镜与发色 / 目标持久绑定）
    private const string FineTunePopupTitle = "🎨 精调##WardrobeFineTune";
    private const string ImportGlamourerPopupTitle = "导入 Glamourer 设计##WardrobeImportGlamourer";
    private bool _openImportGlamourerPopup;

    // ---------- 7 步交互式聚光灯新手引导 ----------
    private const int GuideStepCount = 7;
    private static readonly (string Title, string Description)[] GuideTourSteps =
    {
        ("自由混搭 & 兼容当前体型",
            "直接点衣服穿就行：跨系会自动互斥切底模，防止空调。勾选「兼容当前体型」可避开跨系接缝裂缝。"),
        ("我的搭配 & 职业绑定",
            "点「＋ 保存穿搭」，把当前穿搭、高跟和身材存成整套。右键搭配可绑定职业，切职业自动换装；也支持「导入 Glamourer」。"),
        ("精调",
            "点开「精调」，可处理隐藏部位（皇帝的新衣）、7.0 双通道染色、眼镜与发色挑染。还能给他人或宠物做持久外观绑定。"),
        ("高跟（SimpleHeels）",
            "「高跟」支持三级自动调高跟与手动滑条。它会按鞋子记住高度，并随搭配一起保存。"),
        ("角色卡 & 身材联动",
            "在「角色卡」里保存、切换 OC 外观，并联动 Customize+ 体型预设。右键角色卡还能应用到他人或宠物。"),
        ("批量连拍 & 收件箱",
            "点「连拍本类」，自动换装、拔刀并隐藏界面来生成封面。顶栏的收件箱可监控下载目录，一键导入新 Mod。"),
        ("自动提权（/pdp）& 外观",
            "输入 /pdp 可让 Mixwell 自动排 Penumbra 优先级，防止 Mod 冲突。点「外观」可换 3 套皮肤，还能调透明度和卡片大小。"),
    };
    private bool _guideTourActive;
    private int _guideStep;
    private bool _guideTourPositioned;
    private bool _guideTargetHasRect;
    private Vector2 _guideTargetMin;
    private Vector2 _guideTargetMax;
    private bool _fineTuneMetaLoaded;
    private bool _fineTuneMetaHat = true;
    private bool _fineTuneMetaVisor;
    private bool _fineTuneMetaWeapon = true;
    private bool _fineTuneDyeLoaded;
    private EquipSlot? _fineTuneLoadedDyeSlot;
    private EquipSlot _fineTuneDyeSlot = EquipSlot.Body;
    private int _fineTuneDyeChannel;
    private byte _fineTuneDyeStain1;
    private byte _fineTuneDyeStain2;
    private string _fineTuneStainSearch = string.Empty;
    private string _fineTuneGlassesSearch = string.Empty;
    private ushort? _fineTuneGlassesId;
    private bool _fineTuneHairLoaded;
    private int _fineTuneHairColor;
    private bool _fineTuneHighlightEnabled;
    private int _fineTuneHighlightColor;

    // 导入 Glamourer 设计弹窗
    private List<(Guid Id, string Name)> _importDesigns = new();
    private string _importDesignSearch = string.Empty;
    private bool _lightboxOpenRequested;

    // 子选项抽屉
    private bool _subOptionOpen;
    private string _subOptionModDir = string.Empty;
    private readonly Dictionary<int, int> _subOptionPick = new();

    // 备注编辑
    private enum NoteTargetKind { Mod, Preset, Card }
    private bool _openNotePopup;
    private NoteTargetKind _noteTargetKind = NoteTargetKind.Mod;
    private string _noteTargetId = string.Empty;
    private string _noteTargetLabel = string.Empty;
    private string _noteText = string.Empty;
    private bool _noteFocusPending;

    // 删除确认
    private bool _openConfirmDeletePopup;
    private string _confirmDeleteKind = string.Empty;
    private string _confirmDeleteId = string.Empty;
    private string _confirmDeleteLabel = string.Empty;

    // 保存穿搭
    private bool _openSaveOutfitPopup;
    private string _saveOutfitName = string.Empty;
    private string _saveOutfitNote = string.Empty;
    private bool _saveOutfitIncludeWeapon;
    private bool _saveOutfitBindJob;
    private string _saveOutfitError = string.Empty;
    private bool _saveOutfitFocus;

    // 保存角色卡
    private bool _openSaveCardPopup;
    private string _saveCardName = string.Empty;
    private string _saveCardNote = string.Empty;
    private bool _saveCardIncludeHair = true;
    private string _saveCardError = string.Empty;
    private bool _saveCardFocus;
    private string _saveCardCPlusProfileId = string.Empty;
    private string _saveCardCPlusProfileName = string.Empty;

    // 重命名套装
    private bool _openRenamePopup;
    private string _renamePresetId = string.Empty;
    private string _renamePresetName = string.Empty;
    private string _renameError = string.Empty;
    private bool _renameFocus;

    // 绑定职业
    private bool _openBindJobsPopup;
    private string _bindPresetId = string.Empty;
    private HashSet<uint> _bindJobs = new();
    private HashSet<string> _bindRoles = new(StringComparer.OrdinalIgnoreCase);

    // ===================== 工作区模式切换 =====================
    private void CloseWardrobeDrawer()
    {
        _subOptionOpen = false;
        _openAppearancePopup = false;
        _openWornPreviewPopup = false;
        _openHeelPopup = false;
        _openFineTunePopup = false;
        _openImportGlamourerPopup = false;
        _weaponPromptOpen = false;
        _wardrobeConflictWarning = string.Empty;
    }

    private void DrawModeSwitcher()
    {
        // 只保留主视图（0）与自动提权（2）；极简顶栏：左侧分段导航 + 右侧快捷动作（空间足够时同行右对齐）。
        if (_workspaceMode != 0 && _workspaceMode != 2) _workspaceMode = 0;

        float availW = ImGui.GetContentRegionAvail().X;
        const float barH = 26f;
        const float gap = 6f;

        Vector2 rowStart = ImGui.GetCursorScreenPos();
        ImDrawListPtr dl = ImGui.GetWindowDrawList();

        float curX = rowStart.X;

        // 1) 模式切换胶囊（衣橱 / 自动提权）
        var modes = new[] { ("衣橱", 0), ("自动提权", 2) };
        const float pillH = 25f;
        float pillY = rowStart.Y + (barH - pillH) * 0.5f;
        foreach (var (label, modeId) in modes)
        {
            bool active = _workspaceMode == modeId;
            Vector2 ts = ImGui.CalcTextSize(label);
            float pw = ts.X + 20f;
            Vector2 p0 = new(curX, pillY);
            Vector2 p1 = new(curX + pw, pillY + pillH);
            ImGui.SetCursorScreenPos(p0);
            ImGui.PushID("ModeTab_" + modeId);
            bool hit = ImGui.InvisibleButton("##hit", new Vector2(pw, pillH));
            bool hov = ImGui.IsItemHovered();
            ImGui.PopID();

            uint bg = active
                ? UiTheme.U32(UiTheme.WithAlpha(UiTheme.Primary, 0.22f))
                : hov ? UiTheme.U32(UiTheme.ChipHover) : UiTheme.U32(UiTheme.WithAlpha(UiTheme.ChipBg, 0.45f));
            uint fg = active ? UiTheme.U32(UiTheme.Primary) : UiTheme.U32(hov ? UiTheme.Text : UiTheme.TextMuted);
            float r = pillH * 0.5f;
            dl.AddRectFilled(p0, p1, bg, r);
            if (active)
                dl.AddRect(p0, p1, UiTheme.U32(UiTheme.WithAlpha(UiTheme.Primary, 0.75f)), r, ImDrawFlags.RoundCornersAll, 1.1f);
            dl.AddText(new Vector2(p0.X + (pw - ts.X) * 0.5f, p0.Y + (pillH - ts.Y) * 0.5f), fg, label);

            if (hov)
                ImGui.SetTooltip(modeId == 0
                    ? "Mixwell 主衣橱：竖版 / 宽屏一键切换，默认贴靠右侧不挡角色"
                    : "自动提权（/pdp）：自动调整启用 Mod 的 Penumbra 优先级");
            if (hit && !active)
            {
                _workspaceMode = modeId;
                CloseWardrobeDrawer();
                _indexService.RefreshLivePenumbraStatesAndConflicts();
            }
            curX += pw + 5f;
        }

        // 3) 宽屏或空间足够时，把衣橱顶部主操作（竖版/宽屏、外观、保存）直接并入同一行右侧；空间紧凑时自动优雅换到下一行。
        bool showWardrobeActions = _workspaceMode == 0;
        bool compact = _config.WardrobeCompactSidebar;
        string saveLabel = compact ? "＋保存" : "＋ 保存穿搭";
        float wVert = 42f;
        float wWide = 42f;
        float wStyle = ImGui.CalcTextSize("外观").X + 18f;
        float wSave = _wardrobeCategory != "角色卡" ? ImGui.CalcTextSize(saveLabel).X + 18f : 0f;
        float rightTotal = wVert + 3f + wWide + gap + wStyle + (wSave > 0f ? gap + wSave : 0f);
        float usedLeft = curX - rowStart.X;
        bool inlineRight = showWardrobeActions && (availW - usedLeft >= rightTotal + 8f);

        float totalHeaderH = barH;
        if (showWardrobeActions)
        {
            float actX = inlineRight ? (rowStart.X + availW - rightTotal) : rowStart.X;
            float actY = inlineRight ? pillY : (rowStart.Y + barH + 5f);
            if (!inlineRight) totalHeaderH = barH + 5f + pillH;

            ImGui.SetCursorScreenPos(new Vector2(actX, actY));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6f, 3f));
            using (UiTheme.PushPillButton(compact ? ButtonKind.ChipActive : ButtonKind.Chip))
            {
                if (ImGui.Button("竖版##WardrobeVert", new Vector2(wVert, pillH))) SetWardrobeCompact(true);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("竖版侧边模式：440×820，靠右停靠，2 列 3:4 竖卡");
            ImGui.SameLine(0f, 3f);
            using (UiTheme.PushPillButton(!compact ? ButtonKind.ChipActive : ButtonKind.Chip))
            {
                if (ImGui.Button("宽屏##WardrobeWide", new Vector2(wWide, pillH))) SetWardrobeCompact(false);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("宽屏大墙模式：1080×740 多列竖卡");
            ImGui.SameLine(0f, gap);
            using (UiTheme.PushPillButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("外观##WardrobeLook", new Vector2(wStyle, pillH))) _openAppearancePopup = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("外观：主题皮肤 / 背景透明度 / 卡片大小");
            if (wSave > 0f)
            {
                ImGui.SameLine(0f, gap);
                using (UiTheme.PushPillButton(ButtonKind.Primary))
                {
                    if (ImGui.Button(saveLabel + "##WardrobeSaveOutfitBtn", new Vector2(wSave, pillH))) OpenSaveOutfitModal();
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("把当前穿在身上的外观保存为「我的搭配」，可顺手绑定当前职业");
            }
            ImGui.PopStyleVar();
        }

        // 底部精致微光细分割线
        float sepY = rowStart.Y + totalHeaderH + 5f;
        dl.AddLine(new Vector2(rowStart.X, sepY), new Vector2(rowStart.X + availW, sepY), UiTheme.U32(UiTheme.WithAlpha(UiTheme.BorderSoft, 0.55f)), 1f);
        ImGui.SetCursorScreenPos(rowStart);
        ImGui.Dummy(new Vector2(1f, totalHeaderH + 8f));
    }

    // ===================== 每帧统一调度 =====================
    private void DrawWorkspaceModals()
    {
        if (_openAppearancePopup) { _openAppearancePopup = false; ImGui.OpenPopup("外观##WardrobeAppearance"); }
        if (_openWornPreviewPopup) { _openWornPreviewPopup = false; ImGui.OpenPopup("身上生效##WardrobeWornPopup"); }
        if (_openHeelPopup)
        {
            _openHeelPopup = false;
            _heelSliderOffset = _simpleHeels?.IsAvailable == true && _simpleHeels.TryGetCurrentHeelOffset(out var currentHeel)
                ? Math.Clamp(currentHeel, SimpleHeelsAdapter.MinSliderHeight, SimpleHeelsAdapter.MaxSliderHeight)
                : 0f;
            ImGui.OpenPopup("👠 高跟##WardrobeHeelPopup");
        }
        if (_openFineTunePopup)
        {
            _openFineTunePopup = false;
            ResetFineTunePopupState();
            ImGui.OpenPopup(FineTunePopupTitle);
        }
        if (_openImportGlamourerPopup)
        {
            _openImportGlamourerPopup = false;
            _importDesignSearch = string.Empty;
            LoadImportGlamourerDesigns();
            ImGui.OpenPopup(ImportGlamourerPopupTitle);
        }
        if (_openNotePopup) { _openNotePopup = false; _noteFocusPending = true; ImGui.OpenPopup("编辑备注##WardrobeNotePopup"); }
        if (_openRenamePopup) { _openRenamePopup = false; _renameFocus = true; ImGui.OpenPopup("重命名套装##WardrobeRename"); }
        if (_openSaveOutfitPopup) { _openSaveOutfitPopup = false; _saveOutfitFocus = true; ImGui.OpenPopup("保存当前穿搭##WardrobeSaveOutfit"); }
        if (_openSaveCardPopup) { _openSaveCardPopup = false; _saveCardFocus = true; ImGui.OpenPopup("保存当前角色卡##WardrobeSaveCard"); }
        if (_openBindJobsPopup) { _openBindJobsPopup = false; ImGui.OpenPopup("绑定职业##WardrobeBindJobs"); }
        if (_openConfirmDeletePopup) { _openConfirmDeletePopup = false; ImGui.OpenPopup("确认删除##WardrobeConfirmDelete"); }

        DrawSubOptionDrawer();
        DrawAppearancePopup();
        DrawHeelPopup();
        DrawFineTunePopup();
        DrawImportGlamourerPopup();
        DrawWornPreviewPopup();
        DrawWeaponCrossJobPopup();
        DrawNotePopup();
        DrawRenamePopup();
        DrawSaveOutfitPopup();
        DrawSaveCardPopup();
        DrawBindJobsPopup();
        DrawConfirmDeletePopup();
        DrawGuideTour();

        if (_workspaceMode == 0)
        {
            if (!string.IsNullOrEmpty(_lightboxImagePath) && !_lightboxOpenRequested)
            {
                _lightboxOpenRequested = true;
                ImGui.OpenPopup("MixwellLightbox");
            }
            if (string.IsNullOrEmpty(_lightboxImagePath)) _lightboxOpenRequested = false;
            DrawLightboxPopup();
        }
    }

    private static readonly ImGuiWindowFlags WardrobePopupFlags =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings;

    private void PushWardrobePopupStyle(float padX = 18f, float padY = 16f)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(padX, padY));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 14f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        float popupA = Math.Clamp(_config.WindowBgAlpha + 0.10f, 0.92f, 1f);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, UiTheme.U32(UiTheme.WithAlpha(UiTheme.PopupBg, popupA)));
        ImGui.PushStyleColor(ImGuiCol.Border, UiTheme.U32(UiTheme.Primary));
    }

    private void PopWardrobePopupStyle()
    {
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(3);
    }

    // ===================== 外观小弹层 =====================
    private void DrawAppearancePopup()
    {
        PushWardrobePopupStyle(18f, 16f);
        if (ImGui.BeginPopup("外观##WardrobeAppearance", WardrobePopupFlags))
        {
            ImGui.TextColored(UiTheme.Primary, "✦ 外观");
            ImGui.SameLine();
            ImGui.TextDisabled("· 磨砂丝绒 / 三套主题");
            ImGui.Dummy(new Vector2(1f, 2f));

            ImGui.TextDisabled("主题皮肤");
            for (int i = 0; i < UiTheme.ThemeCount; i++)
            {
                if (i > 0) ImGui.SameLine();
                bool active = _config.ThemePreset == i;
                using (UiTheme.PushPillButton(active ? ButtonKind.Primary : ButtonKind.Secondary))
                {
                    if (ImGui.Button(UiTheme.ThemeNames[i] + "##LookTheme" + i, new Vector2(0f, 26f)))
                    {
                        if (_config.ThemePreset != i)
                        {
                            _config.ThemePreset = i;
                            _saveConfig();
                        }
                    }
                }
            }
            ImGui.Dummy(new Vector2(1f, 4f));

            ImGui.TextDisabled("窗口透明度（45% ~ 100%）");
            float pct = Math.Clamp(_config.WindowBgAlpha, 0.45f, 1f) * 100f;
            ImGui.SetNextItemWidth(256f);
            if (ImGui.SliderFloat("##LookAlpha", ref pct, 45f, 100f, "%.0f%%"))
            {
                _config.WindowBgAlpha = Math.Clamp(pct / 100f, 0.45f, 1f);
            }
            if (ImGui.IsItemDeactivatedAfterEdit()) _saveConfig();
            ImGui.SameLine();
            if (ImGui.SmallButton("重置##LookAlphaReset"))
            {
                _config.WindowBgAlpha = 0.86f;
                _saveConfig();
            }

            ImGui.Dummy(new Vector2(1f, 2f));
            ImGui.TextDisabled("卡片大小");
            float cw = Math.Clamp(_config.WardrobeCardWidth, 120f, 360f);
            ImGui.SetNextItemWidth(256f);
            if (ImGui.SliderFloat("##LookCardW", ref cw, 120f, 360f, "%.0f px"))
            {
                _config.WardrobeCardWidth = Math.Clamp(cw, 120f, 360f);
            }
            if (ImGui.IsItemDeactivatedAfterEdit()) _saveConfig();
            ImGui.SameLine();
            if (ImGui.SmallButton("重置##LookCardReset"))
            {
                _config.WardrobeCardWidth = 224f;
                _saveConfig();
            }
            ImGui.Dummy(new Vector2(1f, 2f));
            ImGui.TextDisabled("竖版窗口下卡片固定 2 列 3:4；宽屏下按卡片宽度自动多列排布。");
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }

    // ===================== 子选项抽屉（侧滑小面板） =====================
    private string _subOptionPickFor = string.Empty;

    private void DrawSubOptionDrawer()
    {
        if (!_subOptionOpen) return;
        var mod = _indexService.FindByDir(_subOptionModDir);
        if (mod == null) { _subOptionOpen = false; return; }
        if (!string.Equals(_subOptionPickFor, mod.DirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            _subOptionPickFor = mod.DirectoryName;
            _subOptionPick.Clear();
        }

        // 改为可自由拖动的独立悬浮小窗（首次弹出时停靠在主窗口左侧/右侧不遮挡主体，拖动后记住位置）。
        Vector2 mainPos = ImGui.GetWindowPos();
        Vector2 mainSize = ImGui.GetWindowSize();
        const float initW = 320f;
        const float initH = 380f;
        float spawnX = mainPos.X - initW - 10f;
        if (spawnX < 16f) spawnX = mainPos.X + mainSize.X + 10f;
        ImGui.SetNextWindowPos(new Vector2(spawnX, mainPos.Y + 40f), ImGuiCond.Appearing);
        ImGui.SetNextWindowSize(new Vector2(initW, initH), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(260f, 180f), new Vector2(520f, 720f));

        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14f, 12f));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, UiTheme.U32(UiTheme.WithAlpha(UiTheme.PopupBg, 0.96f)));
        ImGui.PushStyleColor(ImGuiCol.Border, UiTheme.U32(UiTheme.WithAlpha(UiTheme.Primary, 0.78f)));
        bool open = _subOptionOpen;
        if (ImGui.Begin("调整子选项###MixwellSubOptionFloat", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoDocking))
        {
            float innerW = ImGui.GetContentRegionAvail().X;
            ImGui.TextColored(UiTheme.Primary, TruncateToWidth((mod.DisplayName ?? string.Empty).Trim(), MathF.Max(120f, innerW)));
            ImGui.Separator();

            if (mod.OptionGroups == null || mod.OptionGroups.Count == 0)
            {
                ImGui.TextDisabled("该 Mod 没有额外的 Penumbra 子选项。");
            }
            else
            {
                var currentSettings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                Guid collectionId = _indexService.CurrentCollectionId;
                if (collectionId != Guid.Empty)
                    _modSource.TryGetModSettings(collectionId, mod.DirectoryName, out _, out _, out currentSettings);

                // 单部位分类下，把明显属于其他部位的子选项组自动归入折叠区，避免一屏刷出十几个无关选项。
                var primaryIndices = new List<int>();
                var secondaryIndices = new List<int>();
                bool filterBySlot = _wardrobeCategory is "头部" or "上衣" or "手部" or "下装" or "脚部" or "饰品" or "发型" or "武器";
                for (int gi = 0; gi < mod.OptionGroups.Count; gi++)
                {
                    var group = mod.OptionGroups[gi];
                    if (group == null || group.Options == null || group.Options.Count == 0) continue;
                    if (!filterBySlot || IsSubOptionGroupRelevantToCategory(group.GroupName, _wardrobeCategory))
                        primaryIndices.Add(gi);
                    else
                        secondaryIndices.Add(gi);
                }
                if (primaryIndices.Count == 0)
                {
                    primaryIndices.AddRange(secondaryIndices);
                    secondaryIndices.Clear();
                }

                void DrawGroupRow(int gi)
                {
                    var group = mod.OptionGroups[gi];
                    ImGui.PushID(gi);
                    string groupName = string.IsNullOrWhiteSpace(group.GroupName) ? "未命名分组" : group.GroupName;
                    ImGui.TextColored(UiTheme.Text, TruncateToWidth(groupName, MathF.Max(120f, innerW - 8f)));
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(groupName);

                    int selectedIndex = _subOptionPick.TryGetValue(gi, out var picked) ? picked : 0;
                    if (!_subOptionPick.ContainsKey(gi))
                    {
                        if (currentSettings.TryGetValue(group.GroupName, out var chosen) && chosen != null && chosen.Count > 0)
                        {
                            int found = group.Options.FindIndex(o => o.Equals(chosen[0], StringComparison.OrdinalIgnoreCase));
                            if (found >= 0) selectedIndex = found;
                        }
                    }
                    if (selectedIndex < 0 || selectedIndex >= group.Options.Count) selectedIndex = 0;
                    ImGui.SetNextItemWidth(-1f);
                    int newIndex = selectedIndex;
                    if (ImGui.Combo("##SubOptCombo", ref newIndex, group.Options.ToArray()) && newIndex != selectedIndex)
                    {
                        _subOptionPick[gi] = newIndex;
                        ApplySubOption(mod, group, group.Options[newIndex]);
                    }
                    ImGui.Spacing();
                    ImGui.PopID();
                }

                foreach (var gi in primaryIndices) DrawGroupRow(gi);

                if (secondaryIndices.Count > 0)
                {
                    ImGui.Dummy(new Vector2(1f, 2f));
                    if (ImGui.CollapsingHeader($"其他部位选项 ({secondaryIndices.Count})##SubOptOtherGroups"))
                    {
                        ImGui.Dummy(new Vector2(1f, 2f));
                        foreach (var gi in secondaryIndices) DrawGroupRow(gi);
                    }
                }
            }
        }
        ImGui.End();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
        if (!open) _subOptionOpen = false;
    }

    private static bool IsSubOptionGroupRelevantToCategory(string? groupName, string category)
    {
        if (string.IsNullOrWhiteSpace(groupName)) return true;
        string g = groupName.Trim();

        static bool HasAny(string s, params string[] keys)
        {
            foreach (var k in keys)
                if (s.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        bool isHead = HasAny(g, "头", "帽", "耳", "角", "发饰", "hat", "head", "met", "horn", "ear", "veil", "hood");
        bool isBody = HasAny(g, "上衣", "胸", "裙", "衣", "外套", "披风", "top", "body", "dress", "chest", "bra", "coat", "cape", "corset");
        bool isHands = HasAny(g, "手", "袖", "腕", "glv", "glove", "hand", "sleeve", "nail");
        bool isLegs = HasAny(g, "下装", "裤", "袜", "腿", "内裤", "dwn", "leg", "pant", "short", "skirt", "stocking", "tight", "panty");
        bool isFeet = HasAny(g, "鞋", "靴", "脚", "高跟", "sho", "shoe", "boot", "feet", "foot", "heel");
        bool isAcc = HasAny(g, "饰品", "项链", "耳环", "戒指", "手链", "choker", "neck", "nek", "ring", "rir", "wrist", "wrs", "acc");
        bool isHair = HasAny(g, "发型", "刘海", "马尾", "hair", "bang");
        bool isWeapon = HasAny(g, "武器", "刀", "剑", "杖", "弓", "枪", "weapon", "wep");

        // 不含明显特定部位关键词的通用选项（如体型/材质/颜色/版本/形态）在任何部位都保留显示
        bool taggedSpecific = isHead || isBody || isHands || isLegs || isFeet || isAcc || isHair || isWeapon;
        if (!taggedSpecific) return true;

        return category switch
        {
            "头部" => isHead,
            "上衣" => isBody,
            "手部" => isHands,
            "下装" => isLegs,
            "脚部" => isFeet,
            "饰品" => isAcc,
            "发型" => isHair,
            "武器" => isWeapon,
            _ => true,
        };
    }

    // ===================== 身上生效清单 =====================
    private static bool IsWearableForWornList(ModEntry m)
    {
        if (m == null || m.Categories == null) return false;
        foreach (var c in m.Categories)
        {
            if (ClothingCategorySet.Contains(c) || c == "服装" || c == "发型" || c == "武器" || c == "饰品") return true;
        }
        return false;
    }

    private void DrawWornPreviewPopup()
    {
        ImGui.SetNextWindowSizeConstraints(new Vector2(420f, 0f), new Vector2(560f, 560f));
        PushWardrobePopupStyle(16f, 14f);
        if (ImGui.BeginPopup("身上生效##WardrobeWornPopup", WardrobePopupFlags))
        {
            ImGui.TextColored(UiTheme.Primary, "身上生效");
            ImGui.SameLine();
            ImGui.TextDisabled("· 临时试穿部件 + Penumbra 当前启用的外观 Mod");
            ImGui.Dummy(new Vector2(1f, 2f));

            ImGui.TextColored(UiTheme.TextMuted, "临时试穿（本衣橱会话，保留穿搭后生效）");
            var tempMods = _wardrobe.ActiveTemporaryMods;
            var snap = _indexService.GetSnapshot();
            if (tempMods.Count == 0) ImGui.TextDisabled("  暂无临时试穿的散件");
            int rowIdx = 0;
            foreach (var kv in tempMods)
            {
                rowIdx++;
                var m = snap.FirstOrDefault(x => string.Equals(x.DirectoryName, kv.Value, StringComparison.OrdinalIgnoreCase));
                string nm = m?.DisplayName ?? kv.Value;
                ImGui.PushID("wornTemp" + rowIdx);
                ImGui.TextColored(UiTheme.Amber, "[" + WardrobeSlotService.GetScopeDisplayName(kv.Key) + "]");
                ImGui.SameLine();
                ImGui.TextUnformatted(TruncateToWidth(nm, 168f));
                ImGui.SameLine();
                if (ImGui.SmallButton("子选项")) { _subOptionModDir = kv.Value; _subOptionOpen = true; ImGui.CloseCurrentPopup(); }
                ImGui.SameLine();
                if (ImGui.SmallButton("定位")) { bool ok = _modSource.TryOpenModInPenumbra(kv.Value); if (!ok) SetToast("未能在 Penumbra 中定位该 Mod", true); }
                ImGui.SameLine();
                if (ImGui.SmallButton("备注")) { OpenNotePopup(NoteTargetKind.Mod, kv.Value, nm); ImGui.CloseCurrentPopup(); }
                ImGui.PopID();
            }

            ImGui.Separator();
            ImGui.TextColored(UiTheme.TextMuted, "Penumbra 当前已启用（外观类）");
            if (ImGui.BeginChild("##WardrobeWornList", new Vector2(496f, 308f), false, ImGuiWindowFlags.NoSavedSettings))
            {
                int idx = 0, shown = 0;
                foreach (var m in snap)
                {
                    if (!m.IsEnabled || !IsWearableForWornList(m)) continue;
                    idx++;
                    if (shown < 60)
                    {
                        shown++;
                        string nm = TruncateToWidth(m.DisplayName, 190f);
                        ImGui.PushID("wornMod" + idx);
                        ImGui.Bullet();
                        ImGui.SameLine();
                        ImGui.TextUnformatted(nm);
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(m.DisplayName + "\n" + m.DirectoryName);
                        ImGui.SameLine();
                        if (ImGui.SmallButton("调子选项")) { _subOptionModDir = m.DirectoryName; _subOptionOpen = true; ImGui.CloseCurrentPopup(); }
                        ImGui.SameLine();
                        if (ImGui.SmallButton("定位")) { bool ok = _modSource.TryOpenModInPenumbra(m.DirectoryName); if (!ok) SetToast("未能在 Penumbra 中定位该 Mod", true); }
                        ImGui.SameLine();
                        if (ImGui.SmallButton("改备注")) { OpenNotePopup(NoteTargetKind.Mod, m.DirectoryName, m.DisplayName); ImGui.CloseCurrentPopup(); }
                        ImGui.PopID();
                    }
                }
                if (idx == 0) ImGui.TextDisabled("当前没有启用中的外观 Mod。");
            }
            ImGui.EndChild();
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }

    // ===================== 备注编辑弹窗 =====================
    private void OpenNotePopup(NoteTargetKind kind, string id, string label)
    {
        _noteTargetKind = kind;
        _noteTargetId = id ?? string.Empty;
        _noteTargetLabel = label ?? string.Empty;
        _noteText = string.Empty;
        if (kind == NoteTargetKind.Mod)
        {
            _config.ModNotes ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (_config.ModNotes.TryGetValue(_noteTargetId, out var n)) _noteText = n ?? string.Empty;
        }
        else if (kind == NoteTargetKind.Preset)
        {
            _noteText = _config.Presets?.FirstOrDefault(p => p != null && string.Equals(p.Id, _noteTargetId, StringComparison.OrdinalIgnoreCase))?.Note ?? string.Empty;
        }
        else
        {
            _noteText = _config.CharacterCards?.FirstOrDefault(c => c != null && string.Equals(c.Id, _noteTargetId, StringComparison.OrdinalIgnoreCase))?.Note ?? string.Empty;
        }
        _openNotePopup = true;
    }

    private void OpenPresetNotePopup(ModPreset p) { if (p != null) OpenNotePopup(NoteTargetKind.Preset, p.Id, p.Name); }
    private void OpenCardNotePopup(CharacterCard c) { if (c != null) OpenNotePopup(NoteTargetKind.Card, c.Id, c.Name); }

    private void DrawNotePopup()
    {
        PushWardrobePopupStyle(18f, 16f);
        bool open = true;
        if (ImGui.BeginPopupModal("编辑备注##WardrobeNotePopup", ref open, WardrobePopupFlags | ImGuiWindowFlags.NoResize))
        {
            string kindLabel = _noteTargetKind switch { NoteTargetKind.Mod => "Mod 备注", NoteTargetKind.Preset => "套装备注", _ => "角色卡备注" };
            ImGui.TextColored(UiTheme.Primary, "编辑" + kindLabel);
            ImGui.SameLine();
            ImGui.TextDisabled("· " + TruncateToWidth(_noteTargetLabel, 220f));
            ImGui.Dummy(new Vector2(1f, 2f));
            ImGui.SetNextItemWidth(380f);
            if (_noteFocusPending) { ImGui.SetKeyboardFocusHere(); _noteFocusPending = false; }
            ImGui.InputTextWithHint("##WardrobeNoteInput",
                _noteTargetKind == NoteTargetKind.Mod ? "例如：丝绒款 / 染色后更好看 / 绝枪用" : "写一句备注，搜索框和卡片都能搜到它…",
                ref _noteText, 160);
            ImGui.TextDisabled("备注会显示在卡片底部，并参与搜索与随机池筛选。");
            ImGui.Dummy(new Vector2(1f, 4f));
            using (UiTheme.PushButton(ButtonKind.Primary))
            {
                if (ImGui.Button("保存备注##WardrobeNoteSave", new Vector2(120f, 30f))) { SaveNote(); ImGui.CloseCurrentPopup(); }
            }
            ImGui.SameLine();
            if (ImGui.Button("取消##WardrobeNoteCancel", new Vector2(90f, 30f))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }

    private void SaveNote()
    {
        string text = (_noteText ?? string.Empty).Trim();
        if (text.Length > 160) text = text[..160];
        if (_noteTargetKind == NoteTargetKind.Mod)
        {
            _config.ModNotes ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (text.Length == 0) _config.ModNotes.Remove(_noteTargetId); else _config.ModNotes[_noteTargetId] = text;
            _saveConfig();
            SetToast(text.Length == 0 ? "已清空这条 Mod 备注" : "已保存 Mod 备注");
        }
        else if (_noteTargetKind == NoteTargetKind.Preset)
        {
            var p = _config.Presets?.FirstOrDefault(x => x != null && string.Equals(x.Id, _noteTargetId, StringComparison.OrdinalIgnoreCase));
            if (p == null) { SetToast("这套搭配已不在衣橱列表中", true); return; }
            _presetService.UpdatePresetMetadata(p, text, p.IncludeWeapon);
            SetToast("已保存套装备注：" + p.Name);
        }
        else
        {
            var c = _config.CharacterCards?.FirstOrDefault(x => x != null && string.Equals(x.Id, _noteTargetId, StringComparison.OrdinalIgnoreCase));
            if (c == null) { SetToast("这张角色卡已不在列表中", true); return; }
            c.Note = text;
            _saveConfig();
            SetToast("已保存角色卡备注：" + c.Name);
        }
    }

    // ===================== 重命名套装弹窗 =====================
    private void OpenRenamePresetPopup(ModPreset p)
    {
        if (p == null) return;
        _renamePresetId = p.Id;
        _renamePresetName = p.Name ?? string.Empty;
        _renameError = string.Empty;
        _openRenamePopup = true;
    }

    private void TryApplyRename(ModPreset p)
    {
        string nm = (_renamePresetName ?? string.Empty).Trim();
        if (nm.Length == 0) { _renameError = "套装名不能为空。"; return; }
        bool ok = _presetService.RenamePreset(p, nm, out var fb);
        if (ok) { SetToast(fb, false); ImGui.CloseCurrentPopup(); }
        else { _renameError = fb; }
    }

    private void DrawRenamePopup()
    {
        PushWardrobePopupStyle(18f, 16f);
        bool open = true;
        if (ImGui.BeginPopupModal("重命名套装##WardrobeRename", ref open, WardrobePopupFlags | ImGuiWindowFlags.NoResize))
        {
            var p = _config.Presets?.FirstOrDefault(x => x != null && string.Equals(x.Id, _renamePresetId, StringComparison.OrdinalIgnoreCase));
            if (p == null)
            {
                ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
                PopWardrobePopupStyle();
                return;
            }
            ImGui.TextColored(UiTheme.Primary, "重命名这套搭配");
            ImGui.Dummy(new Vector2(1f, 2f));
            ImGui.SetNextItemWidth(320f);
            if (_renameFocus) { ImGui.SetKeyboardFocusHere(); _renameFocus = false; }
            bool enter = ImGui.InputTextWithHint("##WardrobeRenameInput", "新的套装名称（最多 40 字）", ref _renamePresetName, 48, ImGuiInputTextFlags.EnterReturnsTrue);
            if (_renameError.Length > 0) ImGui.TextColored(UiTheme.Coral, _renameError);
            ImGui.Dummy(new Vector2(1f, 4f));
            using (UiTheme.PushButton(ButtonKind.Primary))
            {
                if (ImGui.Button("确认重命名##WardrobeRenameOk", new Vector2(130f, 30f)) || enter) TryApplyRename(p);
            }
            ImGui.SameLine();
            if (ImGui.Button("取消##WardrobeRenameCancel", new Vector2(90f, 30f))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }

    // ===================== 保存当前穿搭（增强）弹窗 =====================
    private void OpenSaveOutfitModal()
    {
        _saveOutfitName = string.Empty;
        _saveOutfitNote = string.Empty;
        _saveOutfitIncludeWeapon = false; // 默认不勾
        _saveOutfitBindJob = false;
        _saveOutfitError = string.Empty;
        _openSaveOutfitPopup = true;
    }

    private void TrySaveOutfit()
    {
        string name = (_saveOutfitName ?? string.Empty).Trim();
        if (name.Length == 0) { _saveOutfitError = "请先给这套搭配起个名字。"; return; }
        if (_presetService.HideUiForCapture) { _saveOutfitError = "上一张封面还在拍摄中，请稍候再保存。"; return; }
        var preset = _presetService.SaveCurrentOutfit(name, out var fb);
        if (preset == null) { _saveOutfitError = fb; return; }
        _presetService.UpdatePresetMetadata(preset, _saveOutfitNote, _saveOutfitIncludeWeapon);
        string extra = string.Empty;
        if (_saveOutfitBindJob && _wardrobeCurrentJobId != 0)
        {
            var jobs = new List<uint>(preset.BoundJobIds ?? new List<uint>());
            if (!jobs.Contains(_wardrobeCurrentJobId)) jobs.Add(_wardrobeCurrentJobId);
            _presetService.SetPresetBindings(preset, jobs, preset.BoundRoleGroups ?? new List<string>(), out _);
            extra = " · 已顺手绑定当前职业「" + _wardrobeCurrentJobName + "」";
        }
        _wardrobeSelectedPresetId = preset.Id;
        _wardrobeCategory = "我的搭配";
        _cardImageIndex[PresetPreviewKey(preset.Id)] = 0;
        _previewCache.ClearMemoryCache();
        SetToast(fb + extra, false);
        ImGui.CloseCurrentPopup();
    }

    private void DrawSaveOutfitPopup()
    {
        PushWardrobePopupStyle(18f, 16f);
        bool open = true;
        if (ImGui.BeginPopupModal("保存当前穿搭##WardrobeSaveOutfit", ref open, WardrobePopupFlags | ImGuiWindowFlags.NoResize))
        {
            ImGui.TextColored(UiTheme.Primary, "保存当前穿搭");
            ImGui.SameLine();
            ImGui.TextDisabled("· 记录当前全身外观与已启用的外观 Mod");
            ImGui.Dummy(new Vector2(1f, 2f));
            ImGui.TextDisabled("名称");
            ImGui.SetNextItemWidth(400f);
            if (_saveOutfitFocus) { ImGui.SetKeyboardFocusHere(); _saveOutfitFocus = false; }
            ImGui.InputTextWithHint("##SaveOutfitName", "例如：绝枪·黑金丝绒礼服（最多 40 字）", ref _saveOutfitName, 48);
            ImGui.TextDisabled("备注");
            ImGui.SetNextItemWidth(400f);
            ImGui.InputTextWithHint("##SaveOutfitNote", "可选：场合 / 染色 / 搭配思路，会显示在卡片底部", ref _saveOutfitNote, 160);
            ImGui.Dummy(new Vector2(1f, 2f));
            ImGui.Checkbox("同时保存武器##SaveOutfitIncludeWeapon", ref _saveOutfitIncludeWeapon);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("会把当前启用的武器 Mod 一并记入这套搭配；默认不勾，便于武器按职业单独绑定。");
            bool canBind = _wardrobeCurrentJobId != 0;
            if (!canBind) ImGui.BeginDisabled();
            ImGui.Checkbox("顺手绑定当前职业" + (canBind ? "：" + _wardrobeCurrentJobName : "（未识别到当前职业）") + "##SaveOutfitBindJob", ref _saveOutfitBindJob);
            if (!canBind) ImGui.EndDisabled();
            if (_saveOutfitError.Length > 0)
            {
                ImGui.Dummy(new Vector2(1f, 2f));
                ImGui.PushTextWrapPos(400f);
                ImGui.TextColored(UiTheme.Coral, _saveOutfitError);
                ImGui.PopTextWrapPos();
            }
            ImGui.Dummy(new Vector2(1f, 4f));
            using (UiTheme.PushButton(ButtonKind.Primary))
            {
                if (ImGui.Button("保存穿搭##SaveOutfitOk", new Vector2(130f, 30f))) TrySaveOutfit();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消##SaveOutfitCancel", new Vector2(90f, 30f))) ImGui.CloseCurrentPopup();
            ImGui.TextDisabled("保存后会自动隐藏界面并抓拍一张全身封面；也可以稍后右键手动重拍 / 贴图。");
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }

    // ===================== 保存 OC 角色卡弹窗 =====================
    // ===================== 👠 高跟快捷控制 =====================
    private void DrawHeelPopup()
    {
        PushWardrobePopupStyle(18f, 16f);
        if (ImGui.BeginPopup("👠 高跟##WardrobeHeelPopup", WardrobePopupFlags))
        {
            ImGui.TextColored(UiTheme.Primary, "👠 高跟");
            ImGui.SameLine();
            ImGui.TextDisabled("· 实时作用于本地玩家（米）");
            ImGui.Dummy(new Vector2(1f, 2f));

            bool available = _simpleHeels?.IsAvailable == true;
            if (!available) ImGui.TextDisabled("SimpleHeels 未启用");
            else ImGui.TextDisabled(_simpleHeels!.StatusText);

            bool auto = _config.AutoApplyHeelHeight;
            if (ImGui.Checkbox("自动调高跟##HeelAutoApply", ref auto))
            {
                _config.AutoApplyHeelHeight = auto;
                _saveConfig();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("试穿脚部或套装时：优先用你手动记住的高度，其次解析 Mod 名称/描述/已选子选项，\n都没有命中则恢复 SimpleHeels 自己的规则。");

            if (!available) ImGui.BeginDisabled();
            ImGui.SetNextItemWidth(320f);
            bool changed = ImGui.SliderFloat("##HeelHeightSlider", ref _heelSliderOffset, SimpleHeelsAdapter.MinSliderHeight, SimpleHeelsAdapter.MaxSliderHeight, "%.3f m");
            if (changed && _simpleHeels != null)
            {
                if (!_simpleHeels.TrySetLocalHeelOffset(_heelSliderOffset))
                    SetToast("SimpleHeels 当前不可用，高跟未应用", true);
            }
            if (ImGui.IsItemDeactivatedAfterEdit()) PersistCurrentHeelToShoe();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("拖动实时调整；松开时若正在试穿脚部/整套 Mod，会记住这只鞋的高度。");

            ImGui.Dummy(new Vector2(1f, 2f));
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("归零 (0.00)##HeelZero", new Vector2(124f, 28f)))
                {
                    _heelSliderOffset = 0f;
                    if (_simpleHeels?.TrySetLocalHeelOffset(0f) == true)
                    {
                        PersistCurrentHeelToShoe();
                        SetToast("高跟已归零 (0.000 m)");
                    }
                }
            }
            ImGui.SameLine(0f, 6f);
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("恢复 SimpleHeels 规则##HeelNative", new Vector2(0f, 28f)))
                {
                    if (_simpleHeels?.TryClearLocalHeelOverride() == true)
                    {
                        if (_simpleHeels.TryGetCurrentHeelOffset(out var nativeOffset))
                            _heelSliderOffset = Math.Clamp(nativeOffset, SimpleHeelsAdapter.MinSliderHeight, SimpleHeelsAdapter.MaxSliderHeight);
                        SetToast("已清除 Mixwell 临时高跟，恢复 SimpleHeels 自身规则");
                    }
                    else SetToast("SimpleHeels 当前不可用，未改动规则", true);
                }
            }
            if (!available) ImGui.EndDisabled();

            ImGui.Dummy(new Vector2(1f, 2f));
            ImGui.TextDisabled("拖到 -0.15 ~ +0.30 m；自动解析仅在 -0.10 ~ +0.35 m 内识别，避免误判版本号。");
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }

    private void PersistCurrentHeelToShoe()
    {
        var modDir = _wardrobe.ActiveHeelTargetModDir;
        if (string.IsNullOrWhiteSpace(modDir)) return;
        _config.ShoeHeelHeights ??= new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        _config.ShoeHeelHeights[modDir] = _heelSliderOffset;
        _saveConfig();
        SetToast($"已记住这只鞋的高跟高度：{_heelSliderOffset:+0.000;-0.000;0.000} m");
    }

    // ===================== Customize+ 身材预设选择器 =====================
    private void DrawCustomizePlusProfileSelector(ref string profileId, ref string profileName)
    {
        if (_customizePlus?.IsAvailable != true)
        {
            ImGui.TextDisabled("Customize+ 未启用（仍可保存角色卡，仅不切换身材）");
            return;
        }
        var profiles = _customizePlus.GetProfiles();
        var labels = new List<string> { "不绑定 Customize+ 身材" };
        int selected = 0;
        Guid.TryParse(profileId, out var boundId);
        foreach (var profile in profiles)
        {
            labels.Add(profile.Name + (profile.IsEnabled ? "（当前启用）" : string.Empty));
            if (boundId != Guid.Empty && profile.Id == boundId) selected = labels.Count - 1;
        }
        if (selected == 0 && boundId != Guid.Empty)
        {
            // IPC 列表偶尔取不到时保留原绑定，不把用户的角色卡默默改成“未绑定”。
            labels.Add("当前绑定：" + (string.IsNullOrWhiteSpace(profileName) ? boundId.ToString("D") : profileName));
            selected = labels.Count - 1;
        }
        ImGui.SetNextItemWidth(400f);
        if (!ImGui.Combo("##CPlusProfileCombo", ref selected, labels.ToArray(), labels.Count)) return;
        if (selected == 0)
        {
            profileId = string.Empty;
            profileName = string.Empty;
        }
        else if (selected <= profiles.Count)
        {
            var picked = profiles[selected - 1];
            profileId = picked.Id.ToString("D");
            profileName = picked.Name;
        }
    }

    private void OpenSaveCardModal()
    {
        _saveCardName = string.Empty;
        _saveCardNote = string.Empty;
        _saveCardIncludeHair = true;
        _saveCardError = string.Empty;
        _saveCardCPlusProfileId = string.Empty;
        _saveCardCPlusProfileName = string.Empty;
        // 默认选中眼下实际生效的 Customize+ 身材，仍允许在弹窗下拉里改绑或清空。
        if (_customizePlus?.IsAvailable == true)
        {
            var activeId = _customizePlus.GetActiveProfileOnPlayer(0);
            if (activeId.HasValue && activeId.Value != Guid.Empty)
            {
                var profile = _customizePlus.GetProfiles().FirstOrDefault(p => p.Id == activeId.Value);
                _saveCardCPlusProfileId = activeId.Value.ToString("D");
                _saveCardCPlusProfileName = string.IsNullOrWhiteSpace(profile.Name) ? "当前生效身材" : profile.Name;
            }
        }
        _openSaveCardPopup = true;
    }

    private void TrySaveCard()
    {
        string name = (_saveCardName ?? string.Empty).Trim();
        if (name.Length == 0) { _saveCardError = "请先给这张角色卡起个名字（OC 名）。"; return; }
        var card = _wardrobe.SaveCurrentCharacterCard(name, _saveCardNote, _saveCardIncludeHair, null, out var fb,
            customizePlusProfileId: _saveCardCPlusProfileId, customizePlusProfileName: _saveCardCPlusProfileName);
        if (card == null) { _saveCardError = fb; return; }
        bool captured = false;
        try
        {
            captured = _previewCache.TryCaptureGameWindowCenter(CardPreviewKey(card.Id), out var saved);
            var paths = _previewCache.GetPreviewPaths(CardPreviewKey(card.Id));
            if (paths != null && paths.Count > 0)
            {
                card.CoverImagePath = !string.IsNullOrEmpty(saved) ? saved! : paths[0];
                captured = true;
                _saveConfig();
            }
        }
        catch { }
        _cardImageIndex[CardPreviewKey(card.Id)] = 0;
        _previewCache.ClearMemoryCache();
        _wardrobeSelectedCardId = card.Id;
        SetToast(fb + (captured ? " · 已抓拍封面" : " · 未抓拍到封面：可右键「重拍封面」或「从剪贴板贴图」"), !captured);
        ImGui.CloseCurrentPopup();
    }

    private void DrawSaveCardPopup()
    {
        PushWardrobePopupStyle(18f, 16f);
        bool open = true;
        if (ImGui.BeginPopupModal("保存当前角色卡##WardrobeSaveCard", ref open, WardrobePopupFlags | ImGuiWindowFlags.NoResize))
        {
            ImGui.TextColored(UiTheme.Primary, "保存当前角色卡");
            ImGui.SameLine();
            ImGui.TextDisabled("· 只记录种族 / 捏脸 / 全部颜色，不动衣服与武器");
            ImGui.Dummy(new Vector2(1f, 2f));
            ImGui.TextDisabled("OC 名称");
            ImGui.SetNextItemWidth(400f);
            if (_saveCardFocus) { ImGui.SetKeyboardFocusHere(); _saveCardFocus = false; }
            ImGui.InputTextWithHint("##SaveCardName", "例如：夜莺 / 兔娘·凛（最多 40 字）", ref _saveCardName, 48);
            ImGui.TextDisabled("备注");
            ImGui.SetNextItemWidth(400f);
            ImGui.InputTextWithHint("##SaveCardNote", "可选：发色 / 瞳色 / 性格设定，会显示在卡片底部", ref _saveCardNote, 160);
            ImGui.Dummy(new Vector2(1f, 2f));
            ImGui.Checkbox("同时保存当前发型##SaveCardIncludeHair", ref _saveCardIncludeHair);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("勾选后变身时会连同发型一起切换；不勾则只换种族、捏脸和颜色，保留当前发型。");
            ImGui.Dummy(new Vector2(1f, 2f));
            ImGui.TextDisabled("Customize+ 身材联动（可选）");
            DrawCustomizePlusProfileSelector(ref _saveCardCPlusProfileId, ref _saveCardCPlusProfileName);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("单击角色卡变身到自身时，自动启用这里绑定的身材预设；选“不绑定”则不改身材。");
            if (_saveCardError.Length > 0)
            {
                ImGui.Dummy(new Vector2(1f, 2f));
                ImGui.PushTextWrapPos(400f);
                ImGui.TextColored(UiTheme.Coral, _saveCardError);
                ImGui.PopTextWrapPos();
            }
            ImGui.Dummy(new Vector2(1f, 4f));
            using (UiTheme.PushButton(ButtonKind.Primary))
            {
                if (ImGui.Button("保存角色卡##SaveCardOk", new Vector2(130f, 30f))) TrySaveCard();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消##SaveCardCancel", new Vector2(90f, 30f))) ImGui.CloseCurrentPopup();
            ImGui.TextDisabled("保存后会立即抓拍当前画面作为封面；单击角色卡即可一秒变身（只换种族 / 捏脸 / 颜色）。");
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }

    // ===================== 顶部 Toast 过期清理 =====================
    private DateTime _toastSetAtUtc;

    private void DrawToastIfDue()
    {
        if (_toastSetAtUtc != default && (DateTime.UtcNow - _toastSetAtUtc).TotalSeconds > 7.0)
        {
            _toastMessage = string.Empty;
            _toastIsWarning = false;
            _toastSetAtUtc = default;
        }
    }

    // ===================== 打开「绑定职业」弹窗 =====================
    private void OpenBindJobsPopup(ModPreset p)
    {
        if (p == null) return;
        _bindPresetId = p.Id;
        _bindJobs.Clear();
        _bindRoles.Clear();
        if (p.BoundJobIds != null) foreach (var j in p.BoundJobIds) _bindJobs.Add(j);
        if (p.BoundRoleGroups != null) foreach (var r in p.BoundRoleGroups) if (!string.IsNullOrWhiteSpace(r)) _bindRoles.Add(r);
        _openBindJobsPopup = true;
    }

    // ===================== 套装：两层多职业绑定弹窗 =====================
    private string WardrobeJobNameOf(uint jobId)
    {
        var jobs = _indexService.Jobs;
        return jobs != null ? jobs.GetJobName(jobId) : ("职业 #" + jobId);
    }

    private string WardrobeJobAbbrOf(uint jobId)
    {
        var jobs = _indexService.Jobs;
        return jobs != null ? jobs.GetAbbreviation(jobId) : ("#" + jobId);
    }

    private string OccupiedSuffixForJob(ModPreset self, uint jobId)
    {
        if (self == null || _config.Presets == null) return string.Empty;
        foreach (var other in _config.Presets)
        {
            if (other == null || ReferenceEquals(other, self) || string.Equals(other.Id, self.Id, StringComparison.OrdinalIgnoreCase)) continue;
            if (other.BoundJobIds != null && other.BoundJobIds.Contains(jobId))
            {
                string nm = (other.Name ?? "未命名").Trim();
                if (nm.Length > 8) nm = nm[..8] + "…";
                return " (原: " + nm + ")";
            }
        }
        return string.Empty;
    }

    private void DrawBindJobsPopup()
    {
        PushWardrobePopupStyle(20f, 16f);
        bool open = true;
        var popupFlags = WardrobePopupFlags | ImGuiWindowFlags.NoResize;
        if (ImGui.BeginPopupModal("绑定职业##WardrobeBindJobs", ref open, popupFlags))
        {
            var preset = _config.Presets?.FirstOrDefault(x => x != null && string.Equals(x.Id, _bindPresetId, StringComparison.OrdinalIgnoreCase));
            if (preset == null)
            {
                ImGui.TextColored(UiTheme.Coral, "这套搭配已不在衣橱列表中。");
                if (ImGui.Button("关闭##BindGone", new Vector2(90f, 30f))) ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
                PopWardrobePopupStyle();
                return;
            }
            ImGui.TextColored(UiTheme.Primary, "绑定职业");
            ImGui.SameLine();
            ImGui.TextDisabled("· " + TruncateToWidth(preset.Name ?? "未命名", 240f));
            ImGui.TextDisabled("让这套搭配在切换到对应职业时自动生效；可同时绑定职能组与单独职业。");
            ImGui.Dummy(new Vector2(1f, 4f));

            // ---------- 上半区：职能组快捷勾选 ----------
            ImGui.TextColored(UiTheme.Amber, "① 职能组快捷勾选");
            ImGui.SameLine();
            ImGui.TextDisabled("· 整组生效");
            ImGui.Dummy(new Vector2(1f, 2f));
            for (int i = 0; i < WardrobeRoleGroupTabs.Length; i++)
            {
                var (label, role) = WardrobeRoleGroupTabs[i];
                bool on = _bindRoles.Contains(role);
                if ((i % 4) != 0) ImGui.SameLine();
                using (UiTheme.PushButton(on ? ButtonKind.Primary : ButtonKind.Secondary))
                {
                    if (ImGui.Button((on ? "✓ " : "○ ") + label + "##BindRole_" + role, new Vector2(136f, 28f)))
                    {
                        if (on) _bindRoles.Remove(role); else _bindRoles.Add(role);
                    }
                }
                if (ImGui.IsItemHovered())
                {
                    var ids = _indexService.Jobs?.GetJobsInRoleGroup(role);
                    ImGui.SetTooltip(label + "：包含 " + (ids?.Count ?? 0) + " 个职业" + (role == "All" ? "（未单独绑定的职业走这套兜底）" : "（单独职业绑定优先于职能组）"));
                }
            }
            ImGui.Dummy(new Vector2(1f, 3f));
            bool hasJob = _wardrobeCurrentJobId != 0;
            if (!hasJob) ImGui.BeginDisabled();
            using (UiTheme.PushButton(ButtonKind.Primary))
            {
                if (ImGui.Button("勾选当前职业" + (hasJob ? "：" + _wardrobeCurrentJobName : "（未识别）") + "##BindPickCurrentJob", new Vector2(220f, 28f)))
                {
                    if (_wardrobeCurrentJobId != 0 && !_bindJobs.Add(_wardrobeCurrentJobId)) _bindJobs.Remove(_wardrobeCurrentJobId);
                }
            }
            if (!hasJob) ImGui.EndDisabled();
            ImGui.SameLine();
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("清空绑定##BindClearAll", new Vector2(110f, 28f))) { _bindJobs.Clear(); _bindRoles.Clear(); }
            }

            ImGui.Dummy(new Vector2(1f, 6f));
            // ---------- 下半区：单独职业精确勾选 ----------
            ImGui.TextColored(UiTheme.Amber, "② 单独职业精确勾选");
            ImGui.SameLine();
            ImGui.TextDisabled("· 单独绑定优先级高于职能组");
            ImGui.Dummy(new Vector2(1f, 2f));

            if (ImGui.BeginChild("##WardrobeBindJobGrid", new Vector2(724f, 264f), true))
            {
                const float colW = 140f;
                for (int c = 0; c < WardrobeCombatRoleOrder.Length; c++)
                {
                    string role = WardrobeCombatRoleOrder[c];
                    var ids = _indexService.Jobs?.GetJobsInRoleGroup(role);
                    if (c > 0) ImGui.SameLine();
                    ImGui.BeginGroup();
                    ImGui.TextColored(UiTheme.Primary, RoleGroupCn(role));
                    ImGui.Separator();
                    if (ids == null || ids.Count == 0)
                    {
                        ImGui.TextDisabled("（暂无数据）");
                    }
                    else
                    {
                        for (int j = 0; j < ids.Count; j++)
                        {
                            uint jobId = ids[j];
                            string abbr = WardrobeJobAbbrOf(jobId);
                            string name = WardrobeJobNameOf(jobId);
                            string occ = OccupiedSuffixForJob(preset, jobId);
                            bool on = _bindJobs.Contains(jobId);
                            if (ImGui.Checkbox(abbr + " " + name + (occ.Length > 0 ? " ⚠" : string.Empty) + "##BindJob_" + jobId, ref on))
                            {
                                if (on) _bindJobs.Add(jobId); else _bindJobs.Remove(jobId);
                            }
                            if (occ.Length > 0)
                            {
                                float wrapStart = ImGui.GetCursorPosX();
                                ImGui.PushTextWrapPos(wrapStart + colW - 12f);
                                ImGui.TextColored(UiTheme.Amber, occ.TrimStart());
                                ImGui.PopTextWrapPos();
                                if (ImGui.IsItemHovered()) ImGui.SetTooltip("已有其他套装占用此职业，保存后以新绑定为准" + occ);
                            }
                        }
                    }
                    ImGui.EndGroup();
                    ImGui.Dummy(new Vector2(colW - ImGui.GetItemRectSize().X + 2f, 1f));
                }
                ImGui.Dummy(new Vector2(1f, 4f));
                int dlgCount = 0;
                try { dlgCount = (_indexService.Jobs?.GetJobsInRoleGroup("Crafter")?.Count ?? 0) + (_indexService.Jobs?.GetJobsInRoleGroup("Gatherer")?.Count ?? 0); } catch { dlgCount = 0; }
                if (ImGui.CollapsingHeader("生产 / 采集（" + dlgCount + "）##BindDoLHeader"))
                {
                    string[] dolRoles = { "Crafter", "Gatherer" };
                    foreach (var role in dolRoles)
                    {
                        var ids = _indexService.Jobs?.GetJobsInRoleGroup(role);
                        if (ids == null || ids.Count == 0) continue;
                        ImGui.TextColored(UiTheme.Primary, RoleGroupCn(role));
                        for (int j = 0; j < ids.Count; j++)
                        {
                            uint jobId = ids[j];
                            string abbr = WardrobeJobAbbrOf(jobId);
                            string name = WardrobeJobNameOf(jobId);
                            string occ = OccupiedSuffixForJob(preset, jobId);
                            bool on = _bindJobs.Contains(jobId);
                            if (ImGui.Checkbox(abbr + " " + name + (occ.Length > 0 ? " ⚠" + occ : string.Empty) + "##BindDoLJob_" + jobId, ref on))
                            {
                                if (on) _bindJobs.Add(jobId); else _bindJobs.Remove(jobId);
                            }
                            if ((j % 3) != 2 && j != ids.Count - 1) ImGui.SameLine();
                            else ImGui.NewLine();
                        }
                        ImGui.Dummy(new Vector2(1f, 2f));
                    }
                }
            }
            ImGui.EndChild();
            ImGui.TextDisabled("已选：职能组 " + _bindRoles.Count + " 个 · 单独职业 " + _bindJobs.Count + " 个。单独勾选的职业优先于职能组；「全职业兜底」仅在没有任何更具体绑定时生效。");
            ImGui.Dummy(new Vector2(1f, 4f));
            using (UiTheme.PushButton(ButtonKind.Primary))
            {
                if (ImGui.Button("保存绑定##BindSaveJobs", new Vector2(130f, 32f)))
                {
                    bool ok = _presetService.SetPresetBindings(preset, _bindJobs, _bindRoles, out var fb);
                    if (ok)
                    {
                        _saveConfig();
                        SetToast(string.IsNullOrEmpty(fb) ? "已保存职业绑定" : fb, false);
                        ImGui.CloseCurrentPopup();
                    }
                    else
                    {
                        SetToast(string.IsNullOrEmpty(fb) ? "保存绑定失败" : fb, true);
                    }
                }
            }
            ImGui.SameLine();
            if (ImGui.Button("取消##BindJobsCancel", new Vector2(90f, 32f))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }

    // ===================== 确认删除弹窗 =====================
    private void DrawConfirmDeletePopup()
    {
        PushWardrobePopupStyle(20f, 16f);
        bool open = true;
        if (ImGui.BeginPopupModal("确认删除##WardrobeConfirmDelete", ref open, WardrobePopupFlags | ImGuiWindowFlags.NoResize))
        {
            bool isPreset = string.Equals(_confirmDeleteKind, "preset", StringComparison.OrdinalIgnoreCase);
            string kindCn = isPreset ? "套装搭配" : "角色卡";
            ImGui.TextColored(UiTheme.Coral, "删除" + kindCn + "？");
            ImGui.Dummy(new Vector2(1f, 2f));
            ImGui.PushTextWrapPos(380f);
            ImGui.TextWrapped("即将删除「" + (_confirmDeleteLabel ?? string.Empty) + "」。" +
                (isPreset ? "如果当前身上正穿着这套搭配，会先还原到穿它之前的样子；已拍下的封面图会留在预览缓存里，需要时可手动清理。" : "只删除这张角色卡的记录与封面关联，不会改变当前角色的种族 / 捏脸 / 颜色。"));
            ImGui.PopTextWrapPos();
            ImGui.TextDisabled("此操作不可撤销。");
            ImGui.Dummy(new Vector2(1f, 6f));
            using (UiTheme.PushButton(ButtonKind.Danger))
            {
                if (ImGui.Button("确认删除##ConfirmDeleteOk", new Vector2(130f, 32f)))
                {
                    bool ok = false; string fb = string.Empty;
                    if (isPreset)
                    {
                        var p = _config.Presets?.FirstOrDefault(x => x != null && string.Equals(x.Id, _confirmDeleteId, StringComparison.OrdinalIgnoreCase));
                        if (p != null)
                        {
                            ok = _presetService.DeletePreset(p, out fb);
                            if (ok)
                            {
                                if (string.Equals(_wardrobeSelectedPresetId, p.Id, StringComparison.OrdinalIgnoreCase)) _wardrobeSelectedPresetId = string.Empty;
                                _cardImageIndex.Remove(PresetPreviewKey(p.Id));
                                _saveConfig();
                            }
                        }
                        else { fb = "这套搭配已不在列表中。"; ok = true; }
                    }
                    else
                    {
                        var card = _config.CharacterCards?.FirstOrDefault(x => x != null && string.Equals(x.Id, _confirmDeleteId, StringComparison.OrdinalIgnoreCase));
                        if (card != null)
                        {
                            ok = _wardrobe.DeleteCharacterCard(card, out fb);
                            if (ok)
                            {
                                if (string.Equals(_wardrobeSelectedCardId, card.Id, StringComparison.OrdinalIgnoreCase)) _wardrobeSelectedCardId = string.Empty;
                                _cardImageIndex.Remove(CardPreviewKey(card.Id));
                                _saveConfig();
                            }
                        }
                        else { fb = "这张角色卡已不在列表中。"; ok = true; }
                    }
                    if (ok) _previewCache.ClearMemoryCache();
                    SetToast(string.IsNullOrEmpty(fb) ? (ok ? "已删除" : "删除失败") : fb, !ok);
                    ImGui.CloseCurrentPopup();
                }
            }
            ImGui.SameLine();
            if (ImGui.Button("取消##ConfirmDeleteCancel", new Vector2(90f, 32f))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }

    // ===================== 🎨 精调（4-Tab 浮窗） =====================
    private static readonly (EquipSlot Slot, string Label)[] FineTuneDyeSlots =
    {
        (EquipSlot.Head, "头"), (EquipSlot.Body, "衣"), (EquipSlot.Hands, "手"), (EquipSlot.Legs, "腿"), (EquipSlot.Feet, "脚"),
        (EquipSlot.MainHand, "主手"), (EquipSlot.OffHand, "副手"), (EquipSlot.Ears, "耳"), (EquipSlot.Neck, "颈"), (EquipSlot.Wrists, "腕"),
        (EquipSlot.RFinger, "右戒"), (EquipSlot.LFinger, "左戒"),
    };

    private static readonly (EquipSlot Slot, string Label)[] FineTuneHideSlots =
    {
        (EquipSlot.Head, "头"), (EquipSlot.Body, "衣"), (EquipSlot.Hands, "手"), (EquipSlot.Legs, "腿"), (EquipSlot.Feet, "脚"),
        (EquipSlot.Ears, "耳"), (EquipSlot.Neck, "颈"), (EquipSlot.Wrists, "腕"), (EquipSlot.RFinger, "右戒"), (EquipSlot.LFinger, "左戒"),
    };

    private static string FineTuneSlotLabel(EquipSlot slot)
    {
        foreach (var def in FineTuneDyeSlots) if (def.Slot == slot) return def.Label;
        return slot.ToString();
    }

    private static string FineTuneSlotFullLabel(EquipSlot slot) => slot switch
    {
        EquipSlot.MainHand => "主手",
        EquipSlot.OffHand => "副手",
        EquipSlot.Head => "头部",
        EquipSlot.Body => "身体（上衣）",
        EquipSlot.Hands => "手部",
        EquipSlot.Legs => "腿部",
        EquipSlot.Feet => "脚部",
        EquipSlot.Ears => "耳环",
        EquipSlot.Neck => "颈部（项链）",
        EquipSlot.Wrists => "腕部",
        EquipSlot.RFinger => "右戒",
        EquipSlot.LFinger => "左戒",
        _ => slot.ToString(),
    };

    private static string TargetKindLabel(string? kind)
    {
        var k = (kind ?? string.Empty).Trim();
        if (k.Equals("Player", StringComparison.OrdinalIgnoreCase)) return "玩家";
        if (k.Equals("Pet", StringComparison.OrdinalIgnoreCase)) return "宠物";
        if (k.Equals("Npc", StringComparison.OrdinalIgnoreCase)) return "NPC";
        return k.Length == 0 ? "NPC" : k;
    }

    private static Vector4 FineTuneStainColor(uint rgb)
    {
        float r = ((rgb >> 16) & 0xFF) / 255f;
        float g = ((rgb >> 8) & 0xFF) / 255f;
        float b = (rgb & 0xFF) / 255f;
        return new Vector4(r, g, b, 1f);
    }

    private static string FineTuneStainName(IReadOnlyList<(byte Id, string Name, uint ColorRgba, byte Shade)> stains, byte id)
    {
        if (id == 0) return "无染色";
        foreach (var s in stains) if (s.Id == id) return s.Name;
        return "#" + id;
    }

    // 固定尺寸的衣橱弹窗：每次打开时居中，之后可拖动；尺寸不做持久化。
    private static void SetNextWardrobePopupSizeCentered(float width, float height)
    {
        Vector2 center;
        try
        {
            var vp = ImGui.GetMainViewport();
            center = vp.WorkPos + vp.WorkSize * 0.5f;
        }
        catch
        {
            center = ImGui.GetIO().DisplaySize * 0.5f;
        }
        ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new Vector2(width, height), ImGuiCond.Always);
    }

    private void ResetFineTunePopupState()
    {
        _fineTuneMetaLoaded = false;
        _fineTuneMetaHat = true;
        _fineTuneMetaVisor = false;
        _fineTuneMetaWeapon = true;
        _fineTuneDyeLoaded = false;
        _fineTuneLoadedDyeSlot = null;
        _fineTuneDyeSlot = EquipSlot.Body;
        _fineTuneDyeChannel = 0;
        _fineTuneDyeStain1 = 0;
        _fineTuneDyeStain2 = 0;
        _fineTuneStainSearch = string.Empty;
        _fineTuneGlassesSearch = string.Empty;
        _fineTuneGlassesId = null;
        _fineTuneHairLoaded = false;
        _fineTuneHairColor = 0;
        _fineTuneHighlightEnabled = false;
        _fineTuneHighlightColor = 0;
        _heelSliderOffset = _simpleHeels?.IsAvailable == true && _simpleHeels.TryGetCurrentHeelOffset(out var currentHeel)
            ? Math.Clamp(currentHeel, SimpleHeelsAdapter.MinSliderHeight, SimpleHeelsAdapter.MaxSliderHeight)
            : 0f;
    }

    private void DrawFineTunePopup()
    {
        PushWardrobePopupStyle(16f, 14f);
        SetNextWardrobePopupSizeCentered(420f, 520f);
        bool open = true;
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoResize;
        if (ImGui.BeginPopupModal(FineTunePopupTitle, ref open, flags))
        {
            bool available = _appearance.IsAvailable;
            if (available && !_fineTuneMetaLoaded)
            {
                _fineTuneMetaLoaded = true;
                _fineTuneMetaHat = _appearance.TryGetMetaState("hat", out var hatState) ? hatState : true;
                _fineTuneMetaVisor = _appearance.TryGetMetaState("visor", out var visorState) && visorState;
                _fineTuneMetaWeapon = _appearance.TryGetMetaState("weapon", out var weaponState) ? weaponState : true;
            }

            // 标题行：标题 + 右侧关闭按钮
            if (ImGui.BeginTable("##ftHeader", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
            {
                ImGui.TableSetupColumn("##ftHeaderTitle", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("##ftHeaderClose", ImGuiTableColumnFlags.WidthFixed, 30f);
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiTheme.Primary, "🎨 精调");
                ImGui.SameLine();
                ImGui.TextDisabled("· 实时作用于本地玩家");
                ImGui.TableNextColumn();
                if (ImGui.Button("✕##FineTuneClose", new Vector2(28f, 24f))) ImGui.CloseCurrentPopup();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("关闭精调浮窗");
                ImGui.EndTable();
            }
            if (!available)
            {
                ImGui.Dummy(new Vector2(1f, 2f));
                ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(UiTheme.WithAlpha(UiTheme.Amber, 0.95f), "🌸 Glamourer 暂未就绪：开关、染色、眼镜与发色先置灰，等 Glamourer 连接后重新打开本窗口即可使用；「目标绑定」页仍可管理已有绑定。");
                ImGui.PopTextWrapPos();
            }
            ImGui.Dummy(new Vector2(1f, 4f));

            if (ImGui.BeginTabBar("##ftTabBar", ImGuiTabBarFlags.None))
            {
                if (ImGui.BeginTabItem("开关与隐藏##ftTabStates"))
                {
                    ImGui.BeginDisabled(!available);
                    DrawFineTuneStatesTab();
                    ImGui.EndDisabled();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("双通道染色##ftTabDye"))
                {
                    ImGui.BeginDisabled(!available);
                    DrawFineTuneDyeTab(available);
                    ImGui.EndDisabled();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("眼镜与发色##ftTabHair"))
                {
                    ImGui.BeginDisabled(!available);
                    DrawFineTuneGlassesAndHairTab(available);
                    ImGui.EndDisabled();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("高跟##ftTabHeel"))
                {
                    DrawFineTuneHeelTab();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("目标绑定##ftTabBindings"))
                {
                    DrawFineTuneBindingsTab();
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }

    // ---- Tab：高跟（原主界面独立弹窗迁入精调统一管理） ----
    private void DrawFineTuneHeelTab()
    {
        ImGui.TextColored(UiTheme.Primary, "👠 高跟高度");
        ImGui.SameLine();
        ImGui.TextDisabled("· 实时作用于本地玩家（米）");
        ImGui.Dummy(new Vector2(1f, 2f));

        bool available = _simpleHeels?.IsAvailable == true;
        if (!available) ImGui.TextDisabled("SimpleHeels 未启用");
        else ImGui.TextDisabled(_simpleHeels!.StatusText);

        bool auto = _config.AutoApplyHeelHeight;
        if (ImGui.Checkbox("试穿脚部 / 套装时自动调高跟##FtHeelAutoApply", ref auto))
        {
            _config.AutoApplyHeelHeight = auto;
            _saveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("优先用你手动记住的高度，其次解析 Mod 名称/描述/已选子选项，未命中则恢复 SimpleHeels 自身规则。");

        ImGui.Dummy(new Vector2(1f, 4f));
        if (!available) ImGui.BeginDisabled();
        ImGui.SetNextItemWidth(-1f);
        bool changed = ImGui.SliderFloat("##FtHeelSlider", ref _heelSliderOffset, SimpleHeelsAdapter.MinSliderHeight, SimpleHeelsAdapter.MaxSliderHeight, "%.3f m");
        if (changed && _simpleHeels != null)
        {
            if (!_simpleHeels.TrySetLocalHeelOffset(_heelSliderOffset))
                SetToast("SimpleHeels 当前不可用，高跟未应用", true);
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) PersistCurrentHeelToShoe();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("拖动实时调整；松开时若正在试穿脚部/整套 Mod，会记住这只鞋的高度。");

        ImGui.Dummy(new Vector2(1f, 4f));
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("归零 (0.00)##FtHeelZero", new Vector2(124f, 28f)))
            {
                _heelSliderOffset = 0f;
                if (_simpleHeels?.TrySetLocalHeelOffset(0f) == true)
                {
                    PersistCurrentHeelToShoe();
                    SetToast("高跟已归零 (0.000 m)");
                }
            }
        }
        ImGui.SameLine(0f, 6f);
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("恢复 SimpleHeels 规则##FtHeelNative", new Vector2(0f, 28f)))
            {
                if (_simpleHeels?.TryClearLocalHeelOverride() == true)
                {
                    if (_simpleHeels.TryGetCurrentHeelOffset(out var nativeOffset))
                        _heelSliderOffset = Math.Clamp(nativeOffset, SimpleHeelsAdapter.MinSliderHeight, SimpleHeelsAdapter.MaxSliderHeight);
                    SetToast("已清除 Mixwell 临时高跟，恢复 SimpleHeels 自身规则");
                }
                else SetToast("SimpleHeels 当前不可用，未改动规则", true);
            }
        }
        if (!available) ImGui.EndDisabled();

        ImGui.Dummy(new Vector2(1f, 4f));
        ImGui.PushTextWrapPos(0f);
        ImGui.TextDisabled("拖到 -0.15 ~ +0.30 m；自动解析仅在 -0.10 ~ +0.35 m 内识别，避免误判版本号。");
        ImGui.PopTextWrapPos();
    }

    // ===================== 7 步交互式聚光灯新手引导 =====================
    /// <summary>顶栏「新手引导」按钮：未开启时从第 1 步启动，已开启时再点一次关闭。</summary>
    private void ToggleGuideTour()
    {
        if (_guideTourActive)
        {
            CloseGuideTour();
            return;
        }
        _guideTourActive = true;
        _guideStep = 0;
        _guideTourPositioned = false;
        _guideTargetHasRect = false;
        ApplyGuideStepContext(0);
    }

    private void CloseGuideTour()
    {
        _guideTourActive = false;
        _guideTargetHasRect = false;
        _guideTourPositioned = false;
    }

    private void SetGuideStep(int step)
    {
        _guideStep = Math.Clamp(step, 0, GuideStepCount - 1);
        _guideTargetHasRect = false;
        ApplyGuideStepContext(_guideStep);
    }

    /// <summary>切到当前步骤对应的真实页面；只切分类，绝不在这里调用 SetWindowPos 挪动主窗口。</summary>
    private void ApplyGuideStepContext(int step)
    {
        string? targetCategory = step switch
        {
            // step 0：我的搭配 / 角色卡（以及没有兼容筛选的收藏）自动切到「上衣」，搜索栏旁才会出现兼容当前体型的勾选框。
            0 when !WardrobeModCategories.Contains(_wardrobeCategory) => "上衣",
            1 => "我的搭配",
            4 => "角色卡",
            // step 5：连拍依赖部位分类的 ApplyScope；非连拍分类切到「上衣」。
            5 when !ScopeForCategory(_wardrobeCategory).HasValue => "上衣",
            _ => null,
        };
        if (targetCategory != null && _wardrobeCategory != targetCategory)
        {
            _wardrobeCategory = targetCategory;
            _subOptionOpen = false;
        }
    }

    /// <summary>在真实控件绘制之后调用：仅当引导开启且当前步骤匹配时，记住该控件的屏幕矩形供聚光灯高亮。</summary>
    private void RememberGuideTarget(int step)
    {
        if (!_guideTourActive || _guideStep != step) return;
        _guideTargetMin = ImGui.GetItemRectMin();
        _guideTargetMax = ImGui.GetItemRectMax();
        _guideTargetHasRect = true;
    }

    private void PositionGuideTourBesideMainWindow()
    {
        Vector2 mainPos = ImGui.GetWindowPos();
        Vector2 mainSize = ImGui.GetWindowSize();
        if (!TryGetWindowWorkArea(out Vector2 workPos, out Vector2 workSize))
        {
            workPos = Vector2.Zero;
            workSize = ImGui.GetIO().DisplaySize;
        }
        const float guideW = 330f;
        const float gap = 12f;
        const float estH = 210f;
        // 默认吸附在主窗口左侧；左侧被屏幕边缘挡住就贴到右侧；最后夹在当前工作区内，保证卡片完整可见。
        float x = mainPos.X - guideW - gap;
        if (x < workPos.X) x = mainPos.X + mainSize.X + gap;
        float maxX = workPos.X + MathF.Max(0f, workSize.X - guideW);
        x = Math.Clamp(x, workPos.X, MathF.Max(workPos.X, maxX));
        float maxY = workPos.Y + MathF.Max(0f, workSize.Y - estH);
        float y = Math.Clamp(mainPos.Y + 24f, workPos.Y, MathF.Max(workPos.Y, maxY));
        ImGui.SetNextWindowPos(new Vector2(x, y), ImGuiCond.Always);
    }

    /// <summary>
    /// 小巧悬浮引导卡片：固定在主窗口旁边的空位（首次打开定位，之后可自由拖动），宽约 330、高度自适应。
    /// 不使用 BeginPopupModal，不阻塞背景；Begin/End 严格成对（无论 Begin 返回 true/false 都 End）。
    /// </summary>
    private void DrawGuideTour()
    {
        if (!_guideTourActive) return;
        if (!_guideTourPositioned)
        {
            PositionGuideTourBesideMainWindow();
            _guideTourPositioned = true;
        }

        bool open = true;
        var flags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoSavedSettings;
        ImGui.SetNextWindowSizeConstraints(new Vector2(330f, 0f), new Vector2(330f, float.MaxValue));
        try
        {
            if (ImGui.Begin("Mixwell 新手引导###WardrobeGuideTour", ref open, flags))
            {
                var step = GuideTourSteps[_guideStep];
                ImGui.TextColored(UiTheme.Primary, $"第 {_guideStep + 1} / {GuideStepCount} 步");
                ImGui.SameLine();
                ImGui.TextDisabled("· 交互式新手引导");
                ImGui.Dummy(new Vector2(1f, 2f));
                ImGui.TextColored(UiTheme.Text, step.Title);
                ImGui.Dummy(new Vector2(1f, 3f));
                ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(UiTheme.WithAlpha(UiTheme.TextMuted, 0.98f), step.Description);
                ImGui.PopTextWrapPos();
                ImGui.Dummy(new Vector2(1f, 6f));

                // 可选「试一下」：直接打开该步骤介绍的真实功能入口。
                if (_guideStep == 2)
                {
                    string tryLabel = "打开精调试试";
                    using (UiTheme.PushPillButton(ButtonKind.Secondary))
                    {
                        if (ImGui.Button(tryLabel + "##GuideTryFineTune", new Vector2(ImGui.CalcTextSize(tryLabel).X + 30f, 28f)))
                            _openFineTunePopup = true;
                    }
                    ImGui.Dummy(new Vector2(1f, 4f));
                }
                else if (_guideStep == 3)
                {
                    string tryLabel = "打开高跟试试";
                    using (UiTheme.PushPillButton(ButtonKind.Secondary))
                    {
                        if (ImGui.Button(tryLabel + "##GuideTryHeels", new Vector2(ImGui.CalcTextSize(tryLabel).X + 30f, 28f)))
                            _openHeelPopup = true;
                    }
                    ImGui.Dummy(new Vector2(1f, 4f));
                }

                using (UiTheme.PushPillButton(ButtonKind.Secondary))
                {
                    ImGui.BeginDisabled(_guideStep <= 0);
                    if (ImGui.Button("上一步##GuidePrevStep", new Vector2(72f, 28f)) && _guideStep > 0)
                        SetGuideStep(_guideStep - 1);
                    ImGui.EndDisabled();
                }
                ImGui.SameLine(0f, 6f);
                using (UiTheme.PushPillButton(ButtonKind.Primary))
                {
                    string nextLabel = _guideStep >= GuideStepCount - 1 ? "完成##GuideNextStep" : "下一步##GuideNextStep";
                    if (ImGui.Button(nextLabel, new Vector2(84f, 28f)))
                    {
                        if (_guideStep >= GuideStepCount - 1) CloseGuideTour();
                        else SetGuideStep(_guideStep + 1);
                    }
                }
                ImGui.SameLine(0f, 6f);
                using (UiTheme.PushPillButton(ButtonKind.Chip))
                {
                    if (ImGui.Button("退出##GuideExitTour", new Vector2(56f, 28f))) CloseGuideTour();
                }
            }
        }
        finally
        {
            // ImGui.Begin 无论返回 true 还是 false，都必须成对调用 End；异常路径也不破坏窗口栈。
            ImGui.End();
        }

        if (!open || !_guideTourActive)
        {
            CloseGuideTour();
            return;
        }
        DrawGuideSpotlight();
    }

    /// <summary>
    /// 金色双层圆角脉动聚光灯：画在 ForegroundDrawList 上，不触碰 ImGui.GetStyle()。
    /// 外层外扩 4px 做呼吸光带，内层外扩 2px 做清晰金线；透明度由时间正弦驱动。
    /// </summary>
    private void DrawGuideSpotlight()
    {
        if (!_guideTourActive || !_guideTargetHasRect) return;
        var dl = ImGui.GetForegroundDrawList();
        float pulse = 0.5f + 0.5f * MathF.Sin((float)DateTime.UtcNow.TimeOfDay.TotalSeconds * 4.2f);
        Vector4 gold = new(1.00f, 0.78f, 0.28f, 1f);
        Vector2 outerMin = _guideTargetMin - new Vector2(4f, 4f);
        Vector2 outerMax = _guideTargetMax + new Vector2(4f, 4f);
        dl.AddRect(outerMin, outerMax, UiTheme.U32(new Vector4(gold.X, gold.Y, gold.Z, 0.26f + 0.34f * pulse)), 9f, ImDrawFlags.RoundCornersAll, 3.5f);
        Vector2 innerMin = _guideTargetMin - new Vector2(2f, 2f);
        Vector2 innerMax = _guideTargetMax + new Vector2(2f, 2f);
        dl.AddRect(innerMin, innerMax, UiTheme.U32(new Vector4(1.00f, 0.90f, 0.55f, 0.62f + 0.34f * pulse)), 7f, ImDrawFlags.RoundCornersAll, 1.6f);
    }

    // ---- Tab 1：开关与隐藏 ----
    private void DrawFineTuneStatesTab()
    {
        ImGui.TextColored(UiTheme.Primary, "显示开关");
        ImGui.SameLine();
        ImGui.TextDisabled("· 只切外观，不改装备");
        ImGui.Dummy(new Vector2(1f, 2f));
        if (ImGui.BeginTable("##ftMetaRow", 3, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
        {
            ImGui.TableNextColumn();
            var hat = DrawFineTuneMetaButton("ftMetaHat", "hat", "头盔显示", "Glamourer HatState：显示 / 隐藏头部装备（只改外观显示，不改动实际装备）。", _fineTuneMetaHat);
            if (hat.HasValue) _fineTuneMetaHat = hat.Value;
            ImGui.TableNextColumn();
            var visor = DrawFineTuneMetaButton("ftMetaVisor", "visor", "面罩", "Glamourer VisorState：打开 / 合上面罩。", _fineTuneMetaVisor);
            if (visor.HasValue) _fineTuneMetaVisor = visor.Value;
            ImGui.TableNextColumn();
            var weapon = DrawFineTuneMetaButton("ftMetaWeapon", "weapon", "武器显示", "Glamourer WeaponState：显示 / 收起当前武器（只改外观显示，不改动实际装备）。", _fineTuneMetaWeapon);
            if (weapon.HasValue) _fineTuneMetaWeapon = weapon.Value;
            ImGui.EndTable();
        }
        ImGui.Dummy(new Vector2(1f, 6f));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(1f, 6f));
        ImGui.TextColored(UiTheme.Primary, "皇帝的新衣 · 一键隐藏");
        ImGui.SameLine();
        ImGui.TextDisabled("· 只替换部位外观");
        ImGui.Dummy(new Vector2(1f, 2f));
        if (ImGui.BeginTable("##ftHideGrid", 5, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
        {
            foreach (var def in FineTuneHideSlots)
            {
                ImGui.TableNextColumn();
                float bw = MathF.Max(36f, ImGui.GetContentRegionAvail().X);
                using (UiTheme.PushPillButton(ButtonKind.Chip))
                {
                    if (ImGui.Button(def.Label + "##ftHide_" + (int)def.Slot, new Vector2(bw, 30f)))
                    {
                        bool ok = _appearance.TryHideEquipmentSlot(def.Slot);
                        SetToast(ok ? "已用「皇帝的新衣」隐藏「" + def.Label + "」部位的外观" : "隐藏「" + def.Label + "」部位失败：请确认 Glamourer 已连接", !ok);
                    }
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("一键隐藏「" + FineTuneSlotFullLabel(def.Slot) + "」：把该部位替换为皇帝的新衣原版道具（只改外观，不动背包与实际装备）。");
            }
            ImGui.EndTable();
        }
        ImGui.Dummy(new Vector2(1f, 10f));
        float restoreW = MathF.Max(120f, ImGui.GetContentRegionAvail().X);
        using (UiTheme.PushButton(ButtonKind.Amber))
        {
            if (ImGui.Button("全部还原外观##ftRestoreAll", new Vector2(restoreW, 34f)))
            {
                bool ok = _appearance.RevertPlayer();
                if (ok)
                {
                    _fineTuneMetaLoaded = false;
                    _fineTuneHairLoaded = false;
                    _fineTuneDyeLoaded = false;
                    _fineTuneLoadedDyeSlot = null;
                    _fineTuneGlassesId = null;
                    SetToast("已全部还原外观：Glamourer 已将本地玩家恢复为游戏原生外观（不会卸载已启用的 Mod）");
                }
                else
                {
                    SetToast("全部还原外观失败：请确认 Glamourer 已连接", true);
                }
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("撤销 Glamourer 对本地玩家施加的全部外观改动（装备外观、染色、眼镜、发色等），恢复游戏原生外观；不会卸载 Penumbra 里已启用的 Mod。");
    }

    private bool? DrawFineTuneMetaButton(string id, string metaKind, string label, string tip, bool current)
    {
        bool? result = null;
        float bw = MathF.Max(60f, ImGui.GetContentRegionAvail().X);
        using (UiTheme.PushPillButton(current ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button(label + "：" + (current ? "开" : "关") + "##" + id, new Vector2(bw, 30f)))
            {
                bool target = !current;
                bool ok = _appearance.TrySetMetaState(metaKind, target);
                if (ok)
                {
                    result = target;
                    SetToast("已" + (target ? "开启" : "关闭") + "「" + label + "」");
                }
                else
                {
                    SetToast("切换「" + label + "」失败：请确认 Glamourer 已连接", true);
                }
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip + "\n当前：" + (current ? "开" : "关") + " · 点击" + (current ? "关闭" : "开启"));
        return result;
    }

    // ---- Tab 2：7.0 双通道染色 ----
    private void EnsureFineTuneDyeLoaded(bool available)
    {
        if (!available || (_fineTuneDyeLoaded && _fineTuneLoadedDyeSlot == _fineTuneDyeSlot)) return;
        _fineTuneDyeLoaded = true;
        _fineTuneLoadedDyeSlot = _fineTuneDyeSlot;
        if (_appearance.TryGetCurrentSlotDyes(_fineTuneDyeSlot, out var s1, out var s2))
        {
            _fineTuneDyeStain1 = s1;
            _fineTuneDyeStain2 = s2;
        }
        else
        {
            _fineTuneDyeStain1 = 0;
            _fineTuneDyeStain2 = 0;
        }
    }

    private void ApplyFineTuneStain(byte stainId, string stainName)
    {
        if (!_appearance.IsAvailable) { SetToast("Glamourer 未连接，无法染色。", true); return; }
        byte s1 = _fineTuneDyeStain1, s2 = _fineTuneDyeStain2;
        if (_fineTuneDyeChannel == 0) s1 = stainId; else s2 = stainId;
        bool ok = _appearance.TrySetSlotDyes(_fineTuneDyeSlot, s1, s2);
        string slotLabel = FineTuneSlotLabel(_fineTuneDyeSlot);
        if (ok)
        {
            _fineTuneDyeStain1 = s1;
            _fineTuneDyeStain2 = s2;
            SetToast("已把「" + slotLabel + "」槽 " + (_fineTuneDyeChannel + 1) + " 染成「" + stainName + "」（#" + stainId + "）");
        }
        else
        {
            SetToast("染色失败：请确认「" + slotLabel + "」当前穿着装备且 Glamourer 已连接", true);
        }
    }

    private void ClearFineTuneCurrentDyeSlot()
    {
        byte s1 = _fineTuneDyeStain1, s2 = _fineTuneDyeStain2;
        if (_fineTuneDyeChannel == 0) s1 = 0; else s2 = 0;
        bool ok = _appearance.TrySetSlotDyes(_fineTuneDyeSlot, s1, s2);
        string slotLabel = FineTuneSlotLabel(_fineTuneDyeSlot);
        if (ok)
        {
            _fineTuneDyeStain1 = s1;
            _fineTuneDyeStain2 = s2;
            SetToast("已清除「" + slotLabel + "」槽 " + (_fineTuneDyeChannel + 1) + " 的染色");
        }
        else
        {
            SetToast("清除染色失败：请确认「" + slotLabel + "」当前穿着装备且 Glamourer 已连接", true);
        }
    }

    private void DrawFineTuneDyeTab(bool available)
    {
        ImGui.TextDisabled("部位（12 个装备槽，实时作用于本地玩家）");
        ImGui.Dummy(new Vector2(1f, 1f));
        if (ImGui.BeginTable("##ftDyeSlots", 6, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
        {
            foreach (var def in FineTuneDyeSlots)
            {
                ImGui.TableNextColumn();
                bool selected = _fineTuneDyeSlot == def.Slot;
                float bw = MathF.Max(36f, ImGui.GetContentRegionAvail().X);
                using (UiTheme.PushPillButton(selected ? ButtonKind.ChipActive : ButtonKind.Chip))
                {
                    if (ImGui.Button(def.Label + "##ftDyeSlot_" + (int)def.Slot, new Vector2(bw, 28f)))
                    {
                        if (_fineTuneDyeSlot != def.Slot)
                        {
                            _fineTuneDyeSlot = def.Slot;
                            _fineTuneDyeLoaded = false;
                            _fineTuneLoadedDyeSlot = null;
                        }
                    }
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("选择要染色的部位：" + FineTuneSlotFullLabel(def.Slot));
            }
            ImGui.EndTable();
        }
        EnsureFineTuneDyeLoaded(available);

        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("染剂槽");
        ImGui.SameLine();
        using (UiTheme.PushPillButton(_fineTuneDyeChannel == 0 ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button("槽 1##ftDyeCh1", new Vector2(62f, 26f))) _fineTuneDyeChannel = 0;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("切到槽 1：点击染剂只改当前部位的第一个染剂槽");
        ImGui.SameLine();
        using (UiTheme.PushPillButton(_fineTuneDyeChannel == 1 ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button("槽 2##ftDyeCh2", new Vector2(62f, 26f))) _fineTuneDyeChannel = 1;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("切到槽 2：点击染剂只改当前部位的第二个染剂槽（7.0 双通道）");
        ImGui.SameLine();
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("清除当前槽染色##ftDyeClear", new Vector2(0f, 26f))) ClearFineTuneCurrentDyeSlot();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("只把当前部位、当前槽的染剂清为 0（无染色），另一个槽保留不动");

        ImGui.Dummy(new Vector2(1f, 3f));
        var stains = _indexService.Stains;
        string query = (_fineTuneStainSearch ?? string.Empty).Trim();
        var filtered = new List<(byte Id, string Name, uint ColorRgba, byte Shade)>();
        foreach (var s in stains)
        {
            if (query.Length > 0
                && s.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && s.Id.ToString().IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
            filtered.Add(s);
        }
        ImGui.SetNextItemWidth(-1f);
        string stainSearch = _fineTuneStainSearch ?? string.Empty;
        ImGui.InputTextWithHint("##ftDyeSearch", "搜索染剂名称 / 编号（如 红 / 12）...", ref stainSearch, 64);
        _fineTuneStainSearch = stainSearch ?? string.Empty;
        byte activeStain = _fineTuneDyeChannel == 0 ? _fineTuneDyeStain1 : _fineTuneDyeStain2;
        ImGui.TextDisabled("共 " + filtered.Count + " 种 · 当前「" + FineTuneSlotLabel(_fineTuneDyeSlot) + "」槽 " + (_fineTuneDyeChannel + 1) + "：" + FineTuneStainName(stains, activeStain) + " · 点色块立即染色");

        if (filtered.Count == 0)
        {
            ImGui.Dummy(new Vector2(1f, 8f));
            ImGui.PushTextWrapPos(0f);
            ImGui.TextDisabled(stains.Count == 0 ? "未读取到 Lumina 染剂表（游戏数据尚未就绪）。" : "没有匹配「" + query + "」的染剂，换个关键词或编号试试。");
            ImGui.PopTextWrapPos();
            return;
        }

        float gridH = MathF.Max(110f, ImGui.GetContentRegionAvail().Y - 2f);
        if (ImGui.BeginTable("##ftDyeGrid", 8, ImGuiTableFlags.ScrollY | ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.SizingStretchSame, new Vector2(0f, gridH)))
        {
            foreach (var stain in filtered)
            {
                ImGui.TableNextColumn();
                ImGui.PushID((int)stain.Id);
                float cw = MathF.Max(24f, ImGui.GetContentRegionAvail().X);
                bool current = stain.Id == activeStain;
                bool clicked = ImGui.InvisibleButton("##ftDyeCell", new Vector2(cw, 46f));
                bool hovered = ImGui.IsItemHovered();
                Vector2 p0 = ImGui.GetItemRectMin();
                Vector2 p1 = new(p0.X + cw, p0.Y + 24f);
                var dl = ImGui.GetWindowDrawList();
                var col = FineTuneStainColor(stain.ColorRgba);
                if (current) dl.AddRectFilled(p0 - new Vector2(2f, 2f), p1 + new Vector2(2f, 2f), UiTheme.U32(UiTheme.Primary), 6f);
                dl.AddRectFilled(p0, p1, UiTheme.U32(hovered ? Vector4.Lerp(col, Vector4.One, 0.10f) : col), 5f);
                dl.AddRect(p0 + new Vector2(0.5f, 0.5f), p1 - new Vector2(0.5f, 0.5f), UiTheme.U32(UiTheme.WithAlpha(current ? UiTheme.White : UiTheme.Border, hovered || current ? 0.9f : 0.55f)), 5f, ImDrawFlags.RoundCornersAll, current ? 1.5f : 1f);
                string label = FitText(dl, stain.Name, cw);
                dl.AddText(new Vector2(p0.X + 1f, p0.Y + 27f), UiTheme.U32(current ? UiTheme.Primary : (hovered ? UiTheme.Text : UiTheme.TextMuted)), label);
                if (hovered)
                {
                    ImGui.SetTooltip(stain.Name + "（#" + stain.Id + "）\n点击立即染到「" + FineTuneSlotLabel(_fineTuneDyeSlot) + "」槽 " + (_fineTuneDyeChannel + 1));
                }
                ImGui.PopID();
                if (clicked) ApplyFineTuneStain(stain.Id, stain.Name);
            }
            ImGui.EndTable();
        }
    }

    // ---- Tab 3：7.0 眼镜（BonusItem）与发色 / 挑染 ----
    private void ApplyFineTuneGlasses(ushort id, string name)
    {
        if (!_appearance.IsAvailable) { SetToast("Glamourer 未连接，无法切换眼镜。", true); return; }
        bool ok = _appearance.TrySetGlasses(id);
        if (ok)
        {
            _fineTuneGlassesId = id;
            SetToast(id == 0 ? "已摘下眼镜" : "已戴上眼镜「" + name + "」（#" + id + "）");
        }
        else
        {
            SetToast("切换眼镜失败：请确认 Glamourer 已连接", true);
        }
    }

    private void ApplyFineTuneHairColors()
    {
        if (!_appearance.IsAvailable) { SetToast("Glamourer 未连接，无法应用发色。", true); return; }
        byte hair = (byte)Math.Clamp(_fineTuneHairColor, 0, 191);
        byte highlight = (byte)Math.Clamp(_fineTuneHighlightColor, 0, 191);
        bool ok = _appearance.TrySetHairColors(hair, _fineTuneHighlightEnabled, highlight);
        if (ok)
        {
            SetToast("已应用发色：发色 #" + hair + " · 挑染" + (_fineTuneHighlightEnabled ? "开启（#" + highlight + "）" : "关闭"));
        }
        else
        {
            SetToast("应用发色失败：请确认 Glamourer 已连接", true);
        }
    }

    private void DrawFineTuneGlassesAndHairTab(bool available)
    {
        if (available && !_fineTuneHairLoaded)
        {
            _fineTuneHairLoaded = true;
            if (_appearance.TryGetGlasses(out var curGlasses)) _fineTuneGlassesId = curGlasses;
            if (_appearance.TryGetHairColors(out var curHair, out var curHighlights, out var curHighlightColor))
            {
                _fineTuneHairColor = Math.Clamp((int)curHair, 0, 191);
                _fineTuneHighlightEnabled = curHighlights;
                _fineTuneHighlightColor = Math.Clamp((int)curHighlightColor, 0, 191);
            }
        }

        ImGui.TextColored(UiTheme.Primary, "👓 7.0 眼镜（BonusItem）");
        ImGui.SameLine();
        ImGui.TextDisabled("· 点击立即生效");
        ImGui.SetNextItemWidth(-1f);
        string glassesSearch = _fineTuneGlassesSearch ?? string.Empty;
        ImGui.InputTextWithHint("##ftGlassesSearch", "搜索眼镜名称 / 编号...", ref glassesSearch, 64);
        _fineTuneGlassesSearch = glassesSearch ?? string.Empty;
        var glasses = _indexService.Glasses;
        string query = (_fineTuneGlassesSearch ?? string.Empty).Trim();
        ImGui.BeginChild("##ftGlassesList", new Vector2(0f, 132f), false, ImGuiWindowFlags.None);
        {
            bool removeSelected = !_fineTuneGlassesId.HasValue || _fineTuneGlassesId.Value == 0;
            if (ImGui.Selectable("摘下眼镜 (0)##ftGlasses_0", removeSelected, ImGuiSelectableFlags.None, new Vector2(ImGui.GetContentRegionAvail().X, 24f)))
                ApplyFineTuneGlasses(0, "摘下眼镜");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("摘下脸部配饰（Glamourer BonusItem Glasses = 0）");
            int shown = 0;
            foreach (var g in glasses)
            {
                if (query.Length > 0
                    && g.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                    && g.Id.ToString().IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                shown++;
                bool selected = _fineTuneGlassesId.HasValue && _fineTuneGlassesId.Value == g.Id;
                if (ImGui.Selectable(g.Name + " (" + g.Id + ")##ftGlasses_" + g.Id, selected, ImGuiSelectableFlags.None, new Vector2(ImGui.GetContentRegionAvail().X, 24f)))
                    ApplyFineTuneGlasses(g.Id, g.Name);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("点击立即戴上「" + g.Name + "」（Glasses #" + g.Id + "）");
            }
            if (glasses.Count == 0) ImGui.TextDisabled("未读取到眼镜目录（游戏数据尚未就绪）。");
            else if (shown == 0 && query.Length > 0) ImGui.TextDisabled("没有匹配「" + query + "」的眼镜。");
        }
        ImGui.EndChild();

        ImGui.Dummy(new Vector2(1f, 2f));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(1f, 2f));
        ImGui.TextColored(UiTheme.Primary, "💇 发色 / 挑染");
        ImGui.SameLine();
        ImGui.TextDisabled("· 索引 0~191");
        bool hl = _fineTuneHighlightEnabled;
        if (ImGui.Checkbox("启用挑染##ftHighlightEnabled", ref hl))
        {
            _fineTuneHighlightEnabled = hl;
            ApplyFineTuneHairColors();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("开启 / 关闭挑染：勾选变化时立即应用（同时带上当前发色与挑染色索引）");
        int hair = Math.Clamp(_fineTuneHairColor, 0, 191);
        ImGui.SetNextItemWidth(MathF.Max(120f, ImGui.GetContentRegionAvail().X - 96f));
        if (ImGui.SliderInt("发色##ftHairColor", ref hair, 0, 191, "%d"))
            _fineTuneHairColor = Math.Clamp(hair, 0, 191);
        bool hairReleased = ImGui.IsItemDeactivatedAfterEdit();
        int highlightColor = Math.Clamp(_fineTuneHighlightColor, 0, 191);
        ImGui.SetNextItemWidth(MathF.Max(120f, ImGui.GetContentRegionAvail().X - 96f));
        if (ImGui.SliderInt("挑染色##ftHighlightColor", ref highlightColor, 0, 191, "%d"))
            _fineTuneHighlightColor = Math.Clamp(highlightColor, 0, 191);
        bool highlightReleased = ImGui.IsItemDeactivatedAfterEdit();
        if (hairReleased || highlightReleased) ApplyFineTuneHairColors();
        ImGui.TextDisabled("拖动释放后即时生效，也可以点下面的按钮手动应用。");
        using (UiTheme.PushButton(ButtonKind.Primary))
        {
            if (ImGui.Button("应用发色##ftApplyHair", new Vector2(0f, 30f))) ApplyFineTuneHairColors();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("立即调用 Glamourer 应用发色索引、挑染开关与挑染色索引（只改 Customize 里的发色相关字段）");
    }

    // ---- Tab 4：目标持久绑定 ----
    private string ResolveBoundTargetsLabel(TargetAppearanceBinding b)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(b.BoundCardId))
        {
            var card = _config.CharacterCards.FirstOrDefault(c => c != null && string.Equals(c.Id, b.BoundCardId, StringComparison.OrdinalIgnoreCase));
            parts.Add(card != null ? "角色卡「" + card.Name + "」" : "角色卡（已缺失）");
        }
        if (!string.IsNullOrWhiteSpace(b.BoundPresetId))
        {
            var preset = _config.Presets.FirstOrDefault(p => p != null && string.Equals(p.Id, b.BoundPresetId, StringComparison.OrdinalIgnoreCase));
            parts.Add(preset != null ? "套装「" + preset.Name + "」" : "套装（已缺失）");
        }
        return parts.Count == 0 ? "未绑定套装或角色卡" : string.Join(" + ", parts);
    }

    private void DrawFineTuneBindingsTab()
    {
        var bindings = _config.TargetBindings != null ? _config.TargetBindings.Where(b => b != null).ToList() : new List<TargetAppearanceBinding>();
        if (bindings.Count == 0)
        {
            ImGui.Dummy(new Vector2(1f, 24f));
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(UiTheme.TextMuted, "还没有设置目标持久绑定。");
            ImGui.Dummy(new Vector2(1f, 4f));
            ImGui.TextWrapped("在「我的搭配」或「角色卡」卡片上右键即可绑定当前选中的他人或宠物。");
            ImGui.PopTextWrapPos();
            return;
        }

        ImGui.TextDisabled("共 " + bindings.Count + " 条持久绑定 · 目标进入视野会自动应用一次");
        ImGui.Dummy(new Vector2(1f, 2f));
        float listH = MathF.Max(120f, ImGui.GetContentRegionAvail().Y - 2f);
        ImGui.BeginChild("##ftBindingList", new Vector2(0f, listH), false, ImGuiWindowFlags.None);
        for (int i = 0; i < bindings.Count; i++)
        {
            var b = bindings[i];
            ImGui.PushID(i);
            string name = string.IsNullOrWhiteSpace(b.TargetName) ? "（未命名目标）" : b.TargetName.Trim();
            var dl = ImGui.GetWindowDrawList();
            ImGui.TextColored(b.Enabled ? UiTheme.Text : UiTheme.TextMuted, FitText(dl, "🎯 " + name, 210f));
            ImGui.SameLine();
            ImGui.TextDisabled("· " + TargetKindLabel(b.TargetKind));
            if (!b.Enabled)
            {
                ImGui.SameLine();
                ImGui.TextColored(UiTheme.WithAlpha(UiTheme.Amber, 0.95f), "· 已停用");
            }
            ImGui.TextDisabled("绑定：" + FitText(dl, ResolveBoundTargetsLabel(b), 318f));
            bool enabled = b.Enabled;
            if (ImGui.Checkbox("启用##ftBindEnable", ref enabled))
            {
                bool ok = _wardrobe.ToggleTargetBinding(b.Id, enabled);
                if (ok) SetToast((enabled ? "已启用" : "已停用") + "目标「" + name + "」的持久绑定" + (enabled ? "：目标在视野内会自动应用" : "：不再自动应用"));
                else SetToast("切换持久绑定状态失败：找不到这条绑定", true);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(b.Enabled ? "当前已启用：取消勾选后停用（目标进入视野不再自动应用）" : "当前已停用：勾选后重新启用（目标在视野内会再次自动生效）");
            ImGui.SameLine();
            using (UiTheme.PushPillButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("立即生效##ftBindApply", new Vector2(88f, 26f)))
                {
                    bool ok = _wardrobe.ReapplyTargetBindingNow(b, out var fb);
                    SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已对「" + name + "」立即应用持久绑定" : "立即应用失败") : fb, !ok);
                }
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("立即对当前视野内名字匹配的目标应用一次绑定（先角色卡 Customize，再套装外观）");
            ImGui.SameLine();
            using (UiTheme.PushButton(ButtonKind.Danger))
            {
                if (ImGui.Button("删除##ftBindDelete", new Vector2(60f, 26f)))
                {
                    if (_wardrobe.RemoveTargetBinding(b.Id)) SetToast("已删除目标「" + name + "」的持久绑定（已应用的外观不会回滚）");
                    else SetToast("删除持久绑定失败：找不到这条绑定", true);
                }
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("只删除这条持久绑定；已经应用到目标身上的外观不会回滚");
            ImGui.Dummy(new Vector2(1f, 4f));
            ImGui.Separator();
            ImGui.Dummy(new Vector2(1f, 4f));
            ImGui.PopID();
        }
        ImGui.EndChild();
    }

    // ===================== 导入 Glamourer 设计 =====================
    private static string ImportDesignDisplayName(Guid id, string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length > 0 ? trimmed : "未命名设计 " + id.ToString("N")[..8];
    }

    private void LoadImportGlamourerDesigns()
    {
        try
        {
            var designs = _appearance.GetGlamourerDesigns();
            _importDesigns = designs != null ? designs.ToList() : new List<(Guid Id, string Name)>();
        }
        catch
        {
            _importDesigns = new List<(Guid Id, string Name)>();
        }
    }

    private bool PresetNameExists(string? name)
    {
        var key = (name ?? string.Empty).Trim();
        if (key.Length == 0) return false;
        return _config.Presets != null && _config.Presets.Any(p => p != null && string.Equals((p.Name ?? string.Empty).Trim(), key, StringComparison.OrdinalIgnoreCase));
    }

    // 读取设计快照并新建同名套装；已存在同名套装或读取失败返回 false。
    private bool TryImportGlamourerDesign(Guid designId, string displayName)
    {
        if (PresetNameExists(displayName) || !_appearance.IsAvailable) return false;
        var b64 = _appearance.GetGlamourerDesignBase64(designId);
        if (string.IsNullOrWhiteSpace(b64)) return false;
        var preset = new ModPreset
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = displayName,
            GlamourerStateBase64 = b64,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _config.Presets.Add(preset);
        _saveConfig();
        return true;
    }

    private void ImportAllFilteredGlamourerDesigns(List<(Guid Id, string Name)> filtered)
    {
        if (!_appearance.IsAvailable) { SetToast("批量导入失败：Glamourer 未连接", true); return; }
        int imported = 0, skipped = 0, failed = 0;
        var failedNames = new List<string>();
        foreach (var d in filtered)
        {
            if (PresetNameExists(d.Name)) { skipped++; continue; }
            if (TryImportGlamourerDesign(d.Id, d.Name)) imported++;
            else if (PresetNameExists(d.Name)) skipped++;
            else { failed++; failedNames.Add(d.Name); }
        }
        if (imported == 0 && failed == 0)
        {
            SetToast(skipped > 0 ? "当前筛选的 " + skipped + " 个设计都已存在同名套装，没有新增" : "当前筛选下没有可导入的设计");
        }
        else if (failed == 0)
        {
            SetToast("已批量导入 " + imported + " 个 Glamourer 设计" + (skipped > 0 ? "（跳过 " + skipped + " 个同名）" : string.Empty));
        }
        else
        {
            string detail = failedNames.Count > 0 ? "（失败：" + string.Join("、", failedNames.Take(3)) + (failedNames.Count > 3 ? " 等" : string.Empty) + "）" : string.Empty;
            SetToast("批量导入完成：新增 " + imported + " 个，跳过同名 " + skipped + " 个，失败 " + failed + " 个" + detail, imported == 0);
        }
    }

    private void DrawImportGlamourerPopup()
    {
        PushWardrobePopupStyle(16f, 14f);
        SetNextWardrobePopupSizeCentered(470f, 500f);
        bool open = true;
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoResize;
        if (ImGui.BeginPopupModal(ImportGlamourerPopupTitle, ref open, flags))
        {
            bool available = _appearance.IsAvailable;
            if (ImGui.BeginTable("##impHeader", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
            {
                ImGui.TableSetupColumn("##impHeaderTitle", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("##impHeaderClose", ImGuiTableColumnFlags.WidthFixed, 30f);
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiTheme.Primary, "导入 Glamourer 设计");
                ImGui.SameLine();
                ImGui.TextDisabled("· 转为「我的搭配」");
                ImGui.TableNextColumn();
                if (ImGui.Button("✕##ImportGlamourerClose", new Vector2(28f, 24f))) ImGui.CloseCurrentPopup();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("关闭导入弹窗");
                ImGui.EndTable();
            }
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(UiTheme.TextMuted, "从本机 Glamourer 读取全部设计，导入后成为普通套装（可穿到自己身上、应用到目标或设为持久绑定）。已导入同名套装的设计会标记并跳过。");
            ImGui.PopTextWrapPos();
            ImGui.Dummy(new Vector2(1f, 2f));

            float availW = ImGui.GetContentRegionAvail().X;
            ImGui.SetNextItemWidth(MathF.Max(120f, availW - 76f));
            string importDesignSearch = _importDesignSearch ?? string.Empty;
            ImGui.InputTextWithHint("##impSearch", "搜索设计名称 / ID...", ref importDesignSearch, 64);
            _importDesignSearch = importDesignSearch ?? string.Empty;
            ImGui.SameLine();
            using (UiTheme.PushPillButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("刷新##impRefresh", new Vector2(68f, 26f))) LoadImportGlamourerDesigns();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("重新从 Glamourer 读取本机设计列表（在 Glamourer 里刚保存的设计需要刷新才会出现）");

            string query = (_importDesignSearch ?? string.Empty).Trim();
            var filtered = new List<(Guid Id, string Name)>();
            int importedTotal = 0;
            foreach (var d in _importDesigns)
            {
                string displayName = ImportDesignDisplayName(d.Id, d.Name);
                if (PresetNameExists(displayName)) importedTotal++;
                if (query.Length > 0
                    && displayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                    && d.Id.ToString("N").IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                    && d.Id.ToString("D").IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                filtered.Add((d.Id, displayName));
            }
            if (!available)
            {
                ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(UiTheme.WithAlpha(UiTheme.Amber, 0.95f), _importDesigns.Count > 0
                    ? "Glamourer 当前未连接：列表来自上次读取，暂时无法导入；连接后点「刷新」重试。"
                    : "Glamourer 当前未连接：连上 Glamourer 后点「刷新」读取本机设计。");
                ImGui.PopTextWrapPos();
            }
            else
            {
                ImGui.TextDisabled("共 " + _importDesigns.Count + " 个设计 · 已导入同名 " + importedTotal + " 个 · 当前筛选 " + filtered.Count + " 个");
            }
            ImGui.Dummy(new Vector2(1f, 2f));

            int pending = filtered.Count(d => !PresetNameExists(d.Name));
            float listH = MathF.Max(140f, ImGui.GetContentRegionAvail().Y - 44f);
            if (ImGui.BeginTable("##impList", 2, ImGuiTableFlags.ScrollY | ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg, new Vector2(0f, listH)))
            {
                ImGui.TableSetupColumn("设计", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 86f);
                if (filtered.Count == 0)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextDisabled(_importDesigns.Count == 0
                        ? (available ? "没有读取到本机 Glamourer 设计，可点「刷新」重试。" : "尚未读取设计，连接 Glamourer 后点「刷新」。")
                        : "没有匹配搜索条件的设计。");
                    ImGui.PopTextWrapPos();
                }
                for (int i = 0; i < filtered.Count; i++)
                {
                    var d = filtered[i];
                    bool exists = PresetNameExists(d.Name);
                    ImGui.TableNextRow();
                    ImGui.PushID(i);
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(exists ? UiTheme.TextMuted : UiTheme.Text, FitText(ImGui.GetWindowDrawList(), d.Name, MathF.Max(120f, ImGui.GetContentRegionAvail().X - 12f)));
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(d.Name + "\n设计 ID：" + d.Id.ToString("D") + (exists ? "\n已有同名套装：已标记，避免重复导入" : "\n尚未导入"));
                    ImGui.TableNextColumn();
                    if (exists)
                    {
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextColored(UiTheme.WithAlpha(UiTheme.Emerald, 0.80f), "✓ 已导入");
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip("已存在同名套装「" + d.Name + "」，不会重复导入。\n如需重新导入，请先在「我的搭配」里重命名或删除旧套装。");
                    }
                    else
                    {
                        float bw = MathF.Max(56f, ImGui.GetContentRegionAvail().X);
                        using (UiTheme.PushPillButton(ButtonKind.Primary))
                        {
                            ImGui.BeginDisabled(!available);
                            if (ImGui.Button("导入##impImportOne", new Vector2(bw, 26f)))
                            {
                                if (TryImportGlamourerDesign(d.Id, d.Name))
                                    SetToast("已把 Glamourer 设计「" + d.Name + "」导入为套装，可在「我的搭配」中使用");
                                else if (PresetNameExists(d.Name))
                                    SetToast("已存在同名套装「" + d.Name + "」，已跳过以免重复导入");
                                else if (!_appearance.IsAvailable)
                                    SetToast("导入失败：Glamourer 未连接", true);
                                else
                                    SetToast("导入失败：未能读取设计「" + d.Name + "」的数据（设计可能为空或已被删除）", true);
                            }
                            ImGui.EndDisabled();
                        }
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(available ? "读取该设计的 Base64 并新建一个同名套装（不会自动穿到身上）" : "Glamourer 未连接，暂时无法导入");
                    }
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }

            using (UiTheme.PushButton(ButtonKind.Primary))
            {
                ImGui.BeginDisabled(!available || pending == 0);
                if (ImGui.Button("导入当前筛选全部（" + pending + " 个待导入）##impImportAll", new Vector2(MathF.Max(160f, ImGui.GetContentRegionAvail().X), 32f)))
                    ImportAllFilteredGlamourerDesigns(filtered);
                ImGui.EndDisabled();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(pending == 0 ? "当前筛选下没有待导入的设计（没有匹配项或全部已导入同名套装）" : "按当前搜索条件批量导入全部未导入的设计；已有同名套装的会自动跳过，不会覆盖。");
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }
}
