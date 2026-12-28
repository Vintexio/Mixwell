using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace ModAtlas.UI;

/// <summary>
/// Mixwell 3.0「高定试衣间 · 炭黑柔光玻璃风」纯视觉常量层（零业务逻辑）：
/// 半透明暖炭黑玻璃底（透出游戏角色氛围）+ 香槟金与暖象牙白点缀，
/// 彻底告别深蓝工科工具味，把视觉焦点 100% 让给衣服本身。
/// </summary>
public static class Theme
{
    // ── 核心色板：暖炭黑玻璃 + 香槟金 + 暖象牙白 ──
    public const uint HexBg = 0x111014;                 // 暖炭黑玻璃主底
    public const uint HexHeaderBg = 0x0C0B0F;           // 微深浮空顶栏
    public const uint HexSidebarBg = 0x0D0C10;          // 极轻侧边底
    public const uint HexSubSidebarBg = 0x0F0E13;       // 二级目录微底
    public const uint HexSectionBg = 0x18171D;          // 弹窗卡片区块
    public const uint HexPopupBg = 0x141318;            // 浮层弹窗底
    public const uint HexInputBg = 0x19181F;            // 柔润搜索/输入底
    public const uint HexCard = 0x19181E;               // 画册卡片底
    public const uint HexCardHover = 0x222029;          // Hover 柔提亮
    public const uint HexCardPlaceholderTop = 0x1E1C24; // 无图画框上渐变
    public const uint HexCardPlaceholderBottom = 0x131217;
    public const uint HexPosterScrim = 0x0A090D;        // 封面底部柔焦暗遮罩
    public const uint HexBorder = 0x2D2A33;             // 低存在感暖灰细边
    public const uint HexBorderSubtle = 0x222028;       // 极淡分隔线
    public const uint HexBorderHover = 0x574E42;        // Hover 暖金微光边
    public const uint HexCyan = 0xDEC091;               // 主高亮：柔和香槟金（保留变量名兼容调用）
    public const uint HexCyanSoft = 0x2D261D;           // 柔和香槟金微底
    public const uint HexCyanHover = 0x3A3125;          // 香槟金 Hover 底
    public const uint HexGold = 0xEBC98E;               // 暖金星标/试穿徽章
    public const uint HexText = 0xF4EFE6;               // 暖象牙白主字
    public const uint HexMuted = 0x9C968D;              // 柔雾暖灰次字
    public const uint HexDim = 0x67625C;                // 极淡辅助字
    public const uint HexDarkText = 0x12100E;           // 金底深字
    public const uint HexWarn = 0xE58A7B;               // 柔和珊瑚红提示
    public const uint HexBadgeBackdrop = 0x0D0C10;      // 磨砂胶囊底

    // ── 常用 Vector4 样式色（更高通透度，能隐约透出背后的 FF14 角色与光影）──
    public static readonly Vector4 ColBg = HexToVec4(HexBg, 0.84f);
    public static readonly Vector4 ColHeaderBg = HexToVec4(HexHeaderBg, 0.72f);
    public static readonly Vector4 ColSidebarBg = HexToVec4(HexSidebarBg, 0.35f);
    public static readonly Vector4 ColSubSidebarBg = HexToVec4(HexSubSidebarBg, 0.22f);
    public static readonly Vector4 ColSectionBg = HexToVec4(HexSectionBg, 0.92f);
    public static readonly Vector4 ColPopupBg = HexToVec4(HexPopupBg, 0.96f);
    public static readonly Vector4 ColInputBg = HexToVec4(HexInputBg, 0.72f);
    public static readonly Vector4 ColCard = HexToVec4(HexCard, 0.92f);
    public static readonly Vector4 ColCardHover = HexToVec4(HexCardHover, 0.96f);
    public static readonly Vector4 ColBorder = HexToVec4(HexBorder, 0.55f);
    public static readonly Vector4 ColBorderSubtle = HexToVec4(HexBorderSubtle, 0.60f);
    public static readonly Vector4 ColCyan = HexToVec4(HexCyan, 1.0f);
    public static readonly Vector4 ColCyanSoft = HexToVec4(HexCyanSoft, 0.90f);
    public static readonly Vector4 ColGold = HexToVec4(HexGold, 1.0f);
    public static readonly Vector4 ColText = HexToVec4(HexText, 1.0f);
    public static readonly Vector4 ColMuted = HexToVec4(HexMuted, 1.0f);
    public static readonly Vector4 ColDim = HexToVec4(HexDim, 1.0f);
    public static readonly Vector4 ColDarkText = HexToVec4(HexDarkText, 1.0f);
    public static readonly Vector4 ColWarn = HexToVec4(HexWarn, 1.0f);

    // ── 大呼吸感圆角与栅格（基础逻辑像素，使用前需 Scale）──
    public const float Space4 = 4f;
    public const float Space8 = 8f;
    public const float Space12 = 12f;
    public const float Space16 = 16f;
    public const float HeaderHeight = 50f;
    public const float CardGap = 14f;
    public const float Rounding = 10f;
    public const float ControlRounding = 8f;
    public const float WindowRounding = 12f;
    public const float CardAspectRatio = 4f / 3f; // 3:4 时尚画册比例

    public static float GlobalScale => Math.Max(0.5f, ImGuiHelpers.GlobalScale);

    public static float Scale(float px) => MathF.Round(px * GlobalScale);

    public static Vector2 Scale(float x, float y) => new(MathF.Round(x * GlobalScale), MathF.Round(y * GlobalScale));

    public static float Snap(float v) => MathF.Round(v);

    public static Vector2 Snap(Vector2 v) => new(MathF.Round(v.X), MathF.Round(v.Y));

    /// <summary>
    /// 将标准 RGB 十六进制（如 0xDEC091）转为 ImGui DrawList 所需的 ABGR uint32。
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
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, ColCyanSoft);
        ImGui.PushStyleColor(ImGuiCol.Button, HexToVec4(HexCard, 0.78f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, ColCyanSoft);
        ImGui.PushStyleColor(ImGuiCol.Header, ColCyanSoft);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, HexToVec4(HexCyanHover, 1f));
        ImGui.PushStyleColor(ImGuiCol.CheckMark, ColCyan);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, HexToVec4(HexMuted, 0.25f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, HexToVec4(HexCyan, 0.55f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, HexToVec4(HexCyan, 0.85f));
        ImGui.PushStyleColor(ImGuiCol.Text, ColText);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Scale(WindowRounding));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Scale(ControlRounding));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, Scale(11f, 6f));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Scale(ControlRounding));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, Scale(Rounding));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, Scale(4f));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, Scale(2f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Scale(Space16, Space12));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Scale(Space8, Space8));
    }

    public static void PopWindowTheme()
    {
        ImGui.PopStyleVar(13);
        ImGui.PopStyleColor(23);
    }
}
