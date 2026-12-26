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
    // ===================== 通用绘制小工具 =====================
    private static string FitText(ImDrawListPtr dl, string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (ImGui.CalcTextSize(text).X <= maxWidth) return text;
        string ellipsis = "…";
        float ew = ImGui.CalcTextSize(ellipsis).X;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text.Substring(0, mid)).X + ew <= maxWidth) lo = mid; else hi = mid - 1;
        }
        return lo <= 0 ? ellipsis : text.Substring(0, lo).TrimEnd() + ellipsis;
    }

    private static void DrawCenteredText(ImDrawListPtr dl, Vector2 tl, Vector2 size, uint color, string text)
    {
        Vector2 ts = ImGui.CalcTextSize(text);
        dl.AddText(new Vector2(tl.X + (size.X - ts.X) * 0.5f, tl.Y + (size.Y - ts.Y) * 0.5f), color, text);
    }

    private static float EaseHover(ref float current, bool hovered, float dt)
    {
        float target = hovered ? 1f : 0f;
        float speed = hovered ? 12f : 8f;
        current = Math.Clamp(current + (target - current) * Math.Clamp(dt * speed, 0f, 1f), 0f, 1f);
        if (Math.Abs(current - target) < 0.002f) current = target;
        return current;
    }

    // 文字图标（不依赖字体 glyph）：加号 / 叉 / 星 / 相机 / 垃圾桶 / 放大镜
    private static void DrawMiniIcon(ImDrawListPtr dl, string icon, Vector2 c, float r, uint color, float thick = 1.6f)
    {
        switch (icon)
        {
            case "+":
                dl.AddLine(new Vector2(c.X - r, c.Y), new Vector2(c.X + r, c.Y), color, thick);
                dl.AddLine(new Vector2(c.X, c.Y - r), new Vector2(c.X, c.Y + r), color, thick);
                break;
            case "x":
                dl.AddLine(new Vector2(c.X - r, c.Y - r), new Vector2(c.X + r, c.Y + r), color, thick);
                dl.AddLine(new Vector2(c.X - r, c.Y + r), new Vector2(c.X + r, c.Y - r), color, thick);
                break;
            case "*":
                for (int i = 0; i < 5; i++)
                {
                    double a0 = -Math.PI / 2 + i * Math.PI * 2 / 5;
                    double a1 = a0 + Math.PI * 4 / 5;
                    dl.AddLine(new Vector2(c.X + (float)Math.Cos(a0) * r, c.Y + (float)Math.Sin(a0) * r), new Vector2(c.X + (float)Math.Cos(a1) * r, c.Y + (float)Math.Sin(a1) * r), color, thick);
                }
                break;
            case "cam":
                dl.AddRectFilled(new Vector2(c.X - r, c.Y - r * 0.65f), new Vector2(c.X + r, c.Y + r * 0.8f), color, 2f);
                dl.AddCircleFilled(c, r * 0.38f, UiTheme.U32(UiTheme.WithAlpha(UiTheme.BadgeBg, 1f)));
                dl.AddRectFilled(new Vector2(c.X - r * 0.45f, c.Y - r), new Vector2(c.X + r * 0.1f, c.Y - r * 0.55f), color, 1.5f);
                break;
            case "trash":
                dl.AddLine(new Vector2(c.X - r, c.Y - r * 0.55f), new Vector2(c.X + r, c.Y - r * 0.55f), color, thick);
                dl.AddLine(new Vector2(c.X - r * 0.35f, c.Y - r), new Vector2(c.X + r * 0.35f, c.Y - r), color, thick);
                dl.AddRect(new Vector2(c.X - r * 0.7f, c.Y - r * 0.55f), new Vector2(c.X + r * 0.7f, c.Y + r), color, 1.2f, ImDrawFlags.RoundCornersBottom, thick);
                dl.AddLine(new Vector2(c.X - r * 0.25f, c.Y - r * 0.15f), new Vector2(c.X - r * 0.25f, c.Y + r * 0.6f), color, thick * 0.8f);
                dl.AddLine(new Vector2(c.X + r * 0.25f, c.Y - r * 0.15f), new Vector2(c.X + r * 0.25f, c.Y + r * 0.6f), color, thick * 0.8f);
                break;
            case "eye":
                dl.AddCircle(c, r * 0.75f, color, 14, thick);
                dl.AddCircleFilled(c, r * 0.32f, color);
                break;
        }
    }

    private readonly struct HoverIcon
    {
        public readonly string Icon;
        public readonly string Tip;
        public HoverIcon(string icon, string tip) { Icon = icon; Tip = tip; }
    }

    /// <summary>在卡片上画一排悬浮图标并返回被点击的图标（空 = 未点击）；同时输出是否有任意图标处于悬停状态。</summary>
    private static string DrawHoverIconRow(ImDrawListPtr dl, int id, Vector2 centerTop, float size, HoverIcon[] icons, float alpha, string idScope, out bool anyHovered)
    {
        string clicked = string.Empty;
        anyHovered = false;
        int n = icons.Length;
        if (n == 0) return clicked;
        float diameter = size;
        float gap = 6f;
        float total = n * diameter + (n - 1) * gap;
        float x0 = centerTop.X - total * 0.5f;
        for (int i = 0; i < n; i++)
        {
            Vector2 p0 = new(x0 + i * (diameter + gap), centerTop.Y);
            Vector2 pc = p0 + new Vector2(diameter * 0.5f, diameter * 0.5f);
            ImGui.SetCursorScreenPos(p0);
            bool active = ImGui.InvisibleButton("##hv_" + i + "_" + idScope + "_" + id, new Vector2(diameter, diameter));
            bool hov = ImGui.IsItemHovered();
            if (hov) anyHovered = true;
            uint bg = UiTheme.U32(UiTheme.WithAlpha(hov ? UiTheme.Primary : UiTheme.BadgeBg, hov ? 0.95f * alpha : 0.72f * alpha));
            uint fg = hov ? UiTheme.U32(UiTheme.OnAccent) : UiTheme.U32(UiTheme.WithAlpha(UiTheme.White, 0.92f * alpha));
            dl.AddCircleFilled(pc, diameter * 0.5f, bg, 20);
            dl.AddCircle(pc, diameter * 0.5f, UiTheme.U32(UiTheme.WithAlpha(UiTheme.BorderSoft, 0.7f * alpha)), 20, 1f);
            string icon = icons[i].Icon;
            DrawMiniIcon(dl, icon == "★" ? "*" : icon == "📷" ? "cam" : icon == "🗑" ? "trash" : icon, pc, diameter * (icon == "★" ? 0.27f : 0.24f), fg, 1.7f);
            if (hov && !string.IsNullOrEmpty(icons[i].Tip)) ImGui.SetTooltip(icons[i].Tip);
            if (active) clicked = icon;
        }
        return clicked;
    }

    // ===================== 随机池状态 =====================
    private string _wardrobePoolKey = string.Empty;
    private string _wardrobeRandomPick = string.Empty;
    private string _wardrobeRandomLabel = string.Empty;

    private static string PoolKey(string category, IEnumerable<string> ids)
    {
        var sb = new System.Text.StringBuilder(category);
        return sb.ToString();
    }

    /// <summary>把随机抽中的项目挪到池子最前面（有置顶项时只挪到置顶组之后），并用主题描边高亮。</summary>
    private void ApplyRandomFirst<T>(List<T> items, Func<T, string> idOf, Func<T, bool>? isPinned = null)
    {
        _wardrobePoolKey = PoolKey(_wardrobeCategory, items.Select(idOf));
        if (_wardrobeRandomPick.Length == 0) return;
        int idx = items.FindIndex(x => string.Equals(idOf(x), _wardrobeRandomPick, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) { _wardrobeRandomPick = string.Empty; _wardrobeRandomLabel = string.Empty; return; }
        int firstUnpinned = 0;
        if (isPinned != null)
            while (firstUnpinned < items.Count && isPinned(items[firstUnpinned])) firstUnpinned++;
        if (idx > firstUnpinned)
        {
            var pick = items[idx];
            items.RemoveAt(idx);
            items.Insert(firstUnpinned, pick);
        }
    }

    // ===================== 画报卡片渲染器 =====================
    private enum CardFocus { Top, Upper, Lower }

    [Flags]
    private enum PosterHit
    {
        None = 0, Clicked = 1, RightClicked = 2, Zoom = 4, Photo = 8, Delete = 16, Favorite = 32,
        PrevImage = 64, NextImage = 128, Primary = 256,
    }

    private sealed class PosterSpec
    {
        public string IdKey = string.Empty;
        public string PreviewKey = string.Empty;
        public string Title = string.Empty;
        public string Subtitle = string.Empty;
        public List<string> Images = new();
        public int ImageIndex;
        public bool Selected;
        public bool Glow;
        public bool Dim;
        public bool Favorite;
        public CardFocus Focus = CardFocus.Top;
        public readonly List<(string Text, Vector4 Bg, Vector4 Fg)> Badges = new();
        public readonly List<HoverIcon> Hover = new();
        public string IdScope = string.Empty;
        public string Tip = string.Empty;
        public string PlaceholderGlyph = "衣";
    }

    private static void DrawCoverWithFocus(ImDrawListPtr dl, Vector2 p0, Vector2 p1, IDalamudTextureWrap tex, string tag, CardFocus focus, float rounding)
    {
        float sw = tex.Width, sh = tex.Height;
        if (sw < 1f || sh < 1f) { dl.AddRectFilled(p0, p1, UiTheme.U32(UiTheme.PlaceholderBg), rounding); return; }
        float w = p1.X - p0.X, h = p1.Y - p0.Y;
        float target = w / MathF.Max(1f, h);
        string norm = PreviewCacheService.NormalizePreviewSlotTag(tag);
        float u0 = 0f, v0 = 0f, du = 1f, dv = 1f;
        float cropW, cropH, offX, offY;

        if (string.Equals(norm, "full", StringComparison.OrdinalIgnoreCase) && (focus == CardFocus.Upper || focus == CardFocus.Lower))
        {
            float frac = focus == CardFocus.Upper ? 0.48f : 0.52f;
            cropH = sh * frac;
            cropW = cropH * target;
            if (cropW > sw) { cropW = sw; cropH = cropW / target; }
            offX = (sw - cropW) * 0.5f;
            offY = focus == CardFocus.Upper ? 0f : MathF.Max(0f, sh - cropH);
        }
        else
        {
            // 3:4 偏上对齐：先保宽度，顶部对齐，保护人物头部
            cropH = sw / target;
            cropW = sw;
            if (cropH > sh) { cropH = sh; cropW = cropH * target; }
            offX = (sw - cropW) * 0.5f;
            offY = 0f;
        }
        u0 = offX / sw; v0 = offY / sh; du = cropW / sw; dv = cropH / sh;
        Vector2 uv0 = new(u0, v0), uv1 = new(u0 + du, v0 + dv);
        dl.AddImageRounded(tex.Handle, p0, p1, uv0, uv1, 0xFFFFFFFF, rounding, ImDrawFlags.RoundCornersAll);
    }

    private PosterHit DrawPosterCard(PosterSpec spec, Vector2 p0, float cardW, float cardH)
    {
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        Vector2 p1 = p0 + new Vector2(cardW, cardH);
        const float radius = 10f;
        float dt = _wardrobeDt;

        ImGui.SetCursorScreenPos(p0);
        ImGui.PushID("poster_" + spec.IdKey);
        // 用 Dummy 占位而非全卡 InvisibleButton，彻底避免底层热区抢走上层悬停图标（★ / 📷 / 🗑 / 放大镜 / 切图箭头）的点击。
        ImGui.Dummy(new Vector2(cardW, cardH));
        bool hovered = ImGui.IsMouseHoveringRect(p0, p1) && ImGui.IsWindowHovered();
        bool cardLeftClicked = hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        PosterHit hit = PosterHit.None;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right) && hovered) hit |= PosterHit.RightClicked;
        ImGui.PopID();
        bool overlayHovered = false;

        _cardHoverT.TryGetValue(spec.PreviewKey, out float hv);
        hv = EaseHover(ref hv, hovered, dt);
        _cardHoverT[spec.PreviewKey] = hv;

        if (!_cardImageIndex.ContainsKey(spec.PreviewKey)) _cardImageIndex[spec.PreviewKey] = Math.Clamp(spec.ImageIndex, 0, Math.Max(0, spec.Images.Count - 1));
        int imgIdx = spec.Images.Count == 0 ? 0 : ((_cardImageIndex[spec.PreviewKey] % spec.Images.Count) + spec.Images.Count) % spec.Images.Count;
        string? imgPath = spec.Images.Count > 0 ? spec.Images[imgIdx] : null;
        IDalamudTextureWrap? tex = null;
        string tag = string.Empty;
        if (imgPath != null)
        {
            try { tex = _previewCache.GetThumbnailWrap(imgPath); tag = _previewCache.GetPreviewSlotTag(imgPath); } catch { tex = null; }
        }

        float lift = -3f * hv;
        Vector2 d0 = p0 + new Vector2(0f, lift), d1 = p1 + new Vector2(0f, lift);

        // 底部柔和投影
        uint shadow = UiTheme.U32(new Vector4(0.02f, 0.02f, 0.04f, (0.22f + 0.20f * hv) * (spec.Dim ? 0.6f : 1f)));
        dl.AddRectFilled(d0 + new Vector2(3f, 5f), d1 + new Vector2(3f, 5f), shadow, radius + 1f);

        // 封面铺满整卡（3:4）
        if (tex != null) DrawCoverWithFocus(dl, d0, d1, tex, tag, spec.Focus, radius);
        else
        {
            dl.AddRectFilled(d0, d1, UiTheme.U32(UiTheme.PlaceholderBg), radius);
            dl.AddRect(d0 + new Vector2(1f, 1f), d1 - new Vector2(1f, 1f), UiTheme.U32(UiTheme.WithAlpha(UiTheme.PlaceholderBorder, 0.9f)), radius - 1f, ImDrawFlags.RoundCornersAll, 1f);
            string glyph = string.IsNullOrWhiteSpace(spec.PlaceholderGlyph) ? "衣" : spec.PlaceholderGlyph;
            Vector2 gs = SafeCalcTextSize(glyph);
            Vector4 phc = UiTheme.WithAlpha(UiTheme.PlaceholderIcon, 0.55f);
            SafeDrawText(dl, new Vector2(d0.X + (cardW - gs.X) * 0.5f, d0.Y + cardH * 0.36f - gs.Y * 0.5f), UiTheme.U32(phc), glyph);
            string none = "暂无封面";
            Vector2 ns = SafeCalcTextSize(none);
            SafeDrawText(dl, new Vector2(d0.X + (cardW - ns.X) * 0.5f, d0.Y + cardH * 0.36f + 12f), UiTheme.U32(UiTheme.WithAlpha(UiTheme.PlaceholderIcon, 0.75f)), none);
        }

        // 底部柔和暗色渐变遮罩（承托标题 + 备注，无厚重灰底框）
        float gradH = MathF.Min(136f, cardH * 0.44f);
        float dimMul = spec.Dim ? 0.72f : 1f;
        uint gTrans = UiTheme.U32(new Vector4(0.03f, 0.03f, 0.05f, 0f));
        uint gSolid = UiTheme.U32(new Vector4(0.03f, 0.03f, 0.05f, 0.86f * dimMul));
        uint gMid = UiTheme.U32(new Vector4(0.03f, 0.03f, 0.05f, 0.36f * dimMul));
        float gy = d1.Y - gradH;
        float gyMid = gy + gradH * 0.46f;
        float gySolid = d1.Y - radius - 2f;
        dl.AddRectFilledMultiColor(new Vector2(d0.X, gy), new Vector2(d1.X, gyMid), gTrans, gTrans, gMid, gMid);
        dl.AddRectFilledMultiColor(new Vector2(d0.X, gyMid), new Vector2(d1.X, gySolid), gMid, gMid, gSolid, gSolid);
        dl.AddRectFilled(new Vector2(d0.X, gySolid - 2f), new Vector2(d1.X, d1.Y), gSolid, radius, ImDrawFlags.RoundCornersBottom);

        // 标题 + 备注
        dl.PushClipRect(new Vector2(d0.X + 10f, d0.Y + 4f), new Vector2(d1.X - 10f, d1.Y - 4f), true);
        try
        {
            string title = FitText(dl, SanitizeUiText(spec.Title, 120), cardW - 22f);
            float titleSize = Math.Clamp(cardW * 0.066f, 12.5f, 15.5f);
            uint titleCol = UiTheme.U32(new Vector4(0.98f, 0.97f, 0.95f, spec.Dim ? 0.78f : 1f));
            float titleY = d1.Y - (string.IsNullOrEmpty(spec.Subtitle) ? 26f : 44f);
            SafeDrawText(dl, new Vector2(d0.X + 11f, titleY), titleCol, title);
            if (!string.IsNullOrEmpty(spec.Subtitle))
            {
                string sub = FitText(dl, SanitizeUiText(spec.Subtitle, 120), cardW - 22f);
                SafeDrawText(dl, new Vector2(d0.X + 11f, d1.Y - 22f), UiTheme.U32(new Vector4(0.93f, 0.91f, 0.88f, spec.Dim ? 0.6f : 0.82f)), sub);
            }
        }
        finally
        {
            dl.PopClipRect();
        }

        // 描边 / 选中 / 当前穿戴流光
        uint borderCol = spec.Selected
            ? UiTheme.U32(UiTheme.Primary)
            : hovered
                ? UiTheme.U32(UiTheme.WithAlpha(UiTheme.Mix(UiTheme.BorderSoft, UiTheme.Primary, 0.55f), 0.90f))
                : UiTheme.U32(UiTheme.WithAlpha(UiTheme.BorderSoft, 0.30f));
        float borderThick = spec.Selected ? 1.8f : (hovered ? 1.3f : 1f);
        if (spec.Glow)
        {
            float pulse = 0.62f + 0.38f * (0.5f + 0.5f * MathF.Sin((float)DateTime.UtcNow.TimeOfDay.TotalSeconds * 3.2f));
            Vector4 gc = UiTheme.Primary;
            for (int g = 3; g >= 1; g--)
                dl.AddRect(d0 - new Vector2(g, g), d1 + new Vector2(g, g), UiTheme.U32(new Vector4(gc.X, gc.Y, gc.Z, 0.10f * pulse)), radius + g, ImDrawFlags.RoundCornersAll, 1.5f);
            dl.AddRect(d0, d1, UiTheme.U32(new Vector4(gc.X, gc.Y, gc.Z, 0.95f * pulse)), radius, ImDrawFlags.RoundCornersAll, 2.2f);
            borderThick = 0f;
        }
        if (borderThick > 0f) dl.AddRect(d0, d1, borderCol, radius, ImDrawFlags.RoundCornersAll, borderThick);
        if (spec.Dim)
        {
            dl.AddRectFilled(d0, d1, UiTheme.U32(new Vector4(0.02f, 0.02f, 0.03f, 0.30f)), radius);
        }

        // 左上徽章（按卡片宽度动态限制数量，小卡避免遮挡封面）
        float bx = d0.X + 8f, by = d0.Y + 8f;
        int maxBadges = cardW < 170f ? 2 : 3;
        int shown = 0;
        foreach (var b in spec.Badges)
        {
            if (b.Text.Length == 0) continue;
            if (shown >= maxBadges) break;
            Vector2 bs = ImGui.CalcTextSize(b.Text);
            float bw = bs.X + 14f, bh = bs.Y + 6f;
            if (bx + bw > d1.X - 44f) break;
            dl.AddRectFilled(new Vector2(bx, by), new Vector2(bx + bw, by + bh), UiTheme.U32(UiTheme.WithAlpha(b.Bg, 0.92f)), bh * 0.5f);
            dl.AddText(new Vector2(bx + 7f, by + 3f), UiTheme.U32(b.Fg), b.Text);
            bx += bw + 4f;
            shown++;
        }

        // 右上角：放大镜（悬停浮现）
        if (hv > 0.02f)
        {
            float zAlpha = hv;
            float zD = 28f;
            Vector2 zp = new(d1.X - zD - 8f, d0.Y + 8f);
            Vector2 zc = zp + new Vector2(zD * 0.5f, zD * 0.5f);
            ImGui.SetCursorScreenPos(zp);
            ImGui.PushID("zoom_" + spec.IdKey);
            bool zClicked = ImGui.InvisibleButton("##zoomHit", new Vector2(zD, zD));
            bool zHov = ImGui.IsItemHovered();
            ImGui.PopID();
            dl.AddCircleFilled(zc, zD * 0.5f, UiTheme.U32(new Vector4(zHov ? UiTheme.Primary.X : 0.06f, zHov ? UiTheme.Primary.Y : 0.06f, zHov ? UiTheme.Primary.Z : 0.08f, 0.78f * zAlpha)), 20);
            dl.AddCircle(zc, zD * 0.5f, UiTheme.U32(UiTheme.WithAlpha(zHov ? UiTheme.Primary : UiTheme.White, 0.85f * zAlpha)), 20, 1.2f);
            DrawMiniIcon(dl, "eye", zc, zD * 0.26f, UiTheme.U32(new Vector4(1f, 1f, 1f, zAlpha * (zHov ? 1f : 0.92f))), 1.6f);
            if (zHov)
            {
                overlayHovered = true;
                ImGui.SetTooltip("查看大图（完整高清原图）");
            }
            if (zClicked) hit |= PosterHit.Zoom;
        }

        // 多图画廊：左右切图箭头 + 计数
        int imgCount = spec.Images.Count;
        if (imgCount > 1)
        {
            if (hv > 0.05f)
            {
                float aD = 28f;
                Vector2 lp = new(d0.X + 6f, d0.Y + (d1.Y - d0.Y) * 0.5f - aD * 0.5f);
                Vector2 rp = new(d1.X - aD - 6f, lp.Y);
                for (int side = 0; side < 2; side++)
                {
                    Vector2 p = side == 0 ? lp : rp;
                    Vector2 c = p + new Vector2(aD * 0.5f, aD * 0.5f);
                    ImGui.SetCursorScreenPos(p);
                    ImGui.PushID("nav_" + side + "_" + spec.IdKey);
                    bool navClicked = ImGui.InvisibleButton("##navHit", new Vector2(aD, aD));
                    bool navHov = ImGui.IsItemHovered();
                    ImGui.PopID();
                    dl.AddCircleFilled(c, aD * 0.5f, UiTheme.U32(new Vector4(0.05f, 0.05f, 0.07f, (navHov ? 0.88f : 0.62f) * hv)), 18);
                    dl.AddCircle(c, aD * 0.5f, UiTheme.U32(UiTheme.WithAlpha(UiTheme.BorderSoft, 0.6f * hv)), 18, 1f);
                    Vector4 cc = UiTheme.WithAlpha(UiTheme.White, hv * (navHov ? 1f : 0.9f));
                    float ar = aD * 0.2f;
                    if (side == 0)
                    {
                        dl.AddLine(c + new Vector2(ar * 0.5f, -ar), c + new Vector2(-ar * 0.5f, 0f), UiTheme.U32(cc), 1.8f);
                        dl.AddLine(c + new Vector2(-ar * 0.5f, 0f), c + new Vector2(ar * 0.5f, ar), UiTheme.U32(cc), 1.8f);
                    }
                    else
                    {
                        dl.AddLine(c + new Vector2(-ar * 0.5f, -ar), c + new Vector2(ar * 0.5f, 0f), UiTheme.U32(cc), 1.8f);
                        dl.AddLine(c + new Vector2(ar * 0.5f, 0f), c + new Vector2(-ar * 0.5f, ar), UiTheme.U32(cc), 1.8f);
                    }
                    if (navHov) overlayHovered = true;
                    if (navClicked) hit |= side == 0 ? PosterHit.PrevImage : PosterHit.NextImage;
                }
            }
            // 小指示点 + 1/3
            string counter = (imgIdx + 1) + "/" + imgCount;
            Vector2 cs = ImGui.CalcTextSize(counter);
            float cy = d0.Y + (d1.Y - d0.Y) * 0.5f;
            uint pillBg = UiTheme.U32(new Vector4(0.03f, 0.03f, 0.05f, 0.58f));
            Vector2 cp0 = new(d1.X - cs.X - 22f, d1.Y - cs.Y - 16f);
            dl.AddRectFilled(cp0, new Vector2(d1.X - 8f, d1.Y - 7f), pillBg, 8f);
            dl.AddText(new Vector2(cp0.X + 7f, cp0.Y + 3f), UiTheme.U32(new Vector4(1f, 1f, 1f, 0.92f)), counter);
            float dotR = 2.2f;
            float dotsW = imgCount * (dotR * 2 + 4f) - 4f;
            float dotsX = cp0.X - dotsW - 8f;
            for (int k = 0; k < Math.Min(imgCount, 8); k++)
            {
                Vector2 dc = new(dotsX + dotR + k * (dotR * 2 + 4f), cp0.Y + (cs.Y + 5f) * 0.5f + 1f);
                dl.AddCircleFilled(dc, dotR, UiTheme.U32(new Vector4(1f, 1f, 1f, k == imgIdx ? 0.95f : 0.38f)), 10);
            }
        }

        // 悬停操作图标行（轻盈浮现）
        if (spec.Hover.Count > 0 && hv > 0.03f)
        {
            float d = 32f;
            float rowY = d1.Y - 98f;
            float a = hv;
            string clicked = DrawHoverIconRow(dl, 0, new Vector2(d0.X + cardW * 0.5f, rowY), d, spec.Hover.ToArray(), a, spec.IdScope + "_" + spec.IdKey, out bool iconHov);
            if (iconHov) overlayHovered = true;
            if (clicked == "★") hit |= PosterHit.Favorite;
            else if (clicked == "📷") hit |= PosterHit.Photo;
            else if (clicked == "🗑") hit |= PosterHit.Delete;
            else if (clicked == "＋") hit |= PosterHit.Primary;
        }

        // 只有未点中/未悬停在上层图标按钮上时，才触发整卡点击（试穿）和整卡提示，彻底杜绝点击冲突。
        bool hasOverlayHit = (hit & (PosterHit.Zoom | PosterHit.Photo | PosterHit.Delete | PosterHit.Favorite | PosterHit.PrevImage | PosterHit.NextImage | PosterHit.Primary)) != 0;
        if (cardLeftClicked && !overlayHovered && !hasOverlayHit)
            hit |= PosterHit.Clicked;
        if (hovered && !overlayHovered && !string.IsNullOrEmpty(spec.Tip))
            ImGui.SetTooltip(spec.Tip);

        // 鼠标手型
        if (hovered && hit == PosterHit.None) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return hit;
    }

    // ===================== Mod 画报墙 =====================
    private string _wardrobeSelectedModDir = string.Empty;
    private string _ctxModDir = string.Empty;

    private static string ShortRaceName(string code)
    {
        string name = RaceCatalog.GetRaceDisplayName(RaceCatalog.NormalizeRaceCode(code));
        if (name.Length > 2 && name[^1] is '族' or '裔') name = name[..^1];
        return name;
    }

    private string GetCardImagePath(string previewKey, int index, int count)
    {
        var imgs = _previewCache.GetPreviewPaths(previewKey);
        if (imgs == null || imgs.Count == 0) return string.Empty;
        int i = ((index % imgs.Count) + imgs.Count) % imgs.Count;
        return imgs[i];
    }

    private void HandlePosterCommon(PosterHit hit, string previewKey, string title, string? filePathForLightbox, HoverIcon[] iconsDef, string category, bool isPresetLike = false)
    {
        // 多图切换
        if (hit.HasFlag(PosterHit.PrevImage) || hit.HasFlag(PosterHit.NextImage))
        {
            int count = _previewCache.GetPreviewPaths(previewKey).Count;
            if (count > 1)
            {
                int cur = _cardImageIndex.TryGetValue(previewKey, out var v) ? v : 0;
                _cardImageIndex[previewKey] = ((cur + (hit.HasFlag(PosterHit.NextImage) ? 1 : -1)) % count + count) % count;
            }
        }
        if (hit.HasFlag(PosterHit.Zoom))
        {
            string current = GetCardImagePath(previewKey, _cardImageIndex.TryGetValue(previewKey, out var ci) ? ci : 0, 0);
            if (!string.IsNullOrEmpty(current)) _lightboxImagePath = current;
            else if (!string.IsNullOrEmpty(filePathForLightbox)) _lightboxImagePath = filePathForLightbox;
            else SetToast("这张卡片还没有封面可以放大查看", true);
        }
    }

    private void DrawModGallery(string category)
    {
        var scopeOpt = ScopeForCategory(category);
        if (scopeOpt == null) return;
        var scope = scopeOpt.Value;
        string scopeTag = PreviewCacheService.NormalizePreviewSlotTag(WardrobeSlotService.GetScopeSlotTag(scope));
        var items = GetFilteredMods(category);

        if (items.Count == 0)
        {
            ImGui.Dummy(new Vector2(1f, 30f));
            ImGui.TextColored(UiTheme.TextMuted, "这个分类下还没有" + (_wardrobeSearch.Trim().Length > 0 ? "匹配搜索条件的" : string.Empty) + "Mod。");
            ImGui.TextDisabled("· 检查 Mod 根目录是否包含带「" + category + "」部位标签的资源；");
            ImGui.TextDisabled("· 或清空搜索 / 切换种族或职业筛选胶囊再试。");
            return;
        }

        const float gap = 14f;
        float availW = ImGui.GetContentRegionAvail().X;
        float availH = ImGui.GetContentRegionAvail().Y;
        ComputeGalleryLayout(availW, gap, out int cols, out float cardW, out float cardH);

        if (_config.WardrobeInfoViewMode)
        {
            DrawModInfoList(category, scope, scopeTag, items, availW, availH);
            return;
        }

        CardFocus focus = category == "头部" || category == "发型" ? CardFocus.Upper
            : category == "下装" || category == "脚部" ? CardFocus.Lower : CardFocus.Top;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("##ModGallery_" + category, new Vector2(availW, MathF.Max(60f, availH)), false, ImGuiWindowFlags.None);
        try
        {
        Vector2 origin = ImGui.GetCursorScreenPos();
        origin.X += 4f;
        origin.Y += 4f;
        int total = items.Count;
        int rows = (total + cols - 1) / cols;
        float rowPitch = cardH + gap;
        float scrollY = ImGui.GetScrollY();
        int firstRow = Math.Max(0, (int)MathF.Floor(scrollY / rowPitch) - 1);
        int lastRow = Math.Min(rows - 1, (int)MathF.Ceiling((scrollY + MathF.Max(60f, availH)) / rowPitch) + 1);
        int startIdx = firstRow * cols;
        int endIdx = Math.Min(total - 1, (lastRow + 1) * cols - 1);

        for (int idx = startIdx; idx <= endIdx; idx++)
        {
            int r = idx / cols, c = idx % cols;
            var mod = items[idx];
            Vector2 p = new(origin.X + c * (cardW + gap), origin.Y + r * rowPitch);
            string previewKey = mod.DirectoryName;
            var images = new List<string>(_previewCache.GetPreviewPathsForScope(previewKey, scopeTag));
            if (images.Count == 0 && mod.DiscoveredEmbeddedImages is { Count: > 0 })
                _previewCache.EnsureEmbeddedThumbnailsAsync(previewKey, mod.DiscoveredEmbeddedImages);
            bool worn = _wardrobe.ActiveTemporaryMods.TryGetValue(scope, out var curDir) && string.Equals(curDir, previewKey, StringComparison.OrdinalIgnoreCase);
            bool isRandomPick = _wardrobeRandomPick.Length > 0 && string.Equals(_wardrobeRandomPick, previewKey, StringComparison.OrdinalIgnoreCase);

            string cardSub = BuildModCardSubtitle(mod, category);
            var spec = new PosterSpec
            {
                IdKey = "mod_" + category + "_" + idx,
                PreviewKey = previewKey,
                Title = (mod.DisplayName ?? string.Empty).Trim(),
                Subtitle = cardSub,
                Images = images,
                ImageIndex = _cardImageIndex.TryGetValue(previewKey, out var ii) ? ii : 0,
                Selected = string.Equals(_wardrobeSelectedModDir, previewKey, StringComparison.OrdinalIgnoreCase),
                Glow = worn || isRandomPick,
                Dim = false,
                Favorite = IsFavoriteMod(mod),
                Focus = focus,
                IdScope = "mod",
                PlaceholderGlyph = category,
                Tip = BuildModRichTooltip(mod),
            };
            bool compactBadges = cardW < 170f;
            if (IsModPinned(mod)) spec.Badges.Add(("置顶", UiTheme.WithAlpha(UiTheme.CardBg, 0.9f), UiTheme.Amber));
            if (worn) spec.Badges.Add(("已穿", UiTheme.Primary, UiTheme.OnAccent));
            if (!compactBadges)
            {
                if (category == "发型")
                {
                    var raceNames = new List<string>();
                    if (mod.HairIdsByRace != null)
                    {
                        foreach (var kv in mod.HairIdsByRace.OrderBy(k => k.Key, StringComparer.Ordinal))
                        {
                            if (kv.Value == null || kv.Value.Count == 0) continue;
                            string sn = ShortRaceName(kv.Key);
                            if (!raceNames.Contains(sn)) raceNames.Add(sn);
                        }
                    }
                    if (raceNames.Count > 0)
                    {
                        string label = raceNames.Count <= 2 ? string.Join(" · ", raceNames) : string.Join(" · ", raceNames.Take(2)) + " +" + (raceNames.Count - 2);
                        spec.Badges.Add((label, UiTheme.WithAlpha(UiTheme.CardBg, 0.9f), UiTheme.Text));
                    }
                }
                else if (category == "武器")
                {
                    var jobs = _indexService.Jobs;
                    var jobNames = new List<string>();
                    foreach (var j in mod.WeaponJobIds ?? new List<uint>())
                    {
                        string nm = jobs != null ? jobs.GetAbbreviation(j) : j.ToString();
                        if (!string.IsNullOrWhiteSpace(nm)) jobNames.Add(nm);
                    }
                    if (jobNames.Count > 0)
                    {
                        string jl = jobNames.Count <= 2 ? string.Join("/", jobNames) : jobNames[0] + "+" + (jobNames.Count - 1);
                        spec.Badges.Add((jl, UiTheme.WithAlpha(UiTheme.CardBg, 0.9f), UiTheme.Text));
                    }
                    var bound = GetBoundJobsOfMod(mod);
                    if (bound.Count > 0)
                    {
                        string bt = bound.Count == 1 ? (jobs != null ? jobs.GetAbbreviation(bound[0]) : "职") + "·已绑" : "已绑" + bound.Count + "职";
                        spec.Badges.Add((bt, UiTheme.Emerald, UiTheme.OnAccent));
                    }
                }
                AddModBodyBadge(spec, mod);
                if (isRandomPick) spec.Badges.Add(("随机", UiTheme.Cyan, new Vector4(0.04f, 0.1f, 0.13f, 1f)));
            }

            spec.Hover.Add(new HoverIcon("★", spec.Favorite ? "取消收藏" : "收藏"));
            spec.Hover.Add(new HoverIcon("📷", "一键抓拍当前画面为封面（部位标签：" + scopeTag + "）"));
            spec.Hover.Add(new HoverIcon("🗑", "删除 / 屏蔽当前封面"));

            var hit = DrawPosterCard(spec, p, cardW, cardH);

            if (hit.HasFlag(PosterHit.Clicked)) TryApplyModInCategory(mod, scope, isRandomPick);
            if (hit.HasFlag(PosterHit.RightClicked))
            {
                _ctxModDir = previewKey;
                ImGui.OpenPopup("ModContextPopup##Wardrobe");
            }
            if (hit.HasFlag(PosterHit.Favorite)) ToggleModFavorite(mod);
            if (hit.HasFlag(PosterHit.Photo))
            {
                ScheduleCleanManualCapture(previewKey, scopeTag, category);
            }
            if (hit.HasFlag(PosterHit.Delete))
            {
                string currentImg = GetCardImagePath(previewKey, _cardImageIndex.TryGetValue(previewKey, out var di) ? di : 0, 0);
                bool ok = _previewCache.DeleteOrHidePreview(previewKey, currentImg, out var fb);
                _cardImageIndex[previewKey] = 0;
                _previewCache.ClearMemoryCache();
                SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已删除 / 屏蔽当前封面" : "删除封面失败") : fb, !ok);
            }
            HandlePosterCommon(hit, previewKey, (mod.DisplayName ?? string.Empty).Trim(), null, Array.Empty<HoverIcon>(), category);
        }

        if (ImGui.BeginPopup("ModContextPopup##Wardrobe"))
        {
            try
            {
                var ctxMod = items.FirstOrDefault(x => x != null && string.Equals(x.DirectoryName, _ctxModDir, StringComparison.OrdinalIgnoreCase));
                if (ctxMod != null) DrawModContextMenu(ctxMod, scope, category);
                else ImGui.CloseCurrentPopup();
            }
            finally
            {
                ImGui.EndPopup();
            }
        }
        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(1f, rows * rowPitch + 6f));
        }
        finally
        {
            ImGui.EndChild();
            ImGui.PopStyleVar();
        }

        DrawWeaponCrossJobPopupIfPending();
    }

    private static string SanitizeUiText(string? text, int maxChars = 256)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        int limit = Math.Min(text.Length, maxChars);
        var sb = new System.Text.StringBuilder(limit);
        for (int i = 0; i < limit; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < limit && char.IsLowSurrogate(text[i + 1]))
                {
                    sb.Append(c);
                    sb.Append(text[++i]);
                }
                else
                {
                    sb.Append('?');
                }
            }
            else if (char.IsLowSurrogate(c))
            {
                sb.Append('?');
            }
            else if (c != '\0')
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static Vector2 SafeCalcTextSize(string? text)
    {
        string safe = SanitizeUiText(text);
        if (safe.Length == 0) return Vector2.Zero;
        try { return ImGui.CalcTextSize(safe); }
        catch { return new Vector2(safe.Length * 7f, ImGui.GetTextLineHeight()); }
    }

    private static void SafeDrawText(ImDrawListPtr dl, Vector2 pos, uint col, string? text)
    {
        string safe = SanitizeUiText(text);
        if (safe.Length == 0) return;
        try { dl.AddText(pos, col, safe); }
        catch { }
    }

    private static string CleanAuthor(string? author)
    {
        var a = (author ?? string.Empty).Trim();
        if (a.Length == 0 || a.Equals("Unknown", StringComparison.OrdinalIgnoreCase) || a.Equals("未知", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        return a;
    }

    private string BuildModCardSubtitle(ModEntry mod, string category)
    {
        var parts = new List<string>();
        var note = GetModNote(_config, mod);
        if (note.Length > 0) parts.Add(note);

        string author = CleanAuthor(mod.Author);
        if (category == "⭐ 收藏")
        {
            // 跨分类合集：标明所属类型/部位（把 "发型 #119" 归一为 "发型"），方便区分
            if (mod.Slots is { Count: > 0 })
            {
                var cleanSlots = mod.Slots
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Select(s => s.Trim().StartsWith("发型", StringComparison.Ordinal) ? "发型" : s.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(3)
                    .ToList();
                if (cleanSlots.Count > 0) parts.Add(string.Join("/", cleanSlots));
            }
            if (author.Length > 0) parts.Add(author);
        }
        else if (category == "发型")
        {
            // 发型页：不重复写「发型 #xxx」，只展示适用种族与作者
            if (mod.HairIdsByRace != null)
            {
                var races = mod.HairIdsByRace
                    .Where(kv => kv.Value is { Count: > 0 })
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => ShortRaceName(kv.Key))
                    .Distinct()
                    .ToList();
                if (races.Count > 0)
                    parts.Add(races.Count <= 3 ? string.Join(" · ", races) : string.Join(" · ", races.Take(3)) + $" +{races.Count - 3}");
            }
            if (author.Length > 0) parts.Add(author);
        }
        else if (category == "武器")
        {
            // 武器页：展示适用职业与作者
            var jobs = _indexService.Jobs;
            if (mod.WeaponJobIds is { Count: > 0 })
            {
                var jn = mod.WeaponJobIds
                    .Select(j => jobs != null ? jobs.GetAbbreviation(j) : j.ToString())
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct()
                    .ToList();
                if (jn.Count > 0)
                    parts.Add(jn.Count <= 3 ? string.Join("/", jn) : string.Join("/", jn.Take(3)) + $" +{jn.Count - 3}");
            }
            if (author.Length > 0) parts.Add(author);
        }
        else
        {
            // 套装及各单部位分类页：已按分类归好，不再重复显示部位，只留备注与非 Unknown 作者
            if (author.Length > 0) parts.Add(author);
        }

        return string.Join(" · ", parts);
    }

    private string BuildModRichTooltip(ModEntry mod)
    {
        var lines = new List<string> { (mod.DisplayName ?? string.Empty).Trim() };
        var author = CleanAuthor(mod.Author);
        if (author.Length > 0) lines.Add("作者：" + author);
        if (mod.Slots is { Count: > 0 })
            lines.Add("部位：" + string.Join(" / ", mod.Slots.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct()));
        var (fam, sub) = ResolveModBodyInfo(mod);
        if (!string.Equals(fam, "Unknown", StringComparison.OrdinalIgnoreCase))
            lines.Add("体型：" + (string.IsNullOrWhiteSpace(sub) ? fam : $"{fam} ({sub})"));
        var tags = GetCustomTags(mod.DirectoryName).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (tags.Count > 0)
            lines.Add("标签：" + string.Join(" · ", tags.Select(t => "#" + t)));
        var note = GetModNote(_config, mod);
        if (note.Length > 0) lines.Add("备注：" + note);
        lines.Add("单击试穿 · 右键更多操作");
        return string.Join("\n", lines);
    }

    /// <summary>基础信息视图（纯文字版）：无预览图与占位方块，专注展示完整 Mod 名称与精简元数据。</summary>
    private void DrawModInfoList(string category, WardrobeApplyScope scope, string scopeTag, List<ModEntry> items, float availW, float availH)
    {
        _ = scopeTag;
        bool wide = availW >= 680f;
        int cols = wide ? 2 : 1;
        const float gapX = 8f;
        const float gapY = 5f;
        const float rowH = 50f;
        float cardW = MathF.Floor((availW - 14f - gapX * (cols - 1)) / cols);
        if (cardW < 180f) cardW = MathF.Max(180f, availW - 14f);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("##ModInfoList_" + category, new Vector2(availW, MathF.Max(60f, availH)), false, ImGuiWindowFlags.None);
        try
        {
            Vector2 origin = ImGui.GetCursorScreenPos();
            origin.X += 4f;
            origin.Y += 4f;
            ImDrawListPtr dl = ImGui.GetWindowDrawList();

            float scrollY = ImGui.GetScrollY();
            float viewTop = origin.Y + scrollY - rowH;
            float viewBot = origin.Y + scrollY + availH + rowH;
            int total = items.Count;

            for (int idx = 0; idx < total; idx++)
            {
                int r = idx / cols, c = idx % cols;
                Vector2 p0 = new(origin.X + c * (cardW + gapX), origin.Y + r * (rowH + gapY));
                if (p0.Y + rowH < viewTop || p0.Y > viewBot) continue;

                var mod = items[idx];
                Vector2 p1 = p0 + new Vector2(cardW, rowH);
                string previewKey = mod.DirectoryName;
                bool worn = _wardrobe.ActiveTemporaryMods.TryGetValue(scope, out var curDir) && string.Equals(curDir, previewKey, StringComparison.OrdinalIgnoreCase);
                bool selected = string.Equals(_wardrobeSelectedModDir, previewKey, StringComparison.OrdinalIgnoreCase);
                bool isRandomPick = _wardrobeRandomPick.Length > 0 && string.Equals(_wardrobeRandomPick, previewKey, StringComparison.OrdinalIgnoreCase);
                bool fav = IsFavoriteMod(mod);

                ImGui.SetCursorScreenPos(p0);
                ImGui.PushID("info_mod_" + category + "_" + idx);
                ImGui.InvisibleButton("##hit", new Vector2(cardW, rowH));
                bool hovered = ImGui.IsItemHovered();
                bool leftClick = ImGui.IsItemClicked(ImGuiMouseButton.Left);
                bool rightClick = hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right);
                ImGui.PopID();

                uint bg = worn
                    ? UiTheme.U32(UiTheme.WithAlpha(UiTheme.CardSelectedBg, 0.92f))
                    : hovered
                        ? UiTheme.U32(UiTheme.CardHoverBg)
                        : UiTheme.U32(UiTheme.CardBg);
                uint border = worn || isRandomPick
                    ? UiTheme.U32(UiTheme.Primary)
                    : selected || hovered
                        ? UiTheme.U32(UiTheme.WithAlpha(UiTheme.Mix(UiTheme.BorderSoft, UiTheme.Primary, 0.55f), 0.90f))
                        : UiTheme.U32(UiTheme.WithAlpha(UiTheme.BorderSoft, 0.40f));
                dl.AddRectFilled(p0, p1, bg, 8f);
                dl.AddRect(p0, p1, border, 8f, ImDrawFlags.RoundCornersAll, worn ? 1.6f : 1f);
                if (worn || selected)
                    dl.AddRectFilled(p0 + new Vector2(1f, 8f), p0 + new Vector2(3.5f, rowH - 8f), UiTheme.U32(UiTheme.Primary), 2f);

                // 右侧收藏星标与已穿胶囊预留宽度
                const float favBtnW = 24f;
                float rightReserve = favBtnW + 12f;
                if (worn) rightReserve += 44f;

                // 纯文字内容区（无左侧图片/占位方块，横向空间拉满）
                float textX = p0.X + 12f;
                float titleMaxW = MathF.Max(60f, cardW - 12f - rightReserve);
                string displayName = (mod.DisplayName ?? string.Empty).Trim();
                string subLine = BuildModCardSubtitle(mod, category);
                bool hasSub = subLine.Length > 0;

                float lineH = ImGui.GetTextLineHeight();
                float titleY = hasSub ? (p0.Y + 7f) : (p0.Y + (rowH - lineH) * 0.5f);
                dl.AddText(new Vector2(textX, titleY), UiTheme.U32(UiTheme.Text), FitTextToWidth(displayName, titleMaxW));

                if (hasSub)
                {
                    float subMaxW = MathF.Max(60f, cardW - 12f - favBtnW - 12f);
                    dl.AddText(new Vector2(textX, p0.Y + 27f), UiTheme.U32(UiTheme.TextMuted), FitTextToWidth(subLine, subMaxW));
                }

                if (worn)
                {
                    const string wornTxt = "已穿";
                    Vector2 ws = ImGui.CalcTextSize(wornTxt);
                    float pw = ws.X + 12f, ph = ws.Y + 4f;
                    Vector2 wp0 = new(p1.X - favBtnW - pw - 10f, p0.Y + (rowH - ph) * 0.5f);
                    dl.AddRectFilled(wp0, wp0 + new Vector2(pw, ph), UiTheme.U32(UiTheme.Primary), ph * 0.5f);
                    dl.AddText(new Vector2(wp0.X + 6f, wp0.Y + 2f), UiTheme.U32(UiTheme.OnAccent), wornTxt);
                }

                // 右侧收藏星标
                Vector2 favPos = new(p1.X - favBtnW - 6f, p0.Y + (rowH - favBtnW) * 0.5f);
                ImGui.SetCursorScreenPos(favPos);
                ImGui.PushID("info_fav_" + category + "_" + idx);
                bool favClick = ImGui.InvisibleButton("##fav", new Vector2(favBtnW, favBtnW));
                bool favHov = ImGui.IsItemHovered();
                ImGui.PopID();
                string star = fav ? "★" : "☆";
                Vector2 stSz = ImGui.CalcTextSize(star);
                uint starCol = fav || favHov ? UiTheme.U32(UiTheme.Primary) : UiTheme.U32(UiTheme.WithAlpha(UiTheme.TextDim, 0.55f));
                dl.AddText(new Vector2(favPos.X + (favBtnW - stSz.X) * 0.5f, favPos.Y + (favBtnW - stSz.Y) * 0.5f), starCol, star);
                if (favHov) ImGui.SetTooltip(fav ? "取消收藏" : "加入收藏");
                else if (hovered) ImGui.SetTooltip(BuildModRichTooltip(mod));

                if (favClick) ToggleModFavorite(mod);
                else if (leftClick) TryApplyModInCategory(mod, scope, isRandomPick);
                if (rightClick)
                {
                    _ctxModDir = previewKey;
                    ImGui.OpenPopup("ModContextPopup##Wardrobe");
                }
                if (hovered && !favHov) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }

            if (ImGui.BeginPopup("ModContextPopup##Wardrobe"))
            {
                try
                {
                    var ctxMod = items.FirstOrDefault(x => x != null && string.Equals(x.DirectoryName, _ctxModDir, StringComparison.OrdinalIgnoreCase));
                    if (ctxMod != null) DrawModContextMenu(ctxMod, scope, category);
                    else ImGui.CloseCurrentPopup();
                }
                finally
                {
                    ImGui.EndPopup();
                }
            }

            int rows = (total + cols - 1) / cols;
            ImGui.SetCursorScreenPos(origin);
            ImGui.Dummy(new Vector2(1f, rows * (rowH + gapY) + 6f));
        }
        finally
        {
            ImGui.EndChild();
            ImGui.PopStyleVar();
        }

        DrawWeaponCrossJobPopupIfPending();
    }

    private void TryApplyModInCategory(ModEntry mod, WardrobeApplyScope scope, bool fromRandom = false)
    {
        if (scope == WardrobeApplyScope.Weapon && _wardrobeCurrentJobId != 0 && !WeaponSupportsJob(mod, _wardrobeCurrentJobId))
        {
            OpenWeaponCrossJobPrompt(mod);
            return;
        }
        _wardrobeSelectedModDir = mod.DirectoryName;
        bool ok = _wardrobe.ApplyModInScope(mod, scope, _wardrobeCurrentRaceCode, out var feedback, out var conflictWarning);
        _wardrobeConflictWarning = string.IsNullOrWhiteSpace(conflictWarning) ? string.Empty : conflictWarning!.Trim();
        _wardrobePassiveIssue = ok ? _wardrobe.DiagnosePassiveIssuesForMod(mod, scope) : null;
        string msg = string.IsNullOrWhiteSpace(feedback) ? (ok ? "已应用「" + mod.DisplayName + "」" : "应用「" + mod.DisplayName + "」失败") : feedback;
        if (_wardrobeConflictWarning.Length > 0 && msg.IndexOf(_wardrobeConflictWarning, StringComparison.Ordinal) < 0)
            msg += "（同底模冲突：" + _wardrobeConflictWarning + "）";
        SetToast(msg, !ok || _wardrobeConflictWarning.Length > 0);
    }

    // ===================== 跨职业武器提醒 =====================
    private bool _weaponPromptOpen;
    private string _weaponPromptModDir = string.Empty;
    private uint _weaponPromptTargetJob;

    // Stage 3：点了「切换到【目标职业】并预览」后的待办预览（等职业实际变化后才应用武器）。
    private string _pendingWeaponPreviewModDir = string.Empty;
    private uint _pendingWeaponPreviewJob;
    private DateTime _pendingWeaponPreviewAtUtc;
    private DateTime _pendingWeaponPreviewDeadlineUtc;

    private void ProcessPendingWeaponPreview()
    {
        if (string.IsNullOrEmpty(_pendingWeaponPreviewModDir)) return;
        var now = DateTime.UtcNow;
        if (now >= _pendingWeaponPreviewDeadlineUtc)
        {
            string stalled = _pendingWeaponPreviewJob != 0 && _indexService.Jobs != null ? _indexService.Jobs.GetJobName(_pendingWeaponPreviewJob) : "目标职业";
            _pendingWeaponPreviewModDir = string.Empty;
            _pendingWeaponPreviewJob = 0;
            SetToast("未能切换到【" + stalled + "】，已取消自动预览武器。", true);
            return;
        }
        if (now < _pendingWeaponPreviewAtUtc) return;

        uint liveJob = 0;
        try { liveJob = _objectTable?.LocalPlayer?.ClassJob.RowId ?? 0u; } catch { liveJob = 0; }
        if (liveJob == 0 || liveJob != _pendingWeaponPreviewJob) return;

        string dir = _pendingWeaponPreviewModDir;
        _pendingWeaponPreviewModDir = string.Empty;
        _pendingWeaponPreviewJob = 0;
        if (_autoCapture.IsRunning)
        {
            SetToast("自动拍图进行中，已跳过自动预览。", true);
            return;
        }
        ModEntry? mod = null;
        try { mod = _indexService.GetSnapshot()?.FirstOrDefault(m => string.Equals(m.DirectoryName, dir, StringComparison.OrdinalIgnoreCase)); }
        catch { mod = null; }
        if (mod == null)
        {
            SetToast("未找到要预览的武器 Mod。", true);
            return;
        }
        RefreshWardrobeContext();
        _wardrobeSelectedModDir = mod.DirectoryName;
        bool ok = _wardrobe.ApplyModInScope(mod, WardrobeApplyScope.Weapon, _wardrobeCurrentRaceCode, out var feedback, out var conflictWarning);
        _wardrobeConflictWarning = string.IsNullOrWhiteSpace(conflictWarning) ? string.Empty : conflictWarning!.Trim();
        _wardrobePassiveIssue = ok ? _wardrobe.DiagnosePassiveIssuesForMod(mod, WardrobeApplyScope.Weapon) : null;
        string msg = string.IsNullOrWhiteSpace(feedback)
            ? (ok ? "已切换到【" + _wardrobeCurrentJobName + "】并预览「" + mod.DisplayName + "」" : "预览「" + mod.DisplayName + "」失败")
            : feedback;
        if (_wardrobeConflictWarning.Length > 0 && msg.IndexOf(_wardrobeConflictWarning, StringComparison.Ordinal) < 0)
            msg += "（同底模冲突：" + _wardrobeConflictWarning + "）";
        SetToast(msg, !ok || _wardrobeConflictWarning.Length > 0);
    }

    private void OpenWeaponCrossJobPrompt(ModEntry mod)
    {
        uint target = _wardrobeJobFilter != 0 && _wardrobeJobFilter != _wardrobeCurrentJobId ? _wardrobeJobFilter
            : (mod.WeaponJobIds != null ? mod.WeaponJobIds.FirstOrDefault(j => j != 0 && j != _wardrobeCurrentJobId) : 0);
        if (target == 0 && mod.WeaponJobIds != null) target = mod.WeaponJobIds.FirstOrDefault();
        _weaponPromptModDir = mod.DirectoryName;
        _weaponPromptTargetJob = target;
        _weaponPromptOpen = true;
    }

    private void DrawWeaponCrossJobPopupIfPending()
    {
        if (!_weaponPromptOpen) return;
        _weaponPromptOpen = false;
        ImGui.OpenPopup("跨职业武器提醒##WardrobeWeaponPrompt");
    }

    private void DrawWeaponCrossJobPopup()
    {
        var pad = new Vector2(22f, 18f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, pad);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, UiTheme.U32(UiTheme.WithAlpha(UiTheme.PopupBg, Math.Clamp(0.96f + (_config.WindowBgAlpha - 0.86f) * 0.2f, 0.90f, 1f))));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 14f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.Border, UiTheme.U32(UiTheme.Border));
        try
        {
            if (ImGui.BeginPopup("跨职业武器提醒##WardrobeWeaponPrompt", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
            {
                try
                {
                    var jobs = _indexService.Jobs;
                    var mod = _indexService.GetSnapshot()?.FirstOrDefault(m => string.Equals(m.DirectoryName, _weaponPromptModDir, StringComparison.OrdinalIgnoreCase));
                    string targetName = jobs != null ? jobs.GetJobName(_weaponPromptTargetJob) : _weaponPromptTargetJob.ToString();
                    string targetAbbr = jobs != null ? jobs.GetAbbreviation(_weaponPromptTargetJob) : string.Empty;
                    ImGui.TextColored(UiTheme.Amber, "⚠ 职业不匹配");
                    ImGui.Spacing();
                    ImGui.TextWrapped("「" + (mod?.DisplayName ?? _weaponPromptModDir) + "」");
                    ImGui.Spacing();
                    ImGui.Text("这是【" + targetName + "】的武器，当前是【" + _wardrobeCurrentJobName + "】");
                    ImGui.TextDisabled("直接给别的职业穿，进本后手上会拿不出来；先选一个处理方式吧。");
                    ImGui.Spacing();
                    using (UiTheme.PushButton(ButtonKind.Primary))
                    {
                        if (ImGui.Button("直接绑定给【" + targetName + "】##WeaponBindTarget", new Vector2(0f, 0f)))
                        {
                            bool ok = _wardrobe.BindWeaponToJob(_weaponPromptTargetJob, _weaponPromptModDir, out var fb);
                            SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已把武器绑定给 " + targetName : "绑定失败") : fb, !ok);
                            ImGui.CloseCurrentPopup();
                        }
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("调用 BindWeaponToJob(" + _weaponPromptTargetJob + ")，切到 " + targetName + " 时自动装备这把武器");
                    ImGui.Spacing();
                    bool canSwitchJob = _gearsetSwitcher.HasGearsetForJob(_weaponPromptTargetJob);
                    using (UiTheme.PushButton(ButtonKind.Primary))
                    {
                        ImGui.BeginDisabled(!canSwitchJob);
                        try
                        {
                            if (ImGui.Button("切换到【" + targetName + "】并预览##WeaponSwitchThenPreview", new Vector2(0f, 0f)))
                            {
                                bool ok = _gearsetSwitcher.TrySwitchToJob(_weaponPromptTargetJob, out var fb);
                                if (ok)
                                {
                                    _pendingWeaponPreviewModDir = _weaponPromptModDir;
                                    _pendingWeaponPreviewJob = _weaponPromptTargetJob;
                                    var now = DateTime.UtcNow;
                                    _pendingWeaponPreviewAtUtc = now.AddMilliseconds(600);
                                    _pendingWeaponPreviewDeadlineUtc = now.AddSeconds(8);
                                    SetToast("正在切换到【" + targetName + "】（" + targetAbbr + "）…切换完成后将自动预览该武器。");
                                }
                                else
                                {
                                    SetToast(string.IsNullOrWhiteSpace(fb) ? "切换职业失败：" + targetName : fb, true);
                                }
                                ImGui.CloseCurrentPopup();
                            }
                        }
                        finally
                        {
                            ImGui.EndDisabled();
                        }
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(canSwitchJob
                            ? "自动切换到【" + targetName + "】，待职业实际变化后自动预览这把武器（超时 8 秒取消）"
                            : "未找到该职业装备套装");
                    if (!canSwitchJob) ImGui.TextDisabled("未找到该职业装备套装（请先在游戏里为该职业保存一套套装）");
                    ImGui.Spacing();
                    using (UiTheme.PushPillButton(ButtonKind.Chip))
                    {
                        if (ImGui.Button("取消##WeaponPromptCancel")) ImGui.CloseCurrentPopup();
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
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(3);
        }
    }

    // ===================== Mod 手动置顶 =====================
    private void PinModToFront(ModEntry mod)
    {
        if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName)) return;
        _config.PinnedModDirs ??= new List<string>();
        _config.PinnedModDirs.RemoveAll(d => string.Equals(d, mod.DirectoryName, StringComparison.OrdinalIgnoreCase));
        _config.PinnedModDirs.Insert(0, mod.DirectoryName);
        _saveConfig();
        SetToast("已将「" + mod.DisplayName + "」置顶到最前");
    }

    private void UnpinMod(ModEntry mod)
    {
        if (mod == null || _config.PinnedModDirs == null) return;
        if (_config.PinnedModDirs.RemoveAll(d => string.Equals(d, mod.DirectoryName, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            _saveConfig();
            SetToast("已取消置顶「" + mod.DisplayName + "」");
        }
    }

    private void MovePinnedMod(ModEntry mod, int delta)
    {
        var pinned = _config.PinnedModDirs;
        if (pinned == null || mod == null) return;
        int index = GetPinnedIndex(pinned, mod.DirectoryName);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= pinned.Count) return;
        (pinned[index], pinned[target]) = (pinned[target], pinned[index]);
        _saveConfig();
    }

    // ===================== Mod 右键菜单 =====================
    private void DrawModContextMenu(ModEntry mod, WardrobeApplyScope scope, string category)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 8f));
        try
        {
            string previewKey = mod.DirectoryName;
            string scopeTag = PreviewCacheService.NormalizePreviewSlotTag(WardrobeSlotService.GetScopeSlotTag(scope));
            ImGui.TextDisabled(FitText(ImGui.GetWindowDrawList(), mod.DisplayName, 220f));
            ImGui.Separator();

            bool modPinned = IsModPinned(mod);
            if (ImGui.MenuItem(modPinned ? "取消置顶##ctxModPin" : "📌 置顶到最前##ctxModPin"))
            {
                if (modPinned) UnpinMod(mod); else PinModToFront(mod);
            }
            if (modPinned)
            {
                int pinIndex = GetPinnedIndex(_config.PinnedModDirs, previewKey);
                int pinCount = _config.PinnedModDirs?.Count ?? 0;
                if (ImGui.MenuItem("↑ 上移一位##ctxModPinUp", string.Empty, false, pinIndex > 0)) MovePinnedMod(mod, -1);
                if (ImGui.MenuItem("↓ 下移一位##ctxModPinDown", string.Empty, false, pinIndex >= 0 && pinIndex < pinCount - 1)) MovePinnedMod(mod, 1);
            }
            ImGui.Separator();

            if (ImGui.MenuItem("试穿这件##ctxModApply")) TryApplyModInCategory(mod, scope);
            if (ImGui.MenuItem("调整子选项...##ctxModOptions"))
            {
                _subOptionModDir = previewKey;
                _subOptionOpen = true;
            }
            if (ImGui.MenuItem("编辑备注...##ctxModNote")) OpenNotePopup(NoteTargetKind.Mod, previewKey, mod.DisplayName);

            if (ImGui.BeginMenu("🏷 自定义标签##ctxModCustomTags"))
            {
                try
                {
                    var allTags = GetCachedCustomTags();
                    var modTags = GetCustomTags(previewKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < allTags.Count; i++)
                    {
                        var tagName = allTags[i].Tag;
                        bool hasTag = modTags.Contains(tagName);
                        if (ImGui.MenuItem($"# {tagName}##ctxTagToggle_{i}", string.Empty, hasTag))
                            ToggleModCustomTag(mod, tagName);
                    }
                    if (allTags.Count > 0) ImGui.Separator();
                    if (ImGui.MenuItem("＋ 新建 / 管理标签...##ctxTagManage"))
                        OpenCustomTagModal(mod);
                }
                finally { ImGui.EndMenu(); }
            }

            if (ImGui.MenuItem("在 Penumbra 中定位此 Mod##ctxModLocate"))
            {
                bool ok = _modSource.TryOpenModInPenumbra(previewKey);
                SetToast(ok ? "已在 Penumbra 中定位「" + mod.DisplayName + "」" : "未能在 Penumbra 中定位该 Mod（请确认已安装并启用 Penumbra）", !ok);
            }
            if (!_config.WardrobeInfoViewMode)
            {
                ImGui.Separator();
                if (ImGui.MenuItem("查看大图##ctxModZoom"))
                {
                    string img = GetCardImagePath(previewKey, _cardImageIndex.TryGetValue(previewKey, out var ci) ? ci : 0, 0);
                    if (!string.IsNullOrEmpty(img)) _lightboxImagePath = img; else SetToast("这张卡片还没有封面", true);
                }
                if (ImGui.MenuItem("抓拍当前画面为封面##ctxModCapture"))
                {
                    ScheduleCleanManualCapture(previewKey, scopeTag, category);
                }
                if (ImGui.MenuItem("从剪贴板贴图##ctxModPaste"))
                {
                    bool ok = _previewCache.TryPasteFromClipboard(previewKey, out var fb, scopeTag);
                    _cardImageIndex[previewKey] = 0;
                    _previewCache.ClearMemoryCache();
                    SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已从剪贴板粘贴封面" : "剪贴板里没有可用的图片") : fb, !ok);
                }
                string currentImg = GetCardImagePath(previewKey, _cardImageIndex.TryGetValue(previewKey, out var di) ? di : 0, 0);
                bool canPrimary = currentImg.Length > 0;
                if (ImGui.MenuItem("设为默认主封面##ctxModPrimary", string.Empty, false, canPrimary))
                {
                    bool ok = _previewCache.PromotePreviewToPrimary(previewKey, currentImg, out var fb);
                    _cardImageIndex[previewKey] = 0;
                    _previewCache.ClearMemoryCache();
                    SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已设为默认主封面" : "设置主封面失败") : fb, !ok);
                }
                if (ImGui.MenuItem("删除 / 屏蔽当前封面##ctxModDeletePreview", string.Empty, false, canPrimary || _previewCache.GetPreviewPaths(previewKey).Count > 0))
                {
                    bool ok = _previewCache.DeleteOrHidePreview(previewKey, currentImg, out var fb);
                    _cardImageIndex[previewKey] = 0;
                    _previewCache.ClearMemoryCache();
                    SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已删除 / 屏蔽当前封面" : "删除封面失败") : fb, !ok);
                }
            }
            ImGui.Separator();
            bool fav = IsFavoriteMod(mod);
            if (ImGui.MenuItem(fav ? "★ 取消收藏##ctxModFav" : "☆ 收藏##ctxModFav")) ToggleModFavorite(mod);
            bool excluded = _config.RandomExcludedMods.Contains(previewKey);
            if (ImGui.MenuItem("不参与随机##ctxModRandomExclude", string.Empty, excluded))
            {
                if (excluded) _config.RandomExcludedMods.Remove(previewKey); else _config.RandomExcludedMods.Add(previewKey);
                _saveConfig();
                SetToast(excluded ? "已恢复参与随机" : "已把「" + mod.DisplayName + "」标为不参与随机");
            }
            if (scope == WardrobeApplyScope.Weapon && _wardrobeCurrentJobId != 0)
            {
                ImGui.Separator();
                bool boundToCur = _config.JobWeaponBindings.TryGetValue(_wardrobeCurrentJobId, out var bdir) && string.Equals(bdir, previewKey, StringComparison.OrdinalIgnoreCase);
                if (ImGui.MenuItem(boundToCur ? "解除当前职业绑定##ctxModUnbind" : "绑定当前职业（" + _wardrobeCurrentJobName + "）##ctxModBind"))
                {
                    if (boundToCur) { _wardrobe.UnbindWeaponForJob(_wardrobeCurrentJobId, out var fb); SetToast(string.IsNullOrWhiteSpace(fb) ? "已解除当前职业的武器绑定" : fb); }
                    else { bool ok = _wardrobe.BindWeaponToJob(_wardrobeCurrentJobId, previewKey, out var fb); SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已绑定为 " + _wardrobeCurrentJobName + " 的武器" : "绑定失败") : fb, !ok); }
                }
            }
        }
        finally
        {
            ImGui.PopStyleVar();
        }
    }
}
