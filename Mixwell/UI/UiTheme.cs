using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace ModAtlas.UI;

/// <summary>按钮的语义色板（只通过 PushStyleColor 临时覆盖，不修改全局样式）。</summary>
public enum ButtonKind
{
    Primary,
    Secondary,
    Danger,
    Orange,
    Amber,
    Chip,
    ChipActive
}

/// <summary>
/// ModAtlas 局部时尚主题：高定黑金 / 柔雾蔷薇 / 清透琉璃 三套皮肤。
/// 所有作用域只在当前窗口生命周期内 Push，Dispose 时按相反顺序 Pop，
/// 绝不直接修改 ImGui.GetStyle()，确保不会污染卫月或其他插件。
/// </summary>
public static class UiTheme
{
    public const int ThemeCount = 3;

    public static readonly string[] ThemeNames = { "高定黑金", "柔雾蔷薇", "清透琉璃" };

    // ---- 当前皮肤（静态属性，随 Push 的 preset/alpha 动态变化）----
    private sealed class Palette
    {
        public Vector4 Window, Panel, Popup, Text, TextMuted, TextFaint, TextDim, White;
        public Vector4 Border, BorderSoft, CardBg, CardHoverBg, CardSelectedBg;
        public Vector4 PlaceholderBg, PlaceholderBorder, PlaceholderIcon, BadgeBg, SelectionBg, TagBg, TagText;
        public Vector4 Primary, PrimaryHover, PrimaryActive, OnAccent;
        public Vector4 Secondary, SecondaryHover, SecondaryActive, ChipBg, ChipHover, ChipActiveBg;
        public Vector4 FrameBg, FrameBgHovered, FrameBgActive;
        public Vector4 Blue, Emerald, Coral, Amber, Cyan, TitleBgActive;
    }

    private static Palette _cur = BuildPalette(0, 0.86f);
    private static int _curPreset;
    private static float _curAlpha = 0.86f;

    public static int CurrentPreset => _curPreset;
    public static float CurrentAlpha => _curAlpha;

    // ---- 基础色板（属性）----
    public static Vector4 WindowBg => _cur.Window;
    public static Vector4 PanelBg => _cur.Panel;
    public static Vector4 PopupBg => _cur.Popup;
    public static Vector4 Text => _cur.Text;
    public static Vector4 TextMuted => _cur.TextMuted;
    public static Vector4 TextFaint => _cur.TextFaint;
    public static Vector4 TextDim => _cur.TextDim;
    public static Vector4 White => _cur.White;
    public static Vector4 Border => _cur.Border;
    public static Vector4 BorderSoft => _cur.BorderSoft;
    public static Vector4 CardBg => _cur.CardBg;
    public static Vector4 CardHoverBg => _cur.CardHoverBg;
    public static Vector4 CardSelectedBg => _cur.CardSelectedBg;
    public static Vector4 PlaceholderBg => _cur.PlaceholderBg;
    public static Vector4 PlaceholderBorder => _cur.PlaceholderBorder;
    public static Vector4 PlaceholderIcon => _cur.PlaceholderIcon;
    public static Vector4 BadgeBg => _cur.BadgeBg;
    public static Vector4 SelectionBg => _cur.SelectionBg;
    public static Vector4 TagBg => _cur.TagBg;
    public static Vector4 TagText => _cur.TagText;

    // ---- 语义色 ----
    public static Vector4 Primary => _cur.Primary;
    public static Vector4 PrimaryHover => _cur.PrimaryHover;
    public static Vector4 PrimaryActive => _cur.PrimaryActive;
    public static Vector4 OnAccent => _cur.OnAccent;
    public static Vector4 Accent => _cur.Primary;
    public static Vector4 Blue => _cur.Blue;
    public static Vector4 Emerald => _cur.Emerald;
    public static Vector4 Coral => _cur.Coral;
    public static Vector4 Amber => _cur.Amber;
    public static Vector4 Cyan => _cur.Cyan;
    public static readonly Vector4 Orange = Hex(0xD97706);
    public static readonly Vector4 OrangeHover = Hex(0xE88A16);
    public static readonly Vector4 OrangeActive = Hex(0xB96007);
    public static readonly Vector4 OrangeText = Hex(0x1A1205);
    public static readonly Vector4 Danger = Hex(0xC94755);
    public static readonly Vector4 DangerHover = Hex(0xDB5967);
    public static readonly Vector4 DangerActive = Hex(0xAB3745);
    public static Vector4 Secondary => _cur.Secondary;
    public static Vector4 SecondaryHover => _cur.SecondaryHover;
    public static Vector4 SecondaryActive => _cur.SecondaryActive;
    public static Vector4 ChipBg => _cur.ChipBg;
    public static Vector4 ChipHover => _cur.ChipHover;
    public static Vector4 ChipActiveBg => _cur.ChipActiveBg;

    public static Vector4 Hex(uint rgb, float alpha = 1f) => new(
        ((rgb >> 16) & 0xFF) / 255f,
        ((rgb >> 8) & 0xFF) / 255f,
        (rgb & 0xFF) / 255f,
        alpha);

    public static Vector4 WithAlpha(Vector4 c, float alpha) => new(c.X, c.Y, c.Z, alpha);

    public static Vector4 Mix(Vector4 a, Vector4 b, float t) => new(
        a.X + (b.X - a.X) * t,
        a.Y + (b.Y - a.Y) * t,
        a.Z + (b.Z - a.Z) * t,
        a.W + (b.W - a.W) * t);

    public static uint U32(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);

    /// <summary>某套皮肤的主强调色（用于外观弹层的色板预览）。</summary>
    public static Vector4 GetThemeAccent(int preset) => Hex(preset switch { 1 => 0xE8A8B8u, 2 => 0x8CD4EAu, _ => 0xDFBC82u });

    private static Palette BuildPalette(int preset, float alpha)
    {
        alpha = Math.Clamp(alpha, 0.45f, 1f);
        var p = new Palette();
        float winA = alpha;
        float childA = Math.Clamp(alpha * 0.94f + 0.01f, 0.42f, 0.98f);
        float popupA = Math.Clamp(alpha + 0.10f, 0.92f, 1f);
        float cardA = Math.Clamp(alpha + 0.05f, 0.55f, 1f);
        uint cWindow, cPanel, cPopup, cText, cMuted, cFaint, cDim, cBorderSoft, cCard, cCardHover, cCardSel;
        uint cPlaceholder, cPlaceholderBorder, cPlaceholderIcon, cBadge, cSelection, cTagBg, cTagText;
        uint cPrimary, cPrimaryHover, cPrimaryActive, cOnAccent, cSecondary, cSecondaryHover, cSecondaryActive;
        uint cChip, cChipHover, cChipActive, cFrame, cFrameHover, cFrameActive, cBlue, cEmerald, cCoral, cCyan, cAmber, cTitleActive;

        switch (preset)
        {
            case 1: // 柔雾蔷薇（对齐 Mixwell 柔雾蔷薇图标色系）
                cWindow = 0x16111B; cPanel = 0x1D1624; cPopup = 0x241C2D; cTitleActive = 0x1F1827;
                cText = 0xF7EFF3; cMuted = 0xC4B0BF; cDim = 0x9B889C; cFaint = 0x7A697E; cBorderSoft = 0x3D2F47;
                cCard = 0x221A2B; cCardHover = 0x2D2238; cCardSel = 0x382843;
                cPlaceholder = 0x1B1522; cPlaceholderBorder = 0x3F304A; cPlaceholderIcon = 0x8B7194;
                cBadge = 0x33263D; cSelection = 0x452F4B; cTagBg = 0x422B3B; cTagText = 0xF8D2DC;
                cPrimary = 0xE8A8B8; cPrimaryHover = 0xF5C2CF; cPrimaryActive = 0xCE8B9C; cOnAccent = 0x241019;
                cSecondary = 0x2B2134; cSecondaryHover = 0x392C45; cSecondaryActive = 0x211929;
                cChip = 0x261D2F; cChipHover = 0x352842; cChipActive = 0x201828;
                cFrame = 0x251C2D; cFrameHover = 0x33263E; cFrameActive = 0x3F2F4C;
                cBlue = 0xA8B8F5; cEmerald = 0x7EDAB2; cCoral = 0xF58C9B; cCyan = 0x9AD8E8; cAmber = 0xF7C670;
                break;
            case 2: // 清透琉璃
                cWindow = 0x0C1620; cPanel = 0x111F2B; cPopup = 0x162836; cTitleActive = 0x142634;
                cText = 0xECF5FA; cMuted = 0xA2BAC9; cDim = 0x7F98AA; cFaint = 0x647C8E; cBorderSoft = 0x233A4B;
                cCard = 0x142431; cCardHover = 0x1C3142; cCardSel = 0x203B4E;
                cPlaceholder = 0x0F1E2A; cPlaceholderBorder = 0x2A4457; cPlaceholderIcon = 0x56778D;
                cBadge = 0x1D3344; cSelection = 0x22445E; cTagBg = 0x1E3D50; cTagText = 0xC6EDF9;
                cPrimary = 0x8CD4EA; cPrimaryHover = 0xA9E3F3; cPrimaryActive = 0x6BBDD6; cOnAccent = 0x071822;
                cSecondary = 0x1A2E3D; cSecondaryHover = 0x264053; cSecondaryActive = 0x13222E;
                cChip = 0x162937; cChipHover = 0x223B4D; cChipActive = 0x122330;
                cFrame = 0x162A38; cFrameHover = 0x213B4D; cFrameActive = 0x2A4A60;
                cBlue = 0x7DB8F5; cEmerald = 0x5FD9BE; cCoral = 0xF58B8B; cCyan = 0x8CD4EA; cAmber = 0xFAC55A;
                break;
            default: // 高定黑金
                cWindow = 0x12100E; cPanel = 0x191512; cPopup = 0x201A15; cTitleActive = 0x1E1813;
                cText = 0xF7F1E7; cMuted = 0xC0B29F; cDim = 0x978878; cFaint = 0x776A5C; cBorderSoft = 0x382D22;
                cCard = 0x1F1914; cCardHover = 0x2A211A; cCardSel = 0x34271C;
                cPlaceholder = 0x181310; cPlaceholderBorder = 0x3B2E22; cPlaceholderIcon = 0x7C654A;
                cBadge = 0x2E2319; cSelection = 0x3D2D1B; cTagBg = 0x3B2B1B; cTagText = 0xF2D9AC;
                cPrimary = 0xDFBC82; cPrimaryHover = 0xEED1A0; cPrimaryActive = 0xC29D63; cOnAccent = 0x191108;
                cSecondary = 0x282019; cSecondaryHover = 0x382B20; cSecondaryActive = 0x1F1812;
                cChip = 0x251D17; cChipHover = 0x34281E; cChipActive = 0x1D1712;
                cFrame = 0x261E18; cFrameHover = 0x34281E; cFrameActive = 0x413123;
                cBlue = 0x8FB8E8; cEmerald = 0x7FD9A8; cCoral = 0xF28B86; cCyan = 0xA8D4D4; cAmber = 0xFBC154;
                break;
        }

        p.Window = Hex(cWindow, winA);
        p.Panel = Hex(cPanel, childA);
        p.Popup = Hex(cPopup, popupA);
        p.TitleBgActive = Hex(cTitleActive, MathF.Max(alpha, 0.86f));
        p.Text = Hex(cText);
        p.TextMuted = Hex(cMuted);
        p.TextDim = Hex(cDim);
        p.TextFaint = Hex(cFaint);
        p.White = Hex(0xFFFFFF);
        p.Border = WithAlpha(Mix(Hex(cBorderSoft), Hex(cPrimary), 0.34f), MathF.Max(0.58f, alpha * 0.85f));
        p.BorderSoft = Hex(cBorderSoft, Math.Clamp(alpha + 0.08f, 0.55f, 0.96f));
        p.CardBg = Hex(cCard, cardA);
        p.CardHoverBg = Hex(cCardHover, cardA);
        p.CardSelectedBg = Hex(cCardSel, cardA);
        p.PlaceholderBg = Hex(cPlaceholder, childA);
        p.PlaceholderBorder = Hex(cPlaceholderBorder, Math.Clamp(alpha + 0.08f, 0.6f, 1f));
        p.PlaceholderIcon = Hex(cPlaceholderIcon);
        p.BadgeBg = Hex(cBadge, Math.Clamp(alpha + 0.06f, 0.7f, 0.98f));
        p.SelectionBg = Hex(cSelection, Math.Clamp(alpha + 0.04f, 0.7f, 1f));
        p.TagBg = Hex(cTagBg, Math.Clamp(alpha + 0.04f, 0.7f, 1f));
        p.TagText = Hex(cTagText);
        p.Primary = Hex(cPrimary);
        p.PrimaryHover = Hex(cPrimaryHover);
        p.PrimaryActive = Hex(cPrimaryActive);
        p.OnAccent = Hex(cOnAccent);
        p.Secondary = Hex(cSecondary, Math.Clamp(alpha + 0.02f, 0.62f, 1f));
        p.SecondaryHover = Hex(cSecondaryHover, Math.Clamp(alpha + 0.06f, 0.68f, 1f));
        p.SecondaryActive = Hex(cSecondaryActive, Math.Clamp(alpha, 0.6f, 1f));
        p.ChipBg = Hex(cChip, Math.Clamp(alpha + 0.02f, 0.62f, 1f));
        p.ChipHover = Hex(cChipHover, Math.Clamp(alpha + 0.06f, 0.68f, 1f));
        p.ChipActiveBg = Hex(cChipActive, Math.Clamp(alpha, 0.6f, 1f));
        p.FrameBg = Hex(cFrame, Math.Clamp(alpha + 0.03f, 0.65f, 1f));
        p.FrameBgHovered = Hex(cFrameHover, Math.Clamp(alpha + 0.06f, 0.7f, 1f));
        p.FrameBgActive = Hex(cFrameActive, Math.Clamp(alpha + 0.08f, 0.72f, 1f));
        p.Blue = Hex(cBlue);
        p.Emerald = Hex(cEmerald);
        p.Coral = Hex(cCoral);
        p.Cyan = Hex(cCyan);
        p.Amber = Hex(cAmber);
        return p;
    }

    private static (ImGuiCol Col, Vector4 Value)[] BuildThemeColors()
    {
        var p = _cur;
        return new (ImGuiCol, Vector4)[]
        {
            (ImGuiCol.Text, p.Text),
            (ImGuiCol.TextDisabled, p.TextDim),
            (ImGuiCol.WindowBg, p.Window),
            (ImGuiCol.ChildBg, p.Panel),
            (ImGuiCol.PopupBg, p.Popup),
            (ImGuiCol.Border, p.Border),
            (ImGuiCol.BorderShadow, WithAlpha(p.Window, 0f)),
            (ImGuiCol.FrameBg, p.FrameBg),
            (ImGuiCol.FrameBgHovered, p.FrameBgHovered),
            (ImGuiCol.FrameBgActive, p.FrameBgActive),
            (ImGuiCol.TitleBg, p.Panel),
            (ImGuiCol.TitleBgActive, p.TitleBgActive),
            (ImGuiCol.TitleBgCollapsed, p.Panel),
            (ImGuiCol.MenuBarBg, p.Panel),
            (ImGuiCol.ScrollbarBg, WithAlpha(p.Panel, 0.30f)),
            (ImGuiCol.ScrollbarGrab, WithAlpha(p.TextMuted, 0.35f)),
            (ImGuiCol.ScrollbarGrabHovered, WithAlpha(p.Primary, 0.55f)),
            (ImGuiCol.ScrollbarGrabActive, p.Primary),
            (ImGuiCol.CheckMark, p.Primary),
            (ImGuiCol.SliderGrab, p.Primary),
            (ImGuiCol.SliderGrabActive, p.PrimaryHover),
            (ImGuiCol.Button, p.Secondary),
            (ImGuiCol.ButtonHovered, p.SecondaryHover),
            (ImGuiCol.ButtonActive, p.SecondaryActive),
            (ImGuiCol.Header, p.SelectionBg),
            (ImGuiCol.HeaderHovered, p.WithAlphaHover()),
            (ImGuiCol.HeaderActive, p.CardSelectedBg),
            (ImGuiCol.Separator, p.BorderSoft),
            (ImGuiCol.ResizeGrip, WithAlpha(p.Primary, 0.45f)),
            (ImGuiCol.ResizeGripHovered, WithAlpha(p.Primary, 0.7f)),
            (ImGuiCol.ResizeGripActive, p.Primary),
            (ImGuiCol.Tab, p.Panel),
            (ImGuiCol.TabHovered, p.ChipHover),
            (ImGuiCol.TabActive, p.SelectionBg),
            (ImGuiCol.TabUnfocused, p.Panel),
            (ImGuiCol.TabUnfocusedActive, p.SelectionBg),
            (ImGuiCol.PlotLines, p.Primary),
            (ImGuiCol.PlotLinesHovered, p.PrimaryHover),
            (ImGuiCol.PlotHistogram, p.Primary),
            (ImGuiCol.PlotHistogramHovered, p.PrimaryHover),
            (ImGuiCol.TableHeaderBg, p.BadgeBg),
            (ImGuiCol.TableBorderStrong, p.BorderSoft),
            (ImGuiCol.TableBorderLight, p.BorderSoft),
            (ImGuiCol.TableRowBg, WithAlpha(p.White, 0f)),
            (ImGuiCol.TableRowBgAlt, WithAlpha(p.White, 0.025f)),
            (ImGuiCol.TextSelectedBg, WithAlpha(p.Primary, 0.35f)),
            (ImGuiCol.NavHighlight, p.Primary),
            (ImGuiCol.ModalWindowDimBg, Hex(0x05070C, 0.72f)),
        };
    }

    private static Vector4 WithAlphaHover(this Palette p) => Mix(p.SelectionBg, p.Primary, 0.18f);

    private const int StyleVarCount = 13;

    /// <summary>进入 ModAtlas 局部主题作用域，结束时自动恢复全部样式与上一套皮肤状态。</summary>
    public static IDisposable Push() => new ThemeScope(_curPreset, _curAlpha);

    /// <summary>进入指定皮肤/透明度（通常为 0.45~1.0）的局部主题作用域。</summary>
    public static IDisposable Push(int preset, float windowBgAlpha) => new ThemeScope(preset, windowBgAlpha);

    /// <summary>临时覆盖一个按钮的 4 个颜色；用于主操作、危险操作、高亮收件箱等。</summary>
    public static IDisposable PushButton(ButtonKind kind) => new ButtonScope(kind, pill: false);

    /// <summary>圆角胶囊按钮：短暂把 FrameRounding 调大，同时使用指定按钮色板。</summary>
    public static IDisposable PushPillButton(ButtonKind kind) => new ButtonScope(kind, pill: true);

    private static (Vector4 Bg, Vector4 Hover, Vector4 Active, Vector4 Text) GetButtonColors(ButtonKind kind)
    {
        var p = _cur;
        return kind switch
        {
            ButtonKind.Primary => (p.Primary, p.PrimaryHover, p.PrimaryActive, p.OnAccent),
            ButtonKind.Danger => (Danger, DangerHover, DangerActive, Hex(0xFFFFFF)),
            ButtonKind.Orange => (Orange, OrangeHover, OrangeActive, OrangeText),
            ButtonKind.Amber => (Hex(0xF59E0B), p.Amber, Hex(0xD97706), Hex(0x201704)),
            ButtonKind.Chip => (p.ChipBg, p.ChipHover, p.ChipActiveBg, p.TextMuted),
            ButtonKind.ChipActive => (p.Primary, p.PrimaryHover, p.PrimaryActive, p.OnAccent),
            _ => (p.Secondary, p.SecondaryHover, p.SecondaryActive, p.Text),
        };
    }

    private sealed class ThemeScope : IDisposable
    {
        private readonly Palette _prevPalette;
        private readonly int _prevPreset;
        private readonly float _prevAlpha;
        private readonly (ImGuiCol Col, Vector4 Value)[] _colors;
        private bool _disposed;

        public ThemeScope(int preset, float alpha)
        {
            _prevPalette = _cur;
            _prevPreset = _curPreset;
            _prevAlpha = _curAlpha;
            _curPreset = ((preset % ThemeCount) + ThemeCount) % ThemeCount;
            _curAlpha = Math.Clamp(alpha, 0.45f, 1f);
            _cur = BuildPalette(_curPreset, _curAlpha);

            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14f, 10f));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 12f);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 7f);
            ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 7f);
            ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 7f);
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 8f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(7f, 6f));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(9f, 5f));

            _colors = BuildThemeColors();
            foreach (var (col, value) in _colors)
                ImGui.PushStyleColor(col, value);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ImGui.PopStyleColor(_colors.Length);
            ImGui.PopStyleVar(StyleVarCount);
            _cur = _prevPalette;
            _curPreset = _prevPreset;
            _curAlpha = _prevAlpha;
        }
    }

    private sealed class ButtonScope : IDisposable
    {
        private readonly bool _pill;
        private bool _disposed;

        public ButtonScope(ButtonKind kind, bool pill)
        {
            _pill = pill;
            if (pill)
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 14f);

            var (bg, hover, active, text) = GetButtonColors(kind);
            ImGui.PushStyleColor(ImGuiCol.Button, bg);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hover);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, active);
            ImGui.PushStyleColor(ImGuiCol.Text, text);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ImGui.PopStyleColor(4);
            if (_pill)
                ImGui.PopStyleVar();
        }
    }
}
