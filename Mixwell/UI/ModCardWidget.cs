using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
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
    public bool IsFavorite { get; init; }
    public bool IsSelected { get; init; }
    public bool IsMultiSlotSet { get; init; }
    public bool HasOptions { get; init; }
    public bool IsOptionsOpen { get; init; }
    public bool IsRaceIncompatible { get; init; }
    public string? DragPayloadType { get; init; }
    public string? DragPayloadData { get; init; }
    public bool EnableDropTarget { get; init; }
}

public readonly struct ModCardInteraction
{
    public bool CardClicked { get; init; }
    public bool GearClicked { get; init; }
    public bool Hovered { get; init; }
    public string? DroppedPayloadData { get; init; }
}

/// <summary>
/// Mixwell 3.0「高定试衣间」纯 ImDrawList 自绘组件库（零业务耦合）：
/// - 时尚画册风 3:4 封面卡：双层柔和底影 + Hover 2.5% 封面平滑 Zoom-in 动效 + 顶部玻璃微高光 + 底部柔焦渐变浮字；
/// - 杂志目录式纯中文侧边栏：主次字级区分（数量角标 0.84x 轻量化）+ 香槟金圆点指示器；
/// - 浮空幽灵顶栏按钮、悬浮试穿胶囊与 5 秒撤回提示条。
/// </summary>
public static class ModCardWidget
{
    private static readonly Dictionary<string, float> HoverAnimStates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// object-fit: cover UV 计算；竖图使用 verticalBias（默认 0.25f 偏顶取景）避免裁切人物头部，
    /// 支持 zoomInset 实现 Hover 时封面在画框内丝滑轻放大。
    /// </summary>
    public static (Vector2 Uv0, Vector2 Uv1) CalcCoverUv(float texW, float texH, float boxW, float boxH, float verticalBias = 0.25f, float zoomInset = 0f)
    {
        if (texW <= 1f || texH <= 1f || boxW <= 1f || boxH <= 1f)
            return (Vector2.Zero, Vector2.One);

        float texAspect = texW / texH;
        float boxAspect = boxW / boxH;

        Vector2 uv0, uv1;
        if (texAspect > boxAspect)
        {
            float visibleU = boxAspect / texAspect;
            float u0 = (1f - visibleU) * 0.5f;
            uv0 = new Vector2(u0, 0f);
            uv1 = new Vector2(u0 + visibleU, 1f);
        }
        else
        {
            float visibleV = texAspect / boxAspect;
            float v0 = Math.Clamp((1f - visibleV) * verticalBias, 0f, 1f - visibleV);
            uv0 = new Vector2(0f, v0);
            uv1 = new Vector2(1f, v0 + visibleV);
        }

        if (zoomInset > 0.0001f)
        {
            float du = (uv1.X - uv0.X) * zoomInset;
            float dv = (uv1.Y - uv0.Y) * zoomInset;
            uv0 = new Vector2(uv0.X + du, uv0.Y + dv * 0.7f);
            uv1 = new Vector2(uv1.X - du, uv1.Y - dv * 1.3f);
        }

        return (uv0, uv1);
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
    /// 时尚画册风 5 层精绘 Mod 封面卡片（双层柔影 + Hover 2.5% Zoom-in + 顶部玻璃折射边 + 香槟金柔光试穿态）。
    /// </summary>
    public static ModCardInteraction DrawModCard(in ModCardViewModel vm, float cardW, float cardH)
    {
        float rounding = Theme.Scale(Theme.Rounding);
        float padX = Theme.Scale(11f);
        var p0 = Theme.Snap(ImGui.GetCursorScreenPos());
        var p1 = Theme.Snap(new Vector2(p0.X + cardW, p0.Y + cardH));
        var dl = ImGui.GetWindowDrawList();
        var baseFont = ImGui.GetFont();
        float baseFontSize = ImGui.GetFontSize();
        float smallFontSize = MathF.Round(baseFontSize * 0.84f);

        // 防点击穿透：允许右下角 ⚙ 按钮叠在主卡热区上方独立响应
        ImGui.InvisibleButton($"##card_{vm.Id}", new Vector2(cardW, cardH));
        ImGui.SetItemAllowOverlap();
        bool cardHovered = ImGui.IsItemHovered();
        bool cardActive = ImGui.IsItemActive();
        bool cardClicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

        string? droppedPayloadData = null;
        bool isDropHovered = false;
        if (!string.IsNullOrEmpty(vm.DragPayloadType) && !string.IsNullOrEmpty(vm.DragPayloadData))
        {
            if (ImGui.BeginDragDropSource(ImGuiDragDropFlags.None))
            {
                ImGui.SetDragDropPayload(vm.DragPayloadType, Encoding.UTF8.GetBytes(vm.DragPayloadData), ImGuiCond.Once);
                ImGui.TextUnformatted($"移动：{vm.Title}");
                ImGui.EndDragDropSource();
            }

            if (vm.EnableDropTarget && ImGui.BeginDragDropTarget())
            {
                var payload = ImGui.AcceptDragDropPayload(
                    vm.DragPayloadType,
                    ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
                if (!payload.IsNull)
                {
                    var incoming = Encoding.UTF8.GetString(payload[0].DataSpan);
                    if (!string.IsNullOrWhiteSpace(incoming)
                        && !string.Equals(incoming, vm.DragPayloadData, StringComparison.OrdinalIgnoreCase))
                    {
                        isDropHovered = true;
                        if (payload.IsDelivery())
                            droppedPayloadData = incoming;
                    }
                }
                ImGui.EndDragDropTarget();
            }
        }

        bool gearHovered = false;
        bool gearClicked = false;
        float gearSize = Theme.Scale(24f);
        var gearPos = Theme.Snap(new Vector2(p1.X - gearSize - Theme.Scale(8f), p1.Y - gearSize - Theme.Scale(8f)));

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

        // ── 第 0 层：双层柔和底影 + 专业按压回弹手感（Hover 上浮、按下轻沉）──
        float pressOffset = (cardActive && !gearHovered) ? Theme.Scale(1.2f) : 0f;
        float liftY = Theme.Scale(hoverT * 1.8f) - pressOffset;
        var drawP0 = Theme.Snap(new Vector2(p0.X, p0.Y - liftY));
        var drawP1 = Theme.Snap(new Vector2(p1.X, p1.Y - liftY));

        byte shadowA1 = (byte)(36 + (int)(26 * hoverT));
        byte shadowA2 = (byte)(22 + (int)(18 * hoverT));
        dl.AddRectFilled(
            new Vector2(drawP0.X + Theme.Scale(1f), drawP0.Y + Theme.Scale(4f)),
            new Vector2(drawP1.X + Theme.Scale(1f), drawP1.Y + Theme.Scale(6f)),
            Theme.HexToU32(0x000000, shadowA2),
            rounding + Theme.Scale(2f));
        dl.AddRectFilled(
            new Vector2(drawP0.X, drawP0.Y + Theme.Scale(2f)),
            new Vector2(drawP1.X, drawP1.Y + Theme.Scale(3f)),
            Theme.HexToU32(0x000000, shadowA1),
            rounding);

        // ── 第 1 层：底板层 ──
        uint bgCol = Theme.LerpU32(Theme.HexCard, Theme.HexCardHover, hoverT, 0xF0);
        dl.AddRectFilled(drawP0, drawP1, bgCol, rounding, ImDrawFlags.RoundCornersAll);

        // ── 第 2 层：画册全铺封面层（Hover 时 2.5% 平滑 Zoom-in 动效）──
        if (vm.CoverTexture != null)
        {
            var (uv0, uv1) = CalcCoverUv(vm.CoverTexture.Width, vm.CoverTexture.Height, cardW, cardH, 0.25f, 0.025f * hoverT);
            dl.AddImageRounded(vm.CoverTexture.Handle, drawP0, drawP1, uv0, uv1, 0xFFFFFFFF, rounding, ImDrawFlags.RoundCornersAll);
        }
        else
        {
            uint gradTop = Theme.LerpU32(Theme.HexCardPlaceholderTop, Theme.HexCardHover, hoverT * 0.55f, 0xEC);
            uint gradBot = Theme.HexToU32(Theme.HexCardPlaceholderBottom, 0xF2);
            dl.AddRectFilledMultiColor(drawP0, drawP1, gradTop, gradTop, gradBot, gradBot);

            // 内缩极淡暖金细线画框
            float inset = Theme.Scale(11f);
            dl.AddRect(
                new Vector2(drawP0.X + inset, drawP0.Y + inset),
                new Vector2(drawP1.X - inset, drawP1.Y - Theme.Scale(36f)),
                Theme.HexToU32(Theme.HexCyan, (byte)(26 + (int)(22 * hoverT))),
                Theme.Scale(6f),
                ImDrawFlags.RoundCornersAll,
                1f);

            float centerX = drawP0.X + cardW * 0.5f;
            float centerY = drawP0.Y + cardH * 0.43f;
            ImGui.PushFont(UiBuilder.IconFont);
            var phIcon = FontAwesomeIcon.Tshirt.ToIconString();
            var isz = ImGui.CalcTextSize(phIcon);
            dl.AddText(Theme.Snap(new Vector2(centerX - isz.X * 0.5f, centerY - isz.Y * 0.5f)), Theme.HexToU32(Theme.HexCyan, (byte)(56 + (int)(44 * hoverT))), phIcon);
            ImGui.PopFont();

            if (!string.IsNullOrWhiteSpace(vm.PlaceholderSubtext))
            {
                var sub = TruncateWithEllipsis(vm.PlaceholderSubtext, cardW - padX * 2.5f);
                var subSz = ImGui.CalcTextSize(sub) * 0.84f;
                dl.AddText(baseFont, smallFontSize,
                    Theme.Snap(new Vector2(centerX - subSz.X * 0.5f, centerY + isz.Y * 0.5f + Theme.Scale(9f))),
                    Theme.HexToU32(Theme.HexDim, 0xB8), sub);
            }
        }

        // ── 两段式非线性柔焦暗渐变遮罩（消除线性渐变折痕，文字更柔和自然）──
        float scrimTopY = Theme.Snap(drawP0.Y + cardH * 0.54f);
        float scrimMidY = Theme.Snap(drawP0.Y + cardH * 0.76f);
        float scrimSolidY = Theme.Snap(drawP1.Y - Theme.Scale(24f));
        uint scrim0 = Theme.HexToU32(Theme.HexPosterScrim, 0x00);
        uint scrimMid = Theme.HexToU32(Theme.HexPosterScrim, 0x6E);
        uint scrimDeep = Theme.HexToU32(Theme.HexPosterScrim, 0xDE);
        dl.AddRectFilledMultiColor(
            new Vector2(drawP0.X, scrimTopY),
            new Vector2(drawP1.X, scrimMidY),
            scrim0, scrim0, scrimMid, scrimMid);
        dl.AddRectFilledMultiColor(
            new Vector2(drawP0.X, scrimMidY),
            new Vector2(drawP1.X, scrimSolidY),
            scrimMid, scrimMid, scrimDeep, scrimDeep);
        dl.AddRectFilled(
            new Vector2(drawP0.X, scrimSolidY - 1f),
            drawP1,
            scrimDeep,
            rounding,
            ImDrawFlags.RoundCornersBottom);

        // ── 第 3 层：极简角标层（0.84x 精致小字 + 收藏暖金星标）──
        float badgePadX = Theme.Scale(6f);
        float badgePadY = Theme.Scale(2f);
        float badgeMargin = Theme.Scale(9f);
        float leftBadgeX = drawP0.X + badgeMargin;

        if (vm.IsMultiSlotSet)
        {
            const string setTag = "套装";
            var ts = ImGui.CalcTextSize(setTag) * 0.84f;
            var bMin = Theme.Snap(new Vector2(leftBadgeX, drawP0.Y + badgeMargin));
            var bMax = Theme.Snap(new Vector2(bMin.X + ts.X + badgePadX * 2f, bMin.Y + ts.Y + badgePadY * 2f));
            dl.AddRectFilled(bMin, bMax, Theme.HexToU32(Theme.HexBadgeBackdrop, 0xA6), Theme.Scale(10f));
            dl.AddRect(bMin, bMax, Theme.HexToU32(0xFFFFFF, 0x1A), Theme.Scale(10f), ImDrawFlags.RoundCornersAll, 1f);
            dl.AddText(baseFont, smallFontSize, new Vector2(bMin.X + badgePadX, bMin.Y + badgePadY), Theme.HexToU32(Theme.HexText, 0xE0), setTag);
            leftBadgeX = bMax.X + Theme.Scale(5f);
        }

        if (vm.IsFavorite)
        {
            float favR = Theme.Scale(9f);
            var fCenter = Theme.Snap(new Vector2(leftBadgeX + favR, drawP0.Y + badgeMargin + favR));
            dl.AddCircleFilled(fCenter, favR, Theme.HexToU32(Theme.HexBadgeBackdrop, 0xA0));
            ImGui.PushFont(UiBuilder.IconFont);
            var starIcon = FontAwesomeIcon.Star.ToIconString();
            var ssz = ImGui.CalcTextSize(starIcon) * 0.80f;
            dl.AddText(ImGui.GetFont(), MathF.Round(ImGui.GetFontSize() * 0.80f),
                Theme.Snap(new Vector2(fCenter.X - ssz.X * 0.5f, fCenter.Y - ssz.Y * 0.5f)),
                Theme.HexToU32(Theme.HexGold, 0xF0), starIcon);
            ImGui.PopFont();
        }

        if (vm.IsWorn)
        {
            float r = Theme.Scale(9.5f);
            var center = Theme.Snap(new Vector2(drawP1.X - badgeMargin - r, drawP0.Y + badgeMargin + r));
            dl.AddCircleFilled(center, r + Theme.Scale(2.5f), Theme.HexToU32(Theme.HexGold, 0x33));
            dl.AddCircleFilled(center, r + Theme.Scale(1.2f), Theme.HexToU32(Theme.HexBadgeBackdrop, 0xB0));
            dl.AddCircleFilled(center, r, Theme.HexToU32(Theme.HexGold));
            ImGui.PushFont(UiBuilder.IconFont);
            var checkIcon = FontAwesomeIcon.Check.ToIconString();
            var checkSize = ImGui.CalcTextSize(checkIcon);
            dl.AddText(Theme.Snap(new Vector2(center.X - checkSize.X * 0.5f, center.Y - checkSize.Y * 0.5f)), Theme.HexToU32(Theme.HexDarkText), checkIcon);
            ImGui.PopFont();
        }

        if (vm.IsRaceIncompatible)
        {
            const string warnTag = "种族不适配";
            var ws = ImGui.CalcTextSize(warnTag) * 0.84f;
            var wMin = Theme.Snap(new Vector2(drawP0.X + badgeMargin, drawP1.Y - Theme.Scale(36f) - ws.Y - badgePadY * 2f));
            var wMax = Theme.Snap(new Vector2(wMin.X + ws.X + badgePadX * 2f, wMin.Y + ws.Y + badgePadY * 2f));
            dl.AddRectFilled(wMin, wMax, Theme.HexToU32(Theme.HexBadgeBackdrop, 0xCC), Theme.Scale(6f));
            dl.AddText(baseFont, smallFontSize, new Vector2(wMin.X + badgePadX, wMin.Y + badgePadY), Theme.HexToU32(Theme.HexWarn), warnTag);
        }

        // ── 第 4 层：底部优雅浮字 + Hover 渐显选项小圆钮 ──
        bool showGear = vm.HasOptions && (hoverT > 0.05f || vm.IsOptionsOpen);
        float rightReserved = showGear ? gearSize + Theme.Scale(14f) : padX;
        float titleMaxW = Math.Max(20f, cardW - padX - rightReserved);
        string displayTitle = TruncateWithEllipsis(vm.Title, titleMaxW);
        var titleSize = ImGui.CalcTextSize(displayTitle);
        var titlePos = Theme.Snap(new Vector2(drawP0.X + padX, drawP1.Y - titleSize.Y - Theme.Scale(10f)));
        dl.AddText(titlePos, Theme.HexToU32(Theme.HexText), displayTitle);

        if (showGear)
        {
            float vis = vm.IsOptionsOpen ? 1f : hoverT;
            byte bgAlpha = (byte)MathF.Round(vis * (gearHovered ? 235f : 175f));
            byte fgAlpha = (byte)MathF.Round(vis * 255f);
            var gMin = Theme.Snap(new Vector2(gearPos.X, gearPos.Y - liftY));
            var gMax = new Vector2(gMin.X + gearSize, gMin.Y + gearSize);
            dl.AddRectFilled(gMin, gMax, Theme.HexToU32(gearHovered ? Theme.HexCyanSoft : Theme.HexBadgeBackdrop, bgAlpha), Theme.Scale(12f));
            dl.AddRect(gMin, gMax, Theme.HexToU32(gearHovered ? Theme.HexGold : 0xFFFFFF, (byte)(vis * (gearHovered ? 180 : 38))), Theme.Scale(12f), ImDrawFlags.RoundCornersAll, 1f);

            ImGui.PushFont(UiBuilder.IconFont);
            var cogIcon = FontAwesomeIcon.SlidersH.ToIconString();
            var gs = ImGui.CalcTextSize(cogIcon);
            dl.AddText(Theme.Snap(new Vector2(gMin.X + (gearSize - gs.X) * 0.5f, gMin.Y + (gearSize - gs.Y) * 0.5f)),
                Theme.HexToU32(gearHovered ? Theme.HexGold : Theme.HexText, fgAlpha), cogIcon);
            ImGui.PopFont();
        }

        if (cardHovered && !gearHovered && displayTitle != vm.Title)
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(vm.Title);
            ImGui.EndTooltip();
        }

        // ── 第 5 层：玻璃折边内高光 + 柔光顶层边框 ──
        dl.AddLine(
            new Vector2(drawP0.X + rounding, drawP0.Y + 1f),
            new Vector2(drawP1.X - rounding, drawP0.Y + 1f),
            Theme.HexToU32(0xFFFFFF, (byte)(20 + (int)(18 * hoverT))),
            1f);

        bool highlight = vm.IsWorn || vm.IsSelected;
        if (highlight)
        {
            dl.AddRect(drawP0 - Vector2.One, drawP1 + Vector2.One, Theme.HexToU32(Theme.HexGold, 0x40), rounding + 1f, ImDrawFlags.RoundCornersAll, 2.5f);
            dl.AddRect(drawP0, drawP1, Theme.HexToU32(Theme.HexGold, 0xEE), rounding, ImDrawFlags.RoundCornersAll, 1.5f);
        }
        else
        {
            uint borderCol = Theme.LerpU32(Theme.HexBorderSubtle, Theme.HexBorderHover, hoverT, (byte)(85 + (int)(145 * hoverT)));
            dl.AddRect(drawP0, drawP1, borderCol, rounding, ImDrawFlags.RoundCornersAll, 1.0f);
        }

        if (isDropHovered)
        {
            dl.AddRect(drawP0, drawP1, Theme.HexToU32(Theme.HexGold, 0xCC), rounding, ImDrawFlags.RoundCornersAll, 1.5f);
            float barX = drawP0.X - Theme.Scale(5f);
            dl.AddLine(
                Theme.Snap(new Vector2(barX, drawP0.Y + Theme.Scale(8f))),
                Theme.Snap(new Vector2(barX, drawP1.Y - Theme.Scale(8f))),
                Theme.HexToU32(Theme.HexGold, 0xF5),
                Theme.Scale(3f));
        }

        return new ModCardInteraction
        {
            CardClicked = cardClicked && !gearHovered,
            GearClicked = gearClicked,
            Hovered = anyHovered,
            DroppedPayloadData = droppedPayloadData,
        };
    }

    /// <summary>
    /// 杂志目录式纯中文分类项：主次字级区分（数量 0.84x 轻量化）、柔和暖金小圆点指示器。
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
        float height = Theme.Scale(isSecondary ? 26f : 29f);
        float rounding = Theme.Scale(7f);
        var p0 = Theme.Snap(ImGui.GetCursorScreenPos());
        var p1 = Theme.Snap(new Vector2(p0.X + width, p0.Y + height));
        var dl = ImGui.GetWindowDrawList();
        var baseFont = ImGui.GetFont();
        float smallFontSize = MathF.Round(ImGui.GetFontSize() * 0.84f);

        ImGui.InvisibleButton($"##tab_{id}", new Vector2(width, height));
        bool hovered = ImGui.IsItemHovered();
        bool clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

        if (active)
        {
            dl.AddRectFilled(p0, p1, Theme.HexToU32(Theme.HexCyanSoft, 0xB2), rounding, ImDrawFlags.RoundCornersAll);
            dl.AddRect(p0, p1, Theme.HexToU32(Theme.HexGold, 0x2E), rounding, ImDrawFlags.RoundCornersAll, 1f);
            float dotR = Theme.Scale(2.8f);
            float dotX = accentOnRight ? (p1.X - Theme.Scale(9f)) : (p0.X + Theme.Scale(9f));
            dl.AddCircleFilled(Theme.Snap(new Vector2(dotX, p0.Y + height * 0.5f)), dotR, Theme.HexToU32(Theme.HexGold));
        }
        else if (hovered)
        {
            dl.AddRectFilled(p0, p1, Theme.HexToU32(Theme.HexCardHover, 0x6E), rounding, ImDrawFlags.RoundCornersAll);
        }

        float textLeft = p0.X + Theme.Scale(accentOnRight ? 10f : 18f);
        float rightReserved = Theme.Scale(accentOnRight ? 18f : 10f);

        if (badgeCount.HasValue && badgeCount.Value > 0 && !isSecondary)
        {
            string cntStr = badgeCount.Value > 999 ? "999+" : badgeCount.Value.ToString();
            var csz = ImGui.CalcTextSize(cntStr) * 0.84f;
            var cPos = Theme.Snap(new Vector2(p1.X - rightReserved - csz.X, p0.Y + (height - csz.Y) * 0.5f));
            dl.AddText(baseFont, smallFontSize, cPos, Theme.HexToU32(active ? Theme.HexGold : Theme.HexDim, active ? (byte)0xCC : (byte)0x90), cntStr);
            rightReserved += csz.X + Theme.Scale(6f);
        }

        uint textCol = active
            ? Theme.HexToU32(Theme.HexText)
            : (hovered
                ? Theme.HexToU32(Theme.HexText, 0xE6)
                : (isSecondary ? Theme.HexToU32(Theme.HexMuted, 0xBA) : Theme.HexToU32(Theme.HexMuted, 0xDC)));

        string displayLabel = TruncateWithEllipsis(label, Math.Max(16f, (p1.X - rightReserved) - textLeft));
        var ts = ImGui.CalcTextSize(displayLabel);
        dl.AddText(Theme.Snap(new Vector2(textLeft, p0.Y + (height - ts.Y) * 0.5f)), textCol, displayLabel);

        return clicked;
    }

    /// <summary>
    /// 在上一个绘制项（如右侧自定义分类项）上接收拖拽载荷，并用暖金玻璃边框替代 ImGui 默认黄框。
    /// </summary>
    public static bool TryAcceptDropOnLastItem(string payloadType, out string? payloadData)
    {
        payloadData = null;
        if (!ImGui.BeginDragDropTarget())
            return false;

        bool delivered = false;
        var payload = ImGui.AcceptDragDropPayload(
            payloadType,
            ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
        if (!payload.IsNull)
        {
            var p0 = ImGui.GetItemRectMin();
            var p1 = ImGui.GetItemRectMax();
            var dl = ImGui.GetWindowDrawList();
            float rounding = Theme.Scale(7f);
            dl.AddRectFilled(p0, p1, Theme.HexToU32(Theme.HexGold, 0x26), rounding, ImDrawFlags.RoundCornersAll);
            dl.AddRect(p0, p1, Theme.HexToU32(Theme.HexGold, 0xE6), rounding, ImDrawFlags.RoundCornersAll, 1.5f);

            if (payload.IsDelivery())
            {
                payloadData = Encoding.UTF8.GetString(payload[0].DataSpan);
                delivered = !string.IsNullOrWhiteSpace(payloadData);
            }
        }

        ImGui.EndDragDropTarget();
        return delivered;
    }

    /// <summary>
    /// 极简浮空顶栏按钮：平时近乎隐形的幽灵图标/文字，Hover 才泛起柔和暗底。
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
        float h = Theme.Scale(30f);
        float padX = Theme.Scale(string.IsNullOrEmpty(label) ? 9f : 11f);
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
            uint bg = Theme.HexToU32(hovered ? Theme.HexGold : Theme.HexCyanSoft, hovered ? (byte)0xF2 : (byte)0xD2);
            dl.AddRectFilled(p0, p1, bg, Theme.Scale(Theme.ControlRounding));
            dl.AddRect(p0, p1, Theme.HexToU32(Theme.HexGold, hovered ? (byte)0xFF : (byte)0x4D), Theme.Scale(Theme.ControlRounding), ImDrawFlags.RoundCornersAll, 1f);
        }
        else if (active)
        {
            dl.AddRectFilled(p0, p1, Theme.HexToU32(Theme.HexCyanSoft, 0xCC), Theme.Scale(Theme.ControlRounding));
        }
        else if (hovered || !ghost)
        {
            dl.AddRectFilled(p0, p1, Theme.HexToU32(hovered ? Theme.HexCardHover : Theme.HexCard, hovered ? (byte)0xB8 : (byte)0x77), Theme.Scale(Theme.ControlRounding));
        }

        uint fg = (accentCyan && hovered)
            ? Theme.HexToU32(Theme.HexDarkText)
            : (accentCyan || active ? Theme.HexToU32(Theme.HexGold) : Theme.HexToU32(hovered ? Theme.HexText : Theme.HexMuted));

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
            var dotPos = Theme.Snap(new Vector2(p1.X - Theme.Scale(4f), p0.Y + Theme.Scale(4f)));
            dl.AddCircleFilled(dotPos, Theme.Scale(4f), Theme.HexToU32(Theme.HexHeaderBg));
            dl.AddCircleFilled(dotPos, Theme.Scale(2.8f), Theme.HexToU32(Theme.HexGold));
        }

        return clicked;
    }

    /// <summary>
    /// 底部悬浮玻璃试穿条的单品胶囊，点击即卸载对应部位。
    /// </summary>
    public static bool DrawEquippedPill(string id, string slotLabel, string itemName)
    {
        string shortName = TruncateWithEllipsis(itemName, Theme.Scale(96f));
        string text = $"{slotLabel} · {shortName}  ×";
        var ts = ImGui.CalcTextSize(text);
        float padX = Theme.Scale(11f);
        float h = Theme.Scale(26f);
        float w = ts.X + padX * 2f;

        var p0 = Theme.Snap(ImGui.GetCursorScreenPos());
        var p1 = Theme.Snap(new Vector2(p0.X + w, p0.Y + h));
        var dl = ImGui.GetWindowDrawList();

        ImGui.InvisibleButton($"##pill_{id}", new Vector2(w, h));
        bool hovered = ImGui.IsItemHovered();
        bool clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

        dl.AddRectFilled(p0, p1, Theme.HexToU32(hovered ? Theme.HexCyanSoft : Theme.HexCard, 0xD8), Theme.Scale(13f));
        dl.AddRect(p0, p1, Theme.HexToU32(hovered ? Theme.HexGold : 0xFFFFFF, hovered ? (byte)0xCC : (byte)0x22), Theme.Scale(13f), ImDrawFlags.RoundCornersAll, 1f);
        dl.AddText(Theme.Snap(new Vector2(p0.X + padX, p0.Y + (h - ts.Y) * 0.5f)), Theme.HexToU32(hovered ? Theme.HexGold : Theme.HexText), text);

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

        dl.AddRectFilled(p0, p1, Theme.HexToU32(Theme.HexCyanSoft, 0xE0), Theme.Scale(Theme.ControlRounding));
        dl.AddRectFilled(p0, new Vector2(p0.X + Theme.Scale(3f), p1.Y), Theme.HexToU32(Theme.HexGold), Theme.Scale(2f));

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

            dl.AddRectFilled(b0, b1, Theme.HexToU32(bh ? Theme.HexGold : Theme.HexCard), Theme.Scale(6f));
            dl.AddText(Theme.Snap(new Vector2(b0.X + Theme.Scale(7f), b0.Y + (btnH - us.Y) * 0.5f)),
                Theme.HexToU32(bh ? Theme.HexDarkText : Theme.HexGold), undoText);
        }

        ImGui.SetCursorScreenPos(new Vector2(p0.X, p1.Y + Theme.Scale(Theme.Space4)));
        return undoClicked;
    }
}
