using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace ModAtlas.UI;

/// <summary>
/// Mixwell 3.0 纯视觉常量层（零业务逻辑）：
/// 通透深蓝灰画廊风格——克制边框噪音、靠明度层次和柔和渐变压出高级感。
/// 严格 4/8px 栅格、HexToU32 ABGR 转换、ImGuiHelpers.GlobalScale DPI 缩放。
/// </summary>
public static class Theme
{
    // ── 核心色板（标准 RGB 十六进制）──
    public const uint HexBg = 0x131B24;
    public const uint HexHeaderBg = 0x0F161E;
    public const uint HexSidebarBg = 0x101821;
    public const uint HexSubSidebarBg = 0x121B24;
    public const uint HexSectionBg = 0x18232E;
    public const uint HexPopupBg = 0x16202B;
    public const uint HexInputBg = 0x0E151C;
    public const uint HexCard = 0x192430;
    public const uint HexCardHover = 0x202F3E;
    public const uint HexCardPlaceholderTop = 0x1C2836;
    public const uint HexCardPlaceholderBottom = 0x111922;
    public const uint HexPosterScrim = 0x090F15;
    public const uint HexBorder = 0x273747;
    public const uint HexBorderSubtle = 0x1D2A38;
    public const uint HexBorderHover = 0x456380;
    public const uint HexCyan = 0x55CBE8;
    public const uint HexCyanSoft = 0x1A3544;
    public const uint HexCyanHover = 0x224658;
    public const uint HexGold = 0xE5B55A;
    public const uint HexText = 0xECF2F8;
    public const uint HexMuted = 0x8BA1B6;
    public const uint HexDim = 0x586E84;
    public const uint HexDarkText = 0x0C131A;
    public const uint HexWarn = 0xF28C73;
    public const uint HexBadgeBackdrop = 0x0A1017;

    // ── 常用 Vector4 样式色 ──
    public static readonly Vector4 ColBg = HexToVec4(HexBg, 0.96f);
    public static readonly Vector4 ColHeaderBg = HexToVec4(HexHeaderBg, 0.98f);
    public static readonly Vector4 ColSidebarBg = HexToVec4(HexSidebarBg, 0.88f);
    public static readonly Vector4 ColSubSidebarBg = HexToVec4(HexSubSidebarBg, 0.65f);
    public static readonly Vector4 ColSectionBg = HexToVec4(HexSectionBg, 0.95f);
    public static readonly Vector4 ColPopupBg = HexToVec4(HexPopupBg, 0.98f);
    public static readonly Vector4 ColInputBg = HexToVec4(HexInputBg, 0.92f);
    public static readonly Vector4 ColCard = HexToVec4(HexCard, 1.0f);
    public static readonly Vector4 ColCardHover = HexToVec4(HexCardHover, 1.0f);
    public static readonly Vector4 ColBorder = HexToVec4(HexBorder, 0.65f);
    public static readonly Vector4 ColBorderSubtle = HexToVec4(HexBorderSubtle, 0.85f);
    public static readonly Vector4 ColCyan = HexToVec4(HexCyan, 1.0f);
    public static readonly Vector4 ColCyanSoft = HexToVec4(HexCyanSoft, 1.0f);
    public static readonly Vector4 ColGold = HexToVec4(HexGold, 1.0f);
    public static readonly Vector4 ColText = HexToVec4(HexText, 1.0f);
    public static readonly Vector4 ColMuted = HexToVec4(HexMuted, 1.0f);
    public static readonly Vector4 ColDim = HexToVec4(HexDim, 1.0f);
    public static readonly Vector4 ColDarkText = HexToVec4(HexDarkText, 1.0f);
    public static readonly Vector4 ColWarn = HexToVec4(HexWarn, 1.0f);

    // ── 4/8px 栅格与圆角（基础逻辑像素，使用前需 Scale）──
    public const float Space4 = 4f;
    public const float Space8 = 8f;
    public const float Space12 = 12f;
    public const float Space16 = 16f;
    public const float HeaderHeight = 44f;
    public const float CardGap = 12f;
    public const float Rounding = 7f;
    public const float WindowRounding = 9f;
    public const float CardAspectRatio = 4f / 3f; // 整张卡片严格 3:4 海报比例

    public static float GlobalScale => Math.Max(0.5f, ImGuiHelpers.GlobalScale);

    public static float Scale(float px) => MathF.Round(px * GlobalScale);

    public static Vector2 Scale(float x, float y) => new(MathF.Round(x * GlobalScale), MathF.Round(y * GlobalScale));

    public static float Snap(float v) => MathF.Round(v);

    public static Vector2 Snap(Vector2 v) => new(MathF.Round(v.X), MathF.Round(v.Y));

    /// <summary>
    /// 将标准 RGB 十六进制（如 0x55CBE8）转为 ImGui DrawList 所需的 ABGR uint32。
    /// </summary>
    public static uint HexToU32(uint rgb, byte alpha = 0xFF)
    {
        uint r = (rgb >> 16) & 0xFF;
        uint g = (rgb >> 8) & 0xFF;
        uint b = rgb & 0xFF;
        return ((uint)alpha << 24) | (b << 16) | (g << 8) | r;
    }

    public static Vector4 HexToVec4(uint rgb, float alpha = 1.0f)
    {
        float r = ((rgb >> 16) & 0xFF) / 255f;
        float g = ((rgb >> 8) & 0xFF) / 255f;
        float b = (rgb & 0xFF) / 255f;
        return new Vector4(r, g, b, Math.Clamp(alpha, 0f, 1f));
    }

    public static uint LerpU32(uint rgbA, uint rgbB, float t, byte alpha = 0xFF)
    {
        t = Math.Clamp(t, 0f, 1f);
        byte r = (byte)MathF.Round(((rgbA >> 16) & 0xFF) + (((int)((rgbB >> 16) & 0xFF) - (int)((rgbA >> 16) & 0xFF)) * t));
        byte g = (byte)MathF.Round(((rgbA >> 8) & 0xFF) + (((int)((rgbB >> 8) & 0xFF) - (int)((rgbA >> 8) & 0xFF)) * t));
        byte b = (byte)MathF.Round((rgbA & 0xFF) + (((int)(rgbB & 0xFF) - (int)(rgbA & 0xFF)) * t));
        return ((uint)alpha << 24) | ((uint)b << 16) | ((uint)g << 8) | r;
    }

    public static void PushWindowTheme()
    {
        ImGui.PushStyleColor(ImGuiCol.WindowBg, ColBg);
        ImGui.PushStyleColor(ImGuiCol.TitleBg, ColHeaderBg);
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, ColHeaderBg);
        ImGui.PushStyleColor(ImGuiCol.TitleBgCollapsed, ColHeaderBg);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, ColPopupBg);
        ImGui.PushStyleColor(ImGuiCol.Border, ColBorder);
        ImGui.PushStyleColor(ImGuiCol.Separator, ColBorderSubtle);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, ColInputBg);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, ColCard);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, ColCyanSoft);
        ImGui.PushStyleColor(ImGuiCol.Button, HexToVec4(HexCard, 0.72f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, ColCyanSoft);
        ImGui.PushStyleColor(ImGuiCol.Header, ColCyanSoft);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, HexToVec4(HexCyanHover, 1f));
        ImGui.PushStyleColor(ImGuiCol.CheckMark, ColCyan);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, HexToVec4(HexBorder, 0.45f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, HexToVec4(HexBorderHover, 0.80f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, HexToVec4(HexCyan, 0.85f));
        ImGui.PushStyleColor(ImGuiCol.Text, ColText);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Scale(WindowRounding));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Scale(Rounding));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, Scale(10f, 6f));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Scale(Rounding));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, Scale(Rounding));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, Scale(5f));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, Scale(3f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Scale(Space12, Space12));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Scale(Space8, Space8));
    }

    public static void PopWindowTheme()
    {
        ImGui.PopStyleVar(13);
        ImGui.PopStyleColor(23);
    }
}
