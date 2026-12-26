using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using ModAtlas.Services;

namespace ModAtlas.UI;

/// <summary>
/// 批量连拍期间的极简悬浮进度条：
/// 停靠在屏幕左上角（远离居中裁切区），显示「连拍中 X/Y · 当前：xxx · 约剩 ...」与「暂停」按钮；
/// 在真正抓帧（CaptureFrame）瞬间自动隐藏，避免污染截图。
/// </summary>
public sealed class CaptureOverlayWindow : Window
{
    private readonly Configuration _config;
    private readonly AutoCaptureService _autoCapture;
    private IDisposable? _themeScope;

    public CaptureOverlayWindow(Configuration config, AutoCaptureService autoCapture)
        : base("Mixwell · 连拍进度###MixwellCaptureOverlay",
            ImGuiWindowFlags.NoTitleBar
            | ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoNav
            | ImGuiWindowFlags.NoCollapse)
    {
        _config = config;
        _autoCapture = autoCapture;
        IsOpen = true;
        RespectCloseHotkey = false;
    }

    public override bool DrawConditions()
        => _autoCapture.IsRunning && !_autoCapture.IsCapturingFrame;

    public override void PreDraw()
    {
        base.PreDraw();
        _themeScope?.Dispose();
        _themeScope = UiTheme.Push(_config.ThemePreset, 0.92f);

        Vector2 vpPos;
        try { vpPos = ImGui.GetMainViewport().WorkPos; }
        catch { vpPos = Vector2.Zero; }
        ImGui.SetNextWindowPos(vpPos + new Vector2(18f, 18f), ImGuiCond.Always);
    }

    public override void PostDraw()
    {
        try
        {
            _themeScope?.Dispose();
            _themeScope = null;
        }
        finally
        {
            base.PostDraw();
        }
    }

    public override void Draw()
    {
        int done = _autoCapture.CompletedCount;
        int total = Math.Max(1, _autoCapture.TotalCount);
        string current = _autoCapture.CurrentModDisplayName;
        if (current.Length > 26) current = current[..26] + "…";

        string etaText = string.Empty;
        var eta = _autoCapture.EstimatedRemainingSeconds;
        if (eta.HasValue && eta.Value >= 1.0)
        {
            int sec = (int)Math.Ceiling(eta.Value);
            etaText = sec >= 60 ? $" · 约剩 {sec / 60}m{sec % 60:D2}s" : $" · 约剩 {sec}s";
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.Primary, $"● 连拍中 {done}/{total}");
        if (!string.IsNullOrWhiteSpace(current))
        {
            ImGui.SameLine(0f, 6f);
            ImGui.TextUnformatted($"· 当前：{current}");
        }
        if (etaText.Length > 0)
        {
            ImGui.SameLine(0f, 4f);
            ImGui.TextDisabled(etaText);
        }

        ImGui.SameLine(0f, 10f);
        using (UiTheme.PushPillButton(ButtonKind.Danger))
        {
            if (ImGui.Button("暂停##CaptureOverlayStop", new Vector2(56f, 24f)))
                _autoCapture.RequestPause();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("暂停批量连拍并自动还原角色外观与 HUD（已拍好的封面会保留）");

        float ratio = Math.Clamp((float)done / total, 0f, 1f);
        ImGui.ProgressBar(ratio, new Vector2(MathF.Max(260f, ImGui.GetContentRegionAvail().X), 6f), string.Empty);
    }
}
