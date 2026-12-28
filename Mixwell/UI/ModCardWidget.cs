using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;

namespace ModAtlas.UI;

public readonly struct ModCardViewModel
{
    public string Id { get; init; }
    public string Title { get; init; }
    public string PlaceholderSubtext { get; init; }
    public IDalamudTextureWrap? CoverTexture { get; init; }
    public bool IsWorn { get; init; }
    public bool IsSelected { get; init; }
    public bool IsMultiSlotSet { get; init; }
    public bool HasOptions { get; init; }
    public bool IsOptionsOpen { get; init; }
    public bool IsRaceIncompatible { get; init; }
}

public readonly struct ModCardInteraction
{
    public bool CardClicked { get; init; }
    public bool GearClicked { get; init; }
    public bool Hovered { get; init; }
}

/// <summary>
/// Mixwell 3.0 纯 ImDrawList 自绘组件库（零业务耦合）：
/// 海报级全铺 3:4 封面卡（底部柔和渐变浮字 + 无图衣架占位 + Lerp 微动效 + 防穿透）、
/// 无框侧边栏分类项、幽灵顶栏胶囊按钮、底部试穿胶囊与 5 秒撤回提示条。
/// </summary>
public static class ModCardWidget
{
    private static readonly Dictionary<string, float> HoverAnimStates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// object-fit: cover UV 计算；竖图使用 verticalBias（默认 0.25f 偏顶取景）避免裁切人物头部。
    /// </summary>
    public static (Vector2 Uv0, Vector2 Uv1) CalcCoverUv(float texW, float texH, float boxW, float boxH, float verticalBias = 0.25f)
    {
        if (texW <= 1f || texH <= 1f || boxW <= 1f || boxH <= 1f)
            return (Vector2.Zero, Vector2.One);

        float texAspect = texW / texH;
        float boxAspect = boxW / boxH;

        if (texAspect > boxAspect)
        {
            float visibleU = boxAspect / texAspect;
            float u0 = (1f - visibleU) * 0.5f;
            return (new Vector2(u0, 0f), new Vector2(u0 + visibleU, 1f));
        }
        else
        {
            float visibleV = texAspect / boxAspect;
            float v0 = Math.Clamp((1f - visibleV) * verticalBias, 0f, 1f - visibleV);
            return (new Vector2(0f, v0), new Vector2(1f, v0 + visibleV));
        }
    }

    /// <summary>
    /// 按实际中文像素宽度智能截断并追加省略号，不从汉字中间硬劈。
    /// </summary>
    public static string TruncateWithEllipsis(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 8f) return string.Empty;
        if (ImGui.CalcTextSize(text).X <= maxWidth) return text;

        const string ellipsis = "...";
        float ellipsisW = ImGui.CalcTextSize(ellipsis).X;
        float avail = maxWidth - ellipsisW;
        if (avail <= 0f) return ellipsis;

        int lo = 0;
        int hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (ImGui.CalcTextSize(text.AsSpan(0, mid)).X <= avail)
                lo = mid;
            else
                hi = mid - 1;
        }
        return lo <= 0 ? ellipsis : string.Concat(text.AsSpan(0, lo), ellipsis);
    }

    /// <summary>
    /// 海报式 5 层精绘 Mod 封面卡片（封面全铺 + 底部柔焦暗色渐变浮字）。
    /// </summary>
    public static ModCardInteraction DrawModCard(in ModCardViewModel vm, float cardW, float cardH)
    {
        float rounding = Theme.Scale(Theme.Rounding);
        float padX = Theme.Scale(10f);
        var p0 = Theme.Snap(ImGui.GetCursorScreenPos());
        var p1 = Theme.Snap(new Vector2(p0.X + cardW, p0.Y + cardH));
        var dl = ImGui.GetWindowDrawList();

        // 防点击穿透：允许右下角 ⚙ 按钮叠在主卡热区上方独立响应
        ImGui.InvisibleButton($"##card_{vm.Id}", new Vector2(cardW, cardH));
        ImGui.SetItemAllowOverlap();
        bool cardHovered = ImGui.IsItemHovered();
        bool cardClicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

        bool gearHovered = false;
        bool gearClicked = false;
        float gearSize = Theme.Scale(24f);
        var gearPos = Theme.Snap(new Vector2(p1.X - gearSize - Theme.Scale(8f), p1.Y - gearSize - Theme.Scale(7f)));

        if (vm.HasOptions)
        {
            var savedCursor = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(gearPos);
            ImGui.InvisibleButton($"##gear_{vm.Id}", new Vector2(gearSize, gearSize));
            gearHovered = ImGui.IsItemHovered();
            gearClicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);
            ImGui.SetCursorScreenPos(savedCursor);
        }

        bool anyHovered = cardHovered || gearHovered;
        float prevT = HoverAnimStates.TryGetValue(vm.Id, out var tVal) ? tVal : 0f;
        float targetT = anyHovered ? 1f : 0f;
        float dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0.001f, 0.1f);
        float hoverT = prevT + (targetT - prevT) * Math.Clamp(dt * 12f, 0f, 1f);
        HoverAnimStates[vm.Id] = hoverT;

        // ── 第 1 层：底板层 ──
        uint bgCol = Theme.LerpU32(Theme.HexCard, Theme.HexCardHover, hoverT);
        dl.AddRectFilled(p0, p1, bgCol, rounding, ImDrawFlags.RoundCornersAll);

        // ── 第 2 层：海报全铺封面层（四角圆角，偏顶 object-fit: cover）──
        if (vm.CoverTexture != null)
        {
            var (uv0, uv1) = CalcCoverUv(vm.CoverTexture.Width, vm.CoverTexture.Height, cardW, cardH, 0.25f);
            dl.AddImageRounded(vm.CoverTexture.Handle, p0, p1, uv0, uv1, 0xFFFFFFFF, rounding, ImDrawFlags.RoundCornersAll);
        }
        else
        {
            uint gradTop = Theme.LerpU32(Theme.HexCardPlaceholderTop, Theme.HexCardHover, hoverT * 0.5f);
            uint gradBot = Theme.HexToU32(Theme.HexCardPlaceholderBottom);
            dl.AddRectFilledMultiColor(p0, p1, gradTop, gradTop, gradBot, gradBot);

            // 居中克制的衣橱占位图标 + 极淡作者小字
            float centerX = p0.X + cardW * 0.5f;
            float centerY = p0.Y + cardH * 0.44f;
            ImGui.PushFont(UiBuilder.IconFont);
            var phIcon = FontAwesomeIcon.Tshirt.ToIconString();
            var isz = ImGui.CalcTextSize(phIcon);
            dl.AddText(Theme.Snap(new Vector2(centerX - isz.X * 0.5f, centerY - isz.Y * 0.5f)), Theme.HexToU32(Theme.HexDim, 0x66), phIcon);
            ImGui.PopFont();

            if (!string.IsNullOrWhiteSpace(vm.PlaceholderSubtext))
            {
                var sub = TruncateWithEllipsis(vm.PlaceholderSubtext, cardW - padX * 2f);
                var subSz = ImGui.CalcTextSize(sub);
                dl.AddText(Theme.Snap(new Vector2(centerX - subSz.X * 0.5f, centerY + isz.Y * 0.5f + Theme.Scale(8f))), Theme.HexToU32(Theme.HexDim, 0x99), sub);
            }
        }

        // ── 底部柔焦暗色渐变遮罩（让文字直接优雅浮在封面左下角，不再硬切一刀）──
        float scrimTopY = Theme.Snap(p0.Y + cardH * 0.62f);
        float scrimSolidY = Theme.Snap(p1.Y - Theme.Scale(28f));
        uint scrimTransparent = Theme.HexToU32(Theme.HexPosterScrim, 0x00);
        uint scrimDeep = Theme.HexToU32(Theme.HexPosterScrim, 0xD2);
        dl.AddRectFilledMultiColor(
            new Vector2(p0.X, scrimTopY),
            new Vector2(p1.X, scrimSolidY),
            scrimTransparent, scrimTransparent, scrimDeep, scrimDeep);
        dl.AddRectFilled(
            new Vector2(p0.X, scrimSolidY - 1f),
            p1,
            scrimDeep,
            rounding,
            ImDrawFlags.RoundCornersBottom);

        // ── 第 3 层：极简磨砂角标层（无硬框线，高亮白图清晰可读）──
        float badgePadX = Theme.Scale(6f);
        float badgePadY = Theme.Scale(2f);
        float badgeMargin = Theme.Scale(8f);

        if (vm.IsMultiSlotSet)
        {
            const string setTag = "套";
            var ts = ImGui.CalcTextSize(setTag);
            var bMin = Theme.Snap(new Vector2(p0.X + badgeMargin, p0.Y + badgeMargin));
            var bMax = Theme.Snap(new Vector2(bMin.X + ts.X + badgePadX * 2f, bMin.Y + ts.Y + badgePadY * 2f));
            dl.AddRectFilled(bMin, bMax, Theme.HexToU32(Theme.HexBadgeBackdrop, 0xAA), Theme.Scale(4f));
            dl.AddText(new Vector2(bMin.X + badgePadX, bMin.Y + badgePadY), Theme.HexToU32(Theme.HexText, 0xE6), setTag);
        }

        if (vm.IsWorn)
        {
            float r = Theme.Scale(10f);
            var center = Theme.Snap(new Vector2(p1.X - badgeMargin - r, p0.Y + badgeMargin + r));
            dl.AddCircleFilled(center, r + Theme.Scale(1.5f), Theme.HexToU32(Theme.HexBadgeBackdrop, 0xB8));
            dl.AddCircleFilled(center, r, Theme.HexToU32(Theme.HexCyan));
            ImGui.PushFont(UiBuilder.IconFont);
            var checkIcon = FontAwesomeIcon.Check.ToIconString();
            var checkSize = ImGui.CalcTextSize(checkIcon);
            dl.AddText(Theme.Snap(new Vector2(center.X - checkSize.X * 0.5f, center.Y - checkSize.Y * 0.5f)), Theme.HexToU32(Theme.HexDarkText), checkIcon);
            ImGui.PopFont();
        }

        if (vm.IsRaceIncompatible)
        {
            const string warnTag = "种族不适配";
            var ws = ImGui.CalcTextSize(warnTag);
            var wMin = Theme.Snap(new Vector2(p0.X + badgeMargin, p1.Y - Theme.Scale(34f) - ws.Y - badgePadY * 2f));
            var wMax = Theme.Snap(new Vector2(wMin.X + ws.X + badgePadX * 2f, wMin.Y + ws.Y + badgePadY * 2f));
            dl.AddRectFilled(wMin, wMax, Theme.HexToU32(Theme.HexBadgeBackdrop, 0xCC), Theme.Scale(4f));
            dl.AddText(new Vector2(wMin.X + badgePadX, wMin.Y + badgePadY), Theme.HexToU32(Theme.HexWarn), warnTag);
        }

        // ── 第 4 层：底部浮字标题 + Hover 渐显齿轮 ──
        bool showGear = vm.HasOptions && (hoverT > 0.05f || vm.IsOptionsOpen);
        float rightReserved = showGear ? gearSize + Theme.Scale(14f) : padX;
        float titleMaxW = Math.Max(20f, cardW - padX - rightReserved);
        string displayTitle = TruncateWithEllipsis(vm.Title, titleMaxW);
        var titleSize = ImGui.CalcTextSize(displayTitle);
        var titlePos = Theme.Snap(new Vector2(p0.X + padX, p1.Y - titleSize.Y - Theme.Scale(9f)));
        dl.AddText(titlePos, Theme.HexToU32(Theme.HexText), displayTitle);

        if (showGear)
        {
            float vis = vm.IsOptionsOpen ? 1f : hoverT;
            byte bgAlpha = (byte)MathF.Round(vis * (gearHovered ? 230f : 165f));
            byte fgAlpha = (byte)MathF.Round(vis * 255f);
            var gMax = new Vector2(gearPos.X + gearSize, gearPos.Y + gearSize);
            dl.AddRectFilled(gearPos, gMax, Theme.HexToU32(gearHovered ? Theme.HexCyanSoft : Theme.HexBadgeBackdrop, bgAlpha), Theme.Scale(5f));

            ImGui.PushFont(UiBuilder.IconFont);
            var cogIcon = FontAwesomeIcon.Cog.ToIconString();
            var gs = ImGui.CalcTextSize(cogIcon);
            dl.AddText(Theme.Snap(new Vector2(gearPos.X + (gearSize - gs.X) * 0.5f, gearPos.Y + (gearSize - gs.Y) * 0.5f)),
                Theme.HexToU32(gearHovered ? Theme.HexCyan : Theme.HexText, fgAlpha), cogIcon);
            ImGui.PopFont();
        }

        if (cardHovered && !gearHovered && displayTitle != vm.Title)
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(vm.Title);
            ImGui.EndTooltip();
        }

        // ── 第 5 层：克制顶层边框（默认极轻，Hover 柔亮，试穿青蓝）──
        bool highlight = vm.IsWorn || vm.IsSelected;
        uint borderCol = highlight
            ? Theme.HexToU32(Theme.HexCyan)
            : Theme.LerpU32(Theme.HexBorderSubtle, Theme.HexBorderHover, hoverT, (byte)(120 + (int)(120 * hoverT)));
        float borderThick = highlight ? 1.8f : 1.0f;
        dl.AddRect(p0, p1, borderCol, rounding, ImDrawFlags.RoundCornersAll, borderThick);

        return new ModCardInteraction
        {
            CardClicked = cardClicked && !gearHovered,
            GearClicked = gearClicked,
            Hovered = anyHovered,
        };
    }

    /// <summary>
    /// 无框侧边栏分类项：柔和深青蓝底 + 3px 亮青蓝强调竖条 + 可选图标与数量。
    /// </summary>
    public static bool DrawCategoryTab(
        string id,
        string label,
        bool active,
        float width,
        bool isSecondary = false,
        FontAwesomeIcon? icon = null,
        int? badgeCount = null,
        bool accentOnRight = false)
    {
        float height = Theme.Scale(isSecondary ? 25f : 27f);
        float rounding = Theme.Scale(5f);
        var p0 = Theme.Snap(ImGui.GetCursorScreenPos());
        var p1 = Theme.Snap(new Vector2(p0.X + width, p0.Y + height));
        var dl = ImGui.GetWindowDrawList();

        ImGui.InvisibleButton($"##tab_{id}", new Vector2(width, height));
        bool hovered = ImGui.IsItemHovered();
        bool clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

        if (active)
        {
            dl.AddRectFilled(p0, p1, Theme.HexToU32(Theme.HexCyanSoft, 0xE6), rounding, ImDrawFlags.RoundCornersAll);
            float barW = Theme.Scale(3f);
            float barPadY = Theme.Scale(5f);
            var barMin = accentOnRight
                ? new Vector2(p1.X - barW, p0.Y + barPadY)
                : new Vector2(p0.X, p0.Y + barPadY);
            var barMax = accentOnRight
                ? new Vector2(p1.X, p1.Y - barPadY)
                : new Vector2(p0.X + barW, p1.Y - barPadY);
            dl.AddRectFilled(Theme.Snap(barMin), Theme.Snap(barMax), Theme.HexToU32(Theme.HexCyan), Theme.Scale(2f));
        }
        else if (hovered)
        {
            dl.AddRectFilled(p0, p1, Theme.HexToU32(Theme.HexCardHover, 0x99), rounding, ImDrawFlags.RoundCornersAll);
        }

        float textLeft = p0.X + Theme.Scale(accentOnRight ? 8f : 10f);
        if (icon.HasValue)
        {
            ImGui.PushFont(UiBuilder.IconFont);
            var iconStr = icon.Value.ToIconString();
            var isz = ImGui.CalcTextSize(iconStr);
            uint iconCol = active ? Theme.HexToU32(Theme.HexCyan) : Theme.HexToU32(Theme.HexMuted, 0xC8);
            dl.AddText(Theme.Snap(new Vector2(textLeft, p0.Y + (height - isz.Y) * 0.5f)), iconCol, iconStr);
            ImGui.PopFont();
            textLeft += Theme.Scale(18f);
        }

        float rightReserved = Theme.Scale(accentOnRight ? 10f : 8f);
        if (badgeCount.HasValue && badgeCount.Value > 0)
        {
            string cntStr = badgeCount.Value > 999 ? "999+" : badgeCount.Value.ToString();
            var csz = ImGui.CalcTextSize(cntStr);
            var cPos = Theme.Snap(new Vector2(p1.X - rightReserved - csz.X, p0.Y + (height - csz.Y) * 0.5f));
            dl.AddText(cPos, Theme.HexToU32(active ? Theme.HexCyan : Theme.HexDim), cntStr);
            rightReserved += csz.X + Theme.Scale(6f);
        }

        uint textCol = active
            ? Theme.HexToU32(Theme.HexText)
            : (isSecondary ? Theme.HexToU32(Theme.HexMuted) : Theme.HexToU32(Theme.HexText, 0xD2));

        string displayLabel = TruncateWithEllipsis(label, Math.Max(16f, (p1.X - rightReserved) - textLeft));
        var ts = ImGui.CalcTextSize(displayLabel);
        dl.AddText(Theme.Snap(new Vector2(textLeft, p0.Y + (height - ts.Y) * 0.5f)), textCol, displayLabel);

        return clicked;
    }

    /// <summary>
    /// 顶栏/工具栏按钮：默认无边框幽灵态（Hover 才泛暗底），accentCyan 时为青蓝轻量胶囊。
    /// </summary>
    public static bool DrawHeaderPillButton(
        string id,
        FontAwesomeIcon? icon,
        string label,
        bool active = false,
        bool accentCyan = false,
        bool showNotifyDot = false,
        bool ghost = true)
    {
        float h = Theme.Scale(28f);
        float padX = Theme.Scale(string.IsNullOrEmpty(label) ? 8f : 10f);
        float iconGap = Theme.Scale(6f);

        float iconW = 0f;
        string iconStr = string.Empty;
        if (icon.HasValue)
        {
            ImGui.PushFont(UiBuilder.IconFont);
            iconStr = icon.Value.ToIconString();
            iconW = ImGui.CalcTextSize(iconStr).X;
            ImGui.PopFont();
        }

        float textW = string.IsNullOrEmpty(label) ? 0f : ImGui.CalcTextSize(label).X;
        float contentW = iconW + (iconW > 0 && textW > 0 ? iconGap : 0f) + textW;
        float w = MathF.Round(contentW + padX * 2f);

        var p0 = Theme.Snap(ImGui.GetCursorScreenPos());
        var p1 = Theme.Snap(new Vector2(p0.X + w, p0.Y + h));
        var dl = ImGui.GetWindowDrawList();

        ImGui.InvisibleButton($"##hbtn_{id}", new Vector2(w, h));
        bool hovered = ImGui.IsItemHovered();
        bool clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

        if (accentCyan)
        {
            uint bg = Theme.HexToU32(hovered ? Theme.HexCyan : Theme.HexCyanSoft, hovered ? (byte)0xFF : (byte)0xEB);
            dl.AddRectFilled(p0, p1, bg, Theme.Scale(Theme.Rounding));
        }
        else if (active)
        {
            dl.AddRectFilled(p0, p1, Theme.HexToU32(Theme.HexCyanSoft, 0xDC), Theme.Scale(Theme.Rounding));
        }
        else if (hovered || !ghost)
        {
            dl.AddRectFilled(p0, p1, Theme.HexToU32(hovered ? Theme.HexCardHover : Theme.HexCard, hovered ? (byte)0xCC : (byte)0x88), Theme.Scale(Theme.Rounding));
        }

        uint fg = (accentCyan && hovered)
            ? Theme.HexToU32(Theme.HexDarkText)
            : (accentCyan || active ? Theme.HexToU32(Theme.HexCyan) : Theme.HexToU32(hovered ? Theme.HexText : Theme.HexMuted));

        float curX = p0.X + padX;
        if (icon.HasValue)
        {
            ImGui.PushFont(UiBuilder.IconFont);
            var isz = ImGui.CalcTextSize(iconStr);
            dl.AddText(Theme.Snap(new Vector2(curX, p0.Y + (h - isz.Y) * 0.5f)), fg, iconStr);
            ImGui.PopFont();
            curX += iconW + iconGap;
        }
        if (!string.IsNullOrEmpty(label))
        {
            var tsz = ImGui.CalcTextSize(label);
            dl.AddText(Theme.Snap(new Vector2(curX, p0.Y + (h - tsz.Y) * 0.5f)), fg, label);
        }

        if (showNotifyDot)
        {
            var dotPos = Theme.Snap(new Vector2(p1.X - Theme.Scale(3f), p0.Y + Theme.Scale(3f)));
            dl.AddCircleFilled(dotPos, Theme.Scale(4.2f), Theme.HexToU32(Theme.HexHeaderBg));
            dl.AddCircleFilled(dotPos, Theme.Scale(3.0f), Theme.HexToU32(Theme.HexCyan));
        }

        return clicked;
    }

    /// <summary>
    /// 底部条件试穿栏的单品胶囊，点击即卸载对应部位。
    /// </summary>
    public static bool DrawEquippedPill(string id, string slotLabel, string itemName)
    {
        string shortName = TruncateWithEllipsis(itemName, Theme.Scale(96f));
        string text = $"{slotLabel}: {shortName}  ×";
        var ts = ImGui.CalcTextSize(text);
        float padX = Theme.Scale(10f);
        float h = Theme.Scale(26f);
        float w = ts.X + padX * 2f;

        var p0 = Theme.Snap(ImGui.GetCursorScreenPos());
        var p1 = Theme.Snap(new Vector2(p0.X + w, p0.Y + h));
        var dl = ImGui.GetWindowDrawList();

        ImGui.InvisibleButton($"##pill_{id}", new Vector2(w, h));
        bool hovered = ImGui.IsItemHovered();
        bool clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

        dl.AddRectFilled(p0, p1, Theme.HexToU32(hovered ? Theme.HexCardHover : Theme.HexCard), Theme.Scale(Theme.Rounding));
        dl.AddRect(p0, p1, Theme.HexToU32(hovered ? Theme.HexCyan : Theme.HexBorder, 0xAA), Theme.Scale(Theme.Rounding), ImDrawFlags.RoundCornersAll, 1f);
        dl.AddText(Theme.Snap(new Vector2(p0.X + padX, p0.Y + (h - ts.Y) * 0.5f)), Theme.HexToU32(Theme.HexText), text);

        return clicked;
    }

    /// <summary>
    /// 5 秒悬浮撤回提示条，返回用户是否点击了「撤回 (Ctrl+Z)」。
    /// </summary>
    public static bool DrawToast(string message, bool showUndo, float availWidth)
    {
        float h = Theme.Scale(30f);
        var p0 = Theme.Snap(ImGui.GetCursorScreenPos());
        var p1 = Theme.Snap(new Vector2(p0.X + availWidth, p0.Y + h));
        var dl = ImGui.GetWindowDrawList();

        dl.AddRectFilled(p0, p1, Theme.HexToU32(Theme.HexCyanSoft, 0xEC), Theme.Scale(Theme.Rounding));
        dl.AddRectFilled(p0, new Vector2(p0.X + Theme.Scale(3f), p1.Y), Theme.HexToU32(Theme.HexCyan), Theme.Scale(2f));

        float undoW = showUndo ? Theme.Scale(110f) : 0f;
        string displayMsg = TruncateWithEllipsis(message, availWidth - undoW - Theme.Scale(24f));
        var ts = ImGui.CalcTextSize(displayMsg);
        dl.AddText(Theme.Snap(new Vector2(p0.X + Theme.Scale(12f), p0.Y + (h - ts.Y) * 0.5f)), Theme.HexToU32(Theme.HexText), displayMsg);

        bool undoClicked = false;
        if (showUndo)
        {
            const string undoText = "撤回 (Ctrl+Z)";
            var us = ImGui.CalcTextSize(undoText);
            float btnW = us.X + Theme.Scale(14f);
            float btnH = Theme.Scale(22f);
            var b0 = Theme.Snap(new Vector2(p1.X - btnW - Theme.Scale(8f), p0.Y + (h - btnH) * 0.5f));
            var b1 = Theme.Snap(new Vector2(b0.X + btnW, b0.Y + btnH));

            ImGui.SetCursorScreenPos(b0);
            ImGui.InvisibleButton("##toast_undo", new Vector2(btnW, btnH));
            bool bh = ImGui.IsItemHovered();
            undoClicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

            dl.AddRectFilled(b0, b1, Theme.HexToU32(bh ? Theme.HexCyan : Theme.HexCard), Theme.Scale(4f));
            dl.AddText(Theme.Snap(new Vector2(b0.X + Theme.Scale(7f), b0.Y + (btnH - us.Y) * 0.5f)),
                Theme.HexToU32(bh ? Theme.HexDarkText : Theme.HexCyan), undoText);
        }

        ImGui.SetCursorScreenPos(new Vector2(p0.X, p1.Y + Theme.Scale(Theme.Space4)));
        return undoClicked;
    }
}
