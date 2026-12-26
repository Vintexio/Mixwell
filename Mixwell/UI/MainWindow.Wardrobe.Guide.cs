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

}
