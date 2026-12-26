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
    // ===================== 极简单行顶栏（搜索 + 排版 + 保存 + 设置） =====================
    private void DrawWardrobeToolbar()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        bool compact = _config.WardrobeCompactSidebar;
        const float btnH = 26f;
        const float gap = 5f;

        // 新手引导第 2 步（我的搭配）高亮的是「＋ 保存穿搭」真实按钮：竖版下也临时显示完整文案，方便用户对上号。
        bool fullSaveLabel = !compact || (_guideTourActive && _guideStep == 1);
        string saveLabel = fullSaveLabel ? "＋ 保存穿搭" : "＋保存";
        bool infoView = _config.WardrobeInfoViewMode;
        float wView = 38f;
        float wVert = 38f;
        float wWide = 38f;
        float wSave = _wardrobeCategory != "角色卡" ? ImGui.CalcTextSize(saveLabel).X + 14f : 0f;
        float wDiag = 38f;
        float wSettings = ImGui.CalcTextSize("设置").X + 14f;
        float wHelp = 24f;
        float wClear = _wardrobeSearch.Length > 0 ? 24f : 0f;

        float rightTotal = wView + gap + wVert + 2f + wWide + (wSave > 0f ? gap + wSave : 0f) + gap + wDiag + gap + wSettings + 3f + wHelp;
        float searchW = MathF.Max(70f, availW - rightTotal - gap - (wClear > 0f ? wClear + 3f : 0f));

        string hint = _wardrobeCategory == "我的搭配" ? "搜索搭配 / 备注 / 职业..."
            : _wardrobeCategory == "角色卡" ? "搜索角色卡 / 备注 / 种族..."
            : "搜索 Mod / 备注 / 标签 / 职业...";

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f, 4f));
        try
        {
            ImGui.SetNextItemWidth(searchW);
            ImGui.InputTextWithHint("##WardrobeSearch", hint, ref _wardrobeSearch, 80);

            if (wClear > 0f)
            {
                ImGui.SameLine(0f, 3f);
                using (UiTheme.PushPillButton(ButtonKind.Chip))
                {
                    if (ImGui.Button("✕##WardrobeSearchClear", new Vector2(wClear, btnH))) _wardrobeSearch = string.Empty;
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("清除搜索关键词");
            }

            ImGui.SameLine(0f, gap);
            using (UiTheme.PushPillButton(infoView ? ButtonKind.ChipActive : ButtonKind.Chip))
            {
                if (ImGui.Button((infoView ? "信息" : "画报") + "##WardrobeViewToggle", new Vector2(wView, btnH)))
                {
                    _config.WardrobeInfoViewMode = !infoView;
                    _saveConfig();
                    SetToast(_config.WardrobeInfoViewMode ? "已切换为「基础信息」视图" : "已切换为「画报图片」视图");
                }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(infoView
                    ? "当前：基础信息视图（清晰显示完整名称、作者与部位）\n点击切换回「画报图片」视图"
                    : "当前：画报图片视图（3:4 封面墙）\n点击切换为「基础信息」视图（适合未拍图的 Mod）");

            ImGui.SameLine(0f, gap);
            using (UiTheme.PushPillButton(compact ? ButtonKind.ChipActive : ButtonKind.Chip))
            {
                if (ImGui.Button("竖版##WardrobeVert", new Vector2(wVert, btnH))) SetWardrobeCompact(true);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("竖版侧边模式（2 列 3:4 竖卡，保留当前窗口位置）");

            ImGui.SameLine(0f, 2f);
            using (UiTheme.PushPillButton(!compact ? ButtonKind.ChipActive : ButtonKind.Chip))
            {
                if (ImGui.Button("宽屏##WardrobeWide", new Vector2(wWide, btnH))) SetWardrobeCompact(false);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("宽屏大墙模式（多列竖卡，保留当前窗口位置）");

            if (wSave > 0f)
            {
                ImGui.SameLine(0f, gap);
                using (UiTheme.PushPillButton(ButtonKind.Primary))
                {
                    if (ImGui.Button(saveLabel + "##WardrobeSaveOutfitBtn", new Vector2(wSave, btnH))) OpenSaveOutfitModal();
                    RememberGuideTarget(1);
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("把当前穿在身上的外观保存为「我的搭配」，可顺手绑定当前职业");
            }

            ImGui.SameLine(0f, gap);
            using (UiTheme.PushPillButton(ButtonKind.Chip))
            {
                if (ImGui.Button("排查##WardrobeProDiagBtn", new Vector2(wDiag, btnH)))
                {
                    _proDiagnosticView = true;
                    _indexService.RefreshLivePenumbraStatesAndConflicts();
                }
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("切换到「高级排查视图」：查看原始优先级、同路径冲突详情与批量标签");

            ImGui.SameLine(0f, gap);
            using (UiTheme.PushPillButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("设置##WardrobeSettingsBtn", new Vector2(wSettings, btnH))) _openSettings();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("打开 Mixwell 设置：外观 / 换装联动 / 截图连拍 / 自动提权 / 图库维护");

            ImGui.SameLine(0f, 3f);
            using (UiTheme.PushPillButton(_guideTourActive ? ButtonKind.ChipActive : ButtonKind.Chip))
            {
                if (ImGui.Button("?##WardrobeGuideIconBtn", new Vector2(wHelp, btnH))) ToggleGuideTour();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(_guideTourActive ? "关闭新手引导" : "7 步交互式新手引导");
        }
        finally
        {
            ImGui.PopStyleVar();
        }
    }

    // ===================== 常用快捷工具行 =====================
    // 真实可点的入口：兼容当前体型 / ✦ 精调 / 👠 高跟 / 外观 / 新手引导。
    // 同时它们也是聚光灯引导需要高亮的真实控件；目标矩形在各自控件绘制之后立刻记录。
    private void DrawWardrobeQuickTools()
    {
        const float btnH = 26f;
        const float gap = 6f;
        bool isModGallery = _wardrobeCategory != "我的搭配" && _wardrobeCategory != "角色卡";
        if (isModGallery)
        {
            ImGui.Checkbox("兼容当前体型##WardrobeBodyCompat", ref _wardrobeBodyCompatOnly);
            RememberGuideTarget(0);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("只显示兼容当前角色体型系的 Mod，避开跨系接缝裂缝。");
            ImGui.Dummy(new Vector2(1f, 1f));
        }

        using (UiTheme.PushPillButton(ButtonKind.Chip))
        {
            if (ImGui.Button("精调##WardrobeQuickFineTune", new Vector2(ImGui.CalcTextSize("精调").X + 24f, btnH)))
                _openFineTunePopup = true;
            RememberGuideTarget(2);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("精调：隐藏部位、7.0 双通道染色、眼镜与发色挑染、目标持久绑定");
        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(ButtonKind.Chip))
        {
            if (ImGui.Button("高跟##WardrobeQuickHeels", new Vector2(ImGui.CalcTextSize("高跟").X + 24f, btnH)))
                _openHeelPopup = true;
            RememberGuideTarget(3);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("SimpleHeels：三级自动调高跟与手动滑条，按鞋子记忆并随搭配保存");
        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(ButtonKind.Chip))
        {
            if (ImGui.Button("外观##WardrobeQuickAppearance", new Vector2(ImGui.CalcTextSize("外观").X + 24f, btnH)))
                _openAppearancePopup = true;
            RememberGuideTarget(6);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("外观：3 套皮肤 / 窗口透明度 / 卡片大小");
    }

    private void ComputeGalleryLayout(float availW, float gap, out int cols, out float cardW, out float cardH)
    {
        float targetW = Math.Clamp(_config.WardrobeCardWidth, 120f, 360f);
        float usableW = MathF.Max(120f, availW - 14f);
        cols = Math.Max(1, (int)MathF.Floor((usableW + gap) / (targetW + gap)));
        cardW = MathF.Max(110f, MathF.Floor((usableW - gap * (cols - 1)) / cols));
        cardH = MathF.Floor(cardW * 4f / 3f);
    }

    private void DrawWardrobeCardSizeBar()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        ComputeGalleryLayout(availW, 14f, out int cols, out _, out _);
        float cw = Math.Clamp(_config.WardrobeCardWidth, 120f, 360f);
        bool showReset = MathF.Abs(cw - 224f) > 1f;
        float resetW = showReset ? 42f : 0f;
        string colHint = $"{cols} 列";
        float hintW = ImGui.CalcTextSize(colHint).X + 6f;
        float labelW = ImGui.CalcTextSize("卡片大小").X + 8f;
        float sliderW = Math.Clamp(availW - labelW - hintW - resetW - 16f, 96f, 220f);

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6f, 2f));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
        try
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiTheme.TextDim, "卡片大小");
            ImGui.SameLine(0f, 6f);
            ImGui.SetNextItemWidth(sliderW);
            if (ImGui.SliderFloat("##WardrobeCardSizeInline", ref cw, 120f, 360f, "%.0f px"))
            {
                _config.WardrobeCardWidth = Math.Clamp(cw, 120f, 360f);
                _scheduleSaveConfig();
            }
            if (ImGui.IsItemDeactivatedAfterEdit()) _saveConfig();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("拖动调节竖版与宽屏的画报卡片大小与每行列数（120 ~ 360 px）");
            ImGui.SameLine(0f, 6f);
            ImGui.TextDisabled(colHint);
            if (showReset)
            {
                ImGui.SameLine(0f, 6f);
                using (UiTheme.PushButton(ButtonKind.Chip))
                {
                    if (ImGui.SmallButton("默认##ResetCardWInline"))
                    {
                        _config.WardrobeCardWidth = 224f;
                        _saveConfig();
                    }
                }
            }
        }
        finally
        {
            ImGui.PopStyleVar(2);
        }
    }

    private void DrawWardrobeCaptureBanner()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.WithAlpha(UiTheme.SelectionBg, 0.72f));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 5f));
        try
        {
            ImGui.BeginChild("##WardrobeCapBanner", new Vector2(availW, 34f), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            try
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiTheme.Primary, "● 正在后台批量抓拍封面…");
                ImGui.SameLine(MathF.Max(160f, ImGui.GetContentRegionAvail().X - 76f));
                using (UiTheme.PushPillButton(ButtonKind.Danger))
                {
                    if (ImGui.Button("暂停拍图##WardrobeStopCap", new Vector2(76f, 24f)))
                    {
                        _autoCapture.RequestPause();
                        SetToast("正在暂停连拍并还原外观…");
                    }
                }
            }
            finally
            {
                ImGui.EndChild();
            }
        }
        finally
        {
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor(1);
        }
    }

    private void DrawWardrobeQuickRow()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        const float gap = 6f;
        const float btnH = 24f;

        if (_wardrobeCollectionCacheUtc == DateTime.MinValue || (DateTime.UtcNow - _wardrobeCollectionCacheUtc).TotalSeconds >= WardrobeCollectionCacheSeconds)
            RefreshWardrobeCollectionCache();

        string roleText = $"{_wardrobeCurrentJobName} · {_wardrobeCurrentRaceName}";
        float wRole = ImGui.CalcTextSize(roleText).X + 16f;
        float wFine = ImGui.CalcTextSize("✦ 精调").X + 18f;
        float wGuide = ImGui.CalcTextSize("新手引导").X + 18f;

        string currentName = string.IsNullOrWhiteSpace(_wardrobeCurrentCollectionName)
            ? (_modSource.IsAvailable ? "未选择" : "Penumbra 未连接")
            : _wardrobeCurrentCollectionName.Trim();
        const string prefix = "集合 ";
        const string suffix = " ▾";
        float maxButtonW = Math.Clamp(availW - wFine - wGuide - wRole - gap * 3f, 96f, 220f);
        float nameMaxW = MathF.Max(18f, maxButtonW - 20f - ImGui.CalcTextSize(prefix).X - ImGui.CalcTextSize(suffix).X);
        string label = prefix + FitTextToWidth(currentName, nameMaxW) + suffix;
        float wColl = Math.Clamp(ImGui.CalcTextSize(label).X + 18f, 92f, maxButtonW);

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f, 3f));
        bool clicked;
        using (UiTheme.PushPillButton(ButtonKind.Chip))
        {
            clicked = ImGui.Button(label + "##WardrobeCollectionSwitch", new Vector2(wColl, btnH));
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Penumbra 本地角色集合\n当前：" + currentName + "\n点击展开切换");
        if (clicked)
        {
            RefreshWardrobeCollectionCache();
            ImGui.OpenPopup("Penumbra 集合##WardrobeCollectionPopup");
        }
        DrawWardrobeCollectionPopup();

        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(_openFineTunePopup ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button("✦ 精调##WardrobeFineTuneBtn", new Vector2(wFine, btnH))) _openFineTunePopup = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("精调：染色、头盔/面罩/武器开关、7.0 眼镜与发型发色微调");

        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(ButtonKind.Chip))
        {
            if (ImGui.Button("新手引导##WardrobeGuideBtn", new Vector2(wGuide, btnH))) ToggleGuideTour();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Mixwell 新手引导 · 功能速查");
        ImGui.PopStyleVar();

        // 右对齐柔和角色胶囊（职业 · 种族）
        float remainW = availW - wColl - wFine - wGuide - gap * 3f;
        if (remainW >= 64f)
        {
            string fittedRole = FitTextToWidth(roleText, remainW - 14f);
            Vector2 rsz = ImGui.CalcTextSize(fittedRole);
            float pillW = rsz.X + 14f;
            ImGui.SameLine();
            Vector2 sp = ImGui.GetCursorScreenPos();
            float rightX = sp.X + MathF.Max(0f, ImGui.GetContentRegionAvail().X - pillW);
            Vector2 p0 = new(rightX, sp.Y);
            Vector2 p1 = new(rightX + pillW, sp.Y + btnH);
            ImDrawListPtr dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p0, p1, UiTheme.U32(UiTheme.WithAlpha(UiTheme.PanelBg, 0.80f)), btnH * 0.5f);
            dl.AddRect(p0, p1, UiTheme.U32(UiTheme.WithAlpha(UiTheme.BorderSoft, 0.55f)), btnH * 0.5f, ImDrawFlags.RoundCornersAll, 1f);
            dl.AddText(new Vector2(p0.X + 7f, p0.Y + (btnH - rsz.Y) * 0.5f), UiTheme.U32(UiTheme.TextMuted), fittedRole);
            ImGui.Dummy(new Vector2(1f, btnH));
        }
    }

    /// <summary>按可用像素宽度截断文本并补省略号（按文本元素截取，不拆代理对）。</summary>
    private static string FitTextToWidth(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (ImGui.CalcTextSize(text).X <= maxWidth) return text;
        const string ellipsis = "…";
        if (ImGui.CalcTextSize(ellipsis).X > maxWidth) return string.Empty;
        var info = new StringInfo(text);
        for (int take = info.LengthInTextElements - 1; take >= 1; take--)
        {
            var candidate = info.SubstringByTextElements(0, take) + ellipsis;
            if (ImGui.CalcTextSize(candidate).X <= maxWidth) return candidate;
        }
        return ellipsis;
    }

    /// <summary>刷新集合列表与当前集合的轻量缓存（仅在缓存过期、打开下拉或手动刷新时调用，绝不每帧 IPC）。</summary>
    private void RefreshWardrobeCollectionCache()
    {
        _wardrobeCollectionCacheUtc = DateTime.UtcNow;
        try
        {
            _wardrobeCollectionCache = _modSource.IsAvailable
                ? _modSource.GetCollections()
                : Array.Empty<(Guid Id, string Name)>();
        }
        catch
        {
            _wardrobeCollectionCache = Array.Empty<(Guid Id, string Name)>();
        }
        try
        {
            var current = _modSource.IsAvailable ? _modSource.GetCurrentCollection() : null;
            _wardrobeCurrentCollectionId = current.HasValue ? current.Value.Id : Guid.Empty;
            _wardrobeCurrentCollectionName = current.HasValue ? (current.Value.Name ?? string.Empty) : string.Empty;
        }
        catch
        {
            _wardrobeCurrentCollectionId = Guid.Empty;
            _wardrobeCurrentCollectionName = string.Empty;
        }
        try
        {
            _wardrobePassiveIssue = _wardrobe.DiagnoseCurrentEnabledClothingIssues();
        }
        catch { /* 忽略被动诊断异常 */ }
    }

    private void DrawWardrobeCollectionPopup()
    {
        PushWardrobePopupStyle(14f, 12f);
        try
        {
            if (ImGui.BeginPopup("Penumbra 集合##WardrobeCollectionPopup", WardrobePopupFlags))
            {
                try
                {
                    ImGui.TextColored(UiTheme.Primary, "✦ Penumbra 集合");
                    ImGui.SameLine();
                    if (ImGui.SmallButton("刷新##WardrobeCollectionRefresh")) RefreshWardrobeCollectionCache();
                    ImGui.Dummy(new Vector2(1f, 2f));

                    if (!_modSource.IsAvailable)
                    {
                        ImGui.TextDisabled("Penumbra 未连接，无法读取集合列表。");
                    }
                    else
                    {
                        var collections = _wardrobeCollectionCache;
                        if (collections.Count == 0)
                        {
                            ImGui.TextDisabled("没有可用的 Penumbra 集合。");
                        }
                        else
                        {
                            const float listWidth = 250f;
                            float listHeight = MathF.Min(collections.Count, 11) * 24f + 8f;
                            Guid? pendingId = null;
                            string pendingName = string.Empty;
                            ImGui.BeginChild("##WardrobeCollectionList", new Vector2(listWidth, listHeight), false, ImGuiWindowFlags.NoSavedSettings);
                            try
                            {
                                foreach (var (id, rawName) in collections)
                                {
                                    var name = string.IsNullOrWhiteSpace(rawName) ? "（未命名集合）" : rawName.Trim();
                                    bool isCurrent = _wardrobeCurrentCollectionId != Guid.Empty && _wardrobeCurrentCollectionId == id;
                                    ImGui.PushID(id.ToString("N"));
                                    try
                                    {
                                        if (ImGui.Selectable((isCurrent ? "● " : "    ") + FitTextToWidth(name, listWidth - 44f), isCurrent))
                                        {
                                            pendingId = id;
                                            pendingName = name;
                                        }
                                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(isCurrent ? name + "\n（当前集合）" : name);
                                    }
                                    finally
                                    {
                                        ImGui.PopID();
                                    }
                                }
                            }
                            finally
                            {
                                ImGui.EndChild();
                            }

                            if (pendingId.HasValue)
                            {
                                if (_modSource.TrySetLocalPlayerCollection(pendingId.Value))
                                {
                                    _wardrobeCurrentCollectionId = pendingId.Value;
                                    _wardrobeCurrentCollectionName = pendingName;
                                    _wardrobeCollectionCacheUtc = DateTime.UtcNow;
                                    _indexService.RefreshLivePenumbraStatesAndConflicts();
                                    SetToast($"已切换 Penumbra 集合为「{pendingName}」");
                                    ImGui.CloseCurrentPopup();
                                }
                                else
                                {
                                    SetToast($"切换 Penumbra 集合「{pendingName}」失败，请查看日志", true);
                                }
                            }
                        }
                    }
                }
                finally
                {
                    ImGui.EndPopup();
                }
            }
        }
        finally
        {
            PopWardrobePopupStyle();
        }
    }

    // ===================== 紧凑状态与快捷操作坞 =====================
    private void DrawWardrobeStatusBar()
    {
        string worn = BuildWornSummary();
        float w = ImGui.GetContentRegionAvail().X;
        if (w < 60f) w = 60f;

        // 真正发生同时穿戴冲突时才显示醒目暖黄提醒
        if (_wardrobeConflictWarning.Length > 0)
        {
            string warn = "[冲突] " + _wardrobeConflictWarning;
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(UiTheme.Amber, warn);
            ImGui.PopTextWrapPos();
            ImGui.Dummy(new Vector2(1f, 0f));
        }

        // 被动排查提醒（缺基础素体 / 未开动态提权导致多素体或 Mod 覆盖冲突）
        if (_wardrobePassiveIssue != null)
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(UiTheme.Amber, "[排查] " + _wardrobePassiveIssue.Message);
            ImGui.PopTextWrapPos();
            bool hasFix = !string.IsNullOrWhiteSpace(_wardrobePassiveIssue.FixLabel);
            if (hasFix)
            {
                using (UiTheme.PushPillButton(ButtonKind.ChipActive))
                {
                    if (ImGui.SmallButton(_wardrobePassiveIssue.FixLabel + "##PassiveFix"))
                    {
                        bool fixedOk = _wardrobe.TryApplyPassiveIssueFix(_wardrobePassiveIssue, out var fixFb);
                        if (fixedOk && _wardrobePassiveIssue.NeedsEnableDynamicPriority) _saveConfig();
                        _wardrobePassiveIssue = fixedOk ? _wardrobe.DiagnoseCurrentEnabledClothingIssues() : _wardrobePassiveIssue;
                        SetToast(fixFb, !fixedOk);
                    }
                }
                ImGui.SameLine(0f, 6f);
            }
            using (UiTheme.PushPillButton(ButtonKind.Chip))
            {
                if (ImGui.SmallButton("忽略##PassiveDismiss"))
                    _wardrobePassiveIssue = null;
            }
            ImGui.Dummy(new Vector2(1f, 2f));
        }

        // 紧凑两行操作坞：Row 1 保留「当前穿戴」摘要 + 右侧「职业·种族」；Row 2 常用高频动作（含✦精调与随机）。
        const float dockH = 66f;
        Vector2 dockP0 = ImGui.GetCursorScreenPos();
        ImDrawListPtr parentDl = ImGui.GetWindowDrawList();

        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.WithAlpha(UiTheme.PanelBg, 0.72f * _config.WindowBgAlpha));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 8f));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f, 4f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(5f, 5f));
        try
        {
            ImGui.BeginChild("##WardrobeStatusBar", new Vector2(w, dockH), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            try
            {
                // 第一行：[穿戴] 标签 + 清晰可读的单行截断摘要（悬停看全） + 右侧柔和角色信息
                float innerW = ImGui.GetContentRegionAvail().X;
                string roleText = $"{_wardrobeCurrentJobName} · {_wardrobeCurrentRaceName}";
                Vector2 roleSz = ImGui.CalcTextSize(roleText);
                float roleW = MathF.Min(roleSz.X + 4f, innerW * 0.36f);
                const string tagText = "穿戴";
                Vector2 tagSz = ImGui.CalcTextSize(tagText);
                float tagW = tagSz.X + 12f;
                float tagH = tagSz.Y + 4f;
                Vector2 row1Pos = ImGui.GetCursorScreenPos();
                ImDrawListPtr dl = ImGui.GetWindowDrawList();
                dl.AddRectFilled(row1Pos, row1Pos + new Vector2(tagW, tagH), UiTheme.U32(UiTheme.TagBg), 6f);
                dl.AddText(new Vector2(row1Pos.X + 6f, row1Pos.Y + 2f), UiTheme.U32(UiTheme.TagText), tagText);

                float summaryMaxW = MathF.Max(40f, innerW - tagW - roleW - 14f);
                string summaryFit = FitTextToWidth(worn, summaryMaxW);
                Vector2 sumPos = new(row1Pos.X + tagW + 7f, row1Pos.Y + 2f);
                dl.AddText(sumPos, UiTheme.U32(UiTheme.Text), summaryFit);
                string roleFit = FitTextToWidth(roleText, roleW);
                Vector2 roleFitSz = ImGui.CalcTextSize(roleFit);
                dl.AddText(new Vector2(row1Pos.X + innerW - roleFitSz.X, row1Pos.Y + 2f), UiTheme.U32(UiTheme.TextDim), roleFit);

                ImGui.SetCursorScreenPos(row1Pos);
                ImGui.InvisibleButton("##WornSummaryHit", new Vector2(innerW, tagH));
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("当前穿戴：" + worn + "\n当前角色：" + roleText);

                // 第二行：高频动作胶囊一字排开（保留 / 还原 / 上一件 / 生效 / ✦精调 / 随机）
                const float btnH = 24f;
                bool tight = innerW < 410f;
                using (UiTheme.PushButton(ButtonKind.Secondary))
                {
                    if (ImGui.Button((tight ? "保留" : "保留穿搭") + "##WCommit", new Vector2(0f, btnH)))
                    {
                        bool ok = _wardrobe.CommitTemporaryOutfit(out var fb);
                        SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已保留当前穿搭" : "保留穿搭失败") : fb, !ok);
                    }
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("把衣橱临时试穿的外观固定保留在身上");
                ImGui.SameLine(0f, 5f);
                using (UiTheme.PushButton(ButtonKind.Secondary))
                {
                    if (ImGui.Button("还原##WRestore", new Vector2(0f, btnH)))
                    {
                        _wardrobe.RestoreBeforeWardrobe(out var fb);
                        SetToast(string.IsNullOrWhiteSpace(fb) ? "已还原到进入衣橱前的穿搭" : fb);
                    }
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("还原到打开衣橱之前的样子");
                ImGui.SameLine(0f, 5f);
                using (UiTheme.PushButton(ButtonKind.Secondary))
                {
                    if (ImGui.Button("上一件##WPrev", new Vector2(0f, btnH)))
                    {
                        bool ok = _wardrobe.RevertToPrevious(out var fb);
                        SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已切回上一件（AB 对比）" : "没有更早的一件可切回") : fb, !ok);
                    }
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("AB 对比：切回上一件试穿过的外观");
                ImGui.SameLine(0f, 5f);
                using (UiTheme.PushButton(ButtonKind.Secondary))
                {
                    if (ImGui.Button((tight ? "生效" : "身上生效") + "##WWorn", new Vector2(0f, btnH))) _openWornPreviewPopup = true;
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("查看当前身上已启用的外观 Mod，可调子选项 / 定位 / 改备注");
                ImGui.SameLine(0f, 5f);
                using (UiTheme.PushButton(_openFineTunePopup ? ButtonKind.ChipActive : ButtonKind.Secondary))
                {
                    if (ImGui.Button("精调##WFineTune", new Vector2(0f, btnH))) _openFineTunePopup = true;
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("精调：染色 / 开关 / 眼镜与发色 / 高跟 / 目标绑定");
                ImGui.SameLine(0f, 5f);
                using (UiTheme.PushButton(ButtonKind.Secondary))
                {
                    if (ImGui.Button("随机##WRandom", new Vector2(0f, btnH))) RollRandomInPool();
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("只在当前分类 + 当前筛选 / 收藏池中随机，自动跳过「不参与随机」");
            }
            finally
            {
                ImGui.EndChild();
            }
        }
        finally
        {
            ImGui.PopStyleVar(5);
            ImGui.PopStyleColor(1);
        }

        // 外框微光细描边 + 左侧主题色点缀条
        parentDl.AddRect(dockP0, dockP0 + new Vector2(w, dockH), UiTheme.U32(UiTheme.WithAlpha(UiTheme.BorderSoft, 0.55f)), 10f, ImDrawFlags.RoundCornersAll, 1f);
        parentDl.AddRectFilled(dockP0 + new Vector2(1f, 9f), dockP0 + new Vector2(3.5f, dockH - 9f), UiTheme.U32(UiTheme.WithAlpha(UiTheme.Primary, 0.80f)), 2f);
    }

    private string BuildWornSummary()
    {
        var parts = new List<string>();
        if (_wardrobe.ActiveTemporaryMods != null)
        {
            foreach (var kv in _wardrobe.ActiveTemporaryMods)
            {
                if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                string name = _indexService.GetSnapshot()?.FirstOrDefault(m => string.Equals(m.DirectoryName, kv.Value, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? kv.Value;
                parts.Add(name);
                if (parts.Count >= 3) break;
            }
        }
        if (parts.Count == 0)
        {
            string? activePreset = _presetService.ActivePresetId;
            var preset = _config.Presets.FirstOrDefault(p => !string.IsNullOrEmpty(activePreset) && p.Id == activePreset);
            if (preset != null) parts.Add("套装「" + preset.Name + "」");
        }
        return parts.Count == 0 ? "原版外观 / 尚未试穿" : string.Join(" · ", parts);
    }

    private void RollRandomInPool()
    {
        List<string> pool = new();
        List<string> excluded = new();
        List<string> poolLabels = new();
        if (_wardrobeCategory == "我的搭配")
        {
            foreach (var p in _config.Presets)
            {
                if (!PresetMatchesSearch(p)) continue;
                pool.Add(p.Id); poolLabels.Add(p.Name);
                if (_config.RandomExcludedMods.Contains("preset_" + p.Id)) excluded.Add(p.Id);
            }
        }
        else if (_wardrobeCategory == "角色卡")
        {
            foreach (var c in _config.CharacterCards)
            {
                if (!CharacterCardMatchesSearch(c)) continue;
                pool.Add(c.Id); poolLabels.Add(c.Name);
                if (_config.RandomExcludedMods.Contains("occard_" + c.Id)) excluded.Add(c.Id);
            }
        }
        else
        {
            foreach (var m in GetFilteredMods(_wardrobeCategory))
            {
                pool.Add(m.DirectoryName); poolLabels.Add(m.DisplayName);
                if (_config.RandomExcludedMods.Contains(m.DirectoryName)) excluded.Add(m.DirectoryName);
            }
        }
        var candidates = new List<int>();
        for (int i = 0; i < pool.Count; i++) if (!excluded.Contains(pool[i])) candidates.Add(i);
        if (candidates.Count == 0)
        {
            SetToast(pool.Count == 0 ? "当前分类 / 筛选池里没有可随机的项目" : "池里的项目都被标为「不参与随机」了", true);
            return;
        }
        int pick = candidates[System.Random.Shared.Next(candidates.Count)];
        string id = pool[pick];
        string label = poolLabels[pick];
        _wardrobeRandomPick = id;
        _wardrobeRandomLabel = label;
        _wardrobePoolKey = string.Empty;
        if (_wardrobeCategory == "我的搭配")
        {
            var p = _config.Presets.FirstOrDefault(x => x.Id == id);
            if (p == null) return;
            bool ok = _presetService.ApplyPreset(p, out var fb);
            _wardrobePassiveIssue = ok ? _wardrobe.DiagnosePassiveIssuesForPreset(p) : null;
            SetToast(ok ? "🎲 随机到套装「" + label + "」" + (string.IsNullOrWhiteSpace(fb) ? string.Empty : "：" + fb) : "随机套用失败：" + fb, !ok);
        }
        else if (_wardrobeCategory == "角色卡")
        {
            var c = _config.CharacterCards.FirstOrDefault(x => x.Id == id);
            if (c == null) return;
            bool ok = ApplyCharacterCardToSelf(c);
            SetToast(ok ? "🎲 随机到角色卡「" + label + "」" : "随机变身失败", !ok);
        }
        else
        {
            var m = _indexService.GetSnapshot()?.FirstOrDefault(x => string.Equals(x.DirectoryName, id, StringComparison.OrdinalIgnoreCase));
            var scope = ScopeForCategory(_wardrobeCategory);
            if (m == null || scope == null) return;
            TryApplyModInCategory(m, scope.Value, true);
        }
    }

}
