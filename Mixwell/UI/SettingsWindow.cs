using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;
using ModAtlas.Modules.DynamicPriority;
using ModAtlas.Services;

namespace ModAtlas.UI;

/// <summary>
/// Mixwell 统一设置窗口（5 分页信息架构）：
/// 0=外观与界面 / 1=换装与联动 / 2=截图与连拍 / 3=自动提权 / 4=图库与维护。
/// 所有连续拖动类控件走 500ms 防抖保存，所有维护操作均有即时反馈，所有控件宽度随窗口自适应。
/// </summary>
public sealed class SettingsWindow : Window
{
    public const int TabLook = 0;
    public const int TabWardrobeLink = 1;
    public const int TabCapture = 2;
    public const int TabDynamicPriority = 3;
    public const int TabMaintenance = 4;

    private static readonly (string Label, WardrobeApplyScope Scope)[] BatchCaptureScopes =
    {
        ("套装", WardrobeApplyScope.OutfitSet),
        ("头部", WardrobeApplyScope.Head),
        ("上衣", WardrobeApplyScope.Body),
        ("手部", WardrobeApplyScope.Hands),
        ("下装", WardrobeApplyScope.Legs),
        ("脚部", WardrobeApplyScope.Feet),
        ("饰品", WardrobeApplyScope.Accessories),
        ("发型", WardrobeApplyScope.Hair),
        ("武器", WardrobeApplyScope.Weapon),
    };

    private static readonly string[] DrawWeaponKeyPresets = { "Z", "X", "C", "F", "Tab", "自定义" };
    private static readonly string[] ScreenshotModeLabels =
    {
        "自动（优先原生截图，失败回退窗口抓拍）",
        "纯净窗口抓拍（GDI 窗口直截）",
        "仅原生游戏截图（触发游戏内置截图键）",
    };
    private static readonly string[] NativeScreenshotKeyPresets = { "PrintScreen", "F12", "F11", "F10", "F9", "ScrollLock", "Insert" };

    private readonly Configuration _config;
    private readonly ModIndexService _indexService;
    private readonly InboxWatcherService _inbox;
    private readonly PreviewCacheService _previewCache;
    private readonly SelfTestService _selfTest;
    private readonly Action _saveConfig;
    private readonly Action _scheduleSaveConfig;
    private readonly IModSourceAdapter? _modSource;
    private readonly AutoCaptureService? _autoCapture;
    private readonly PresetService? _presetService;
    private readonly DynamicPriorityModule? _dynamicPriorityModule;
    private readonly Action? _onResetWindowGeometry;
    private readonly Func<string?>? _onExportDiagnosticLog;
    private readonly Action? _onOpenGuideTour;

    private IDisposable? _windowThemeScope;
    private int _requestedTab = -1;
    private string _newWatchPath = string.Empty;
    private string? _lastReport;
    private string _selfTestStatus = string.Empty;
    private bool _openReportPopup;
    private string _geometryResetNotice = string.Empty;
    private string _lastExportedLogPath = string.Empty;
    private string _exportLogNotice = string.Empty;
    private string _indexRebuildNotice = string.Empty;
    private string _memoryCacheNotice = string.Empty;
    private string _diskCacheNotice = string.Empty;
    private string _inboxNotice = string.Empty;
    private string _collectionNotice = string.Empty;

    // Penumbra 集合缓存（仅在打开设置或点击刷新时拉取，绝不每帧 IPC）
    private IReadOnlyList<(Guid Id, string Name)> _collectionCache = Array.Empty<(Guid Id, string Name)>();
    private Guid _currentCollectionId = Guid.Empty;
    private string _currentCollectionName = string.Empty;
    private DateTime _collectionCacheUtc = DateTime.MinValue;

    // 批量补拍待拍数缓存（避免在设置页打开期间每帧扫全库）
    private int _batchScopeIdx;
    private string _batchFeedback = string.Empty;
    private long _batchPendingDataRev = -1;
    private long _batchPendingPreviewRev = -1;
    private int _batchPendingScopeIdx = -1;
    private int _batchPendingCount;

    // 缩略图磁盘占用缓存（按需或 15s 刷新，绝不每帧枚举磁盘）
    private DateTime _diskStatsFetchedUtc = DateTime.MinValue;
    private int _diskCacheFileCount;
    private long _diskCacheTotalBytes;

    public SettingsWindow(
        Configuration config,
        ModIndexService indexService,
        InboxWatcherService inbox,
        PreviewCacheService previewCache,
        SelfTestService selfTest,
        Action saveConfig,
        IModSourceAdapter? modSource = null,
        AutoCaptureService? autoCapture = null,
        PresetService? presetService = null,
        DynamicPriorityModule? dynamicPriorityModule = null,
        Action? onResetWindowGeometry = null,
        Func<string?>? onExportDiagnosticLog = null,
        Action? scheduleSaveConfig = null,
        Action? onOpenGuideTour = null)
        : base("Mixwell · 设置###MixwellSettingsWindow")
    {
        _config = config;
        _indexService = indexService;
        _inbox = inbox;
        _previewCache = previewCache;
        _selfTest = selfTest;
        _saveConfig = saveConfig;
        _scheduleSaveConfig = scheduleSaveConfig ?? saveConfig;
        _modSource = modSource;
        _autoCapture = autoCapture;
        _presetService = presetService;
        _dynamicPriorityModule = dynamicPriorityModule;
        _onResetWindowGeometry = onResetWindowGeometry;
        _onExportDiagnosticLog = onExportDiagnosticLog;
        _onOpenGuideTour = onOpenGuideTour;

        Size = new Vector2(660, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(480f, 420f),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    /// <summary>打开设置窗口并切到指定分页（0=外观与界面，1=换装与联动，2=截图与连拍，3=自动提权，4=图库与维护）。</summary>
    public void OpenToTab(int tabIndex)
    {
        _requestedTab = tabIndex;
        IsOpen = true;
    }

    /// <summary>打开设置窗口并直接切到「自动提权」分页（供 /pdp 命令调用）。</summary>
    public void OpenToDynamicPriorityTab() => OpenToTab(TabDynamicPriority);

    public override void PreDraw()
    {
        base.PreDraw();
        _windowThemeScope?.Dispose();
        _windowThemeScope = UiTheme.Push(_config.ThemePreset, MathF.Max(_config.WindowBgAlpha, 0.88f));
    }

    public override void PostDraw()
    {
        try
        {
            _windowThemeScope?.Dispose();
            _windowThemeScope = null;
        }
        finally
        {
            base.PostDraw();
        }
    }

    public override void Draw()
    {
        float bodyH = MathF.Max(180f, ImGui.GetContentRegionAvail().Y - 28f);

        if (ImGui.BeginTabBar("##MixwellSettingsTabs", ImGuiTabBarFlags.None))
        {
            try
            {
                ImGuiTabItemFlags f0 = _requestedTab == TabLook ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                if (ImGui.BeginTabItem("外观与界面##SetTabLook", f0))
                {
                    try
                    {
                        if (_requestedTab == TabLook) _requestedTab = -1;
                        DrawScrollBody(bodyH, DrawLookTab);
                    }
                    finally { ImGui.EndTabItem(); }
                }

                ImGuiTabItemFlags f1 = _requestedTab == TabWardrobeLink ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                if (ImGui.BeginTabItem("换装与联动##SetTabWardrobe", f1))
                {
                    try
                    {
                        if (_requestedTab == TabWardrobeLink) _requestedTab = -1;
                        DrawScrollBody(bodyH, DrawWardrobeLinkTab);
                    }
                    finally { ImGui.EndTabItem(); }
                }

                ImGuiTabItemFlags f2 = _requestedTab == TabCapture ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                if (ImGui.BeginTabItem("截图设置##SetTabCapture", f2))
                {
                    try
                    {
                        if (_requestedTab == TabCapture) _requestedTab = -1;
                        DrawScrollBody(bodyH, DrawCaptureTab);
                    }
                    finally { ImGui.EndTabItem(); }
                }

                if (_dynamicPriorityModule != null)
                {
                    ImGuiTabItemFlags f3 = _requestedTab == TabDynamicPriority ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                    if (ImGui.BeginTabItem("自动提权##SetTabPdp", f3))
                    {
                        try
                        {
                            if (_requestedTab == TabDynamicPriority) _requestedTab = -1;
                            DrawScrollBody(bodyH, () => _dynamicPriorityModule.DrawTab());
                        }
                        finally { ImGui.EndTabItem(); }
                    }
                }

                ImGuiTabItemFlags f4 = _requestedTab == TabMaintenance ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                if (ImGui.BeginTabItem("图库与维护##SetTabMaint", f4))
                {
                    try
                    {
                        if (_requestedTab == TabMaintenance) _requestedTab = -1;
                        DrawScrollBody(bodyH, DrawMaintenanceTab);
                    }
                    finally { ImGui.EndTabItem(); }
                }
            }
            finally
            {
                ImGui.EndTabBar();
            }
        }

        DrawSelfTestPopup();
    }

    private static float AdaptiveControlWidth(float max = 360f, float ratio = 0.65f)
        => Math.Clamp(ImGui.GetContentRegionAvail().X * ratio, 140f, max);

    private static void DrawScrollBody(float height, Action drawContent)
    {
        ImGui.BeginChild("##SettingsTabScroll", new Vector2(0f, MathF.Max(140f, height)), false);
        try
        {
            ImGui.Dummy(new Vector2(0f, 4f));
            drawContent();
            ImGui.Dummy(new Vector2(0f, 8f));
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    // ===================== Tab 0：外观与界面 =====================
    private void DrawLookTab()
    {
        DrawSectionTitle("主题皮肤");
        float avail = ImGui.GetContentRegionAvail().X;
        float themeBtnW = Math.Clamp((avail - 16f) / Math.Max(1, UiTheme.ThemeCount), 92f, 132f);
        for (int i = 0; i < UiTheme.ThemeCount; i++)
        {
            if (i > 0) ImGui.SameLine(0f, 8f);
            bool active = _config.ThemePreset == i;
            using (UiTheme.PushPillButton(active ? ButtonKind.Primary : ButtonKind.Secondary))
            {
                if (ImGui.Button(UiTheme.ThemeNames[i] + "##SetTheme" + i, new Vector2(themeBtnW, 30f)))
                {
                    if (_config.ThemePreset != i)
                    {
                        _config.ThemePreset = i;
                        _saveConfig();
                    }
                }
            }
        }
        ImGui.TextDisabled("切换后即时生效，仅作用于 Mixwell 窗口，不污染卫月或其他插件。");

        ImGui.Dummy(new Vector2(0f, 8f));
        DrawSectionTitle("透明度与画报密度");
        float ctrlW = AdaptiveControlWidth(360f, 0.62f);

        float alpha = _config.WindowBgAlpha;
        ImGui.SetNextItemWidth(ctrlW);
        if (ImGui.SliderFloat("主窗口背景透明度##SetAlpha", ref alpha, 0.45f, 1.0f, "%.2f"))
        {
            _config.WindowBgAlpha = Math.Clamp(alpha, 0.45f, 1.0f);
            _scheduleSaveConfig();
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) _saveConfig();

        float cardW = Math.Clamp(_config.WardrobeCardWidth, 120f, 360f);
        ImGui.SetNextItemWidth(ctrlW);
        if (ImGui.SliderFloat("画报卡片基准宽度##SetCardWidth", ref cardW, 120f, 360f, "%.0f px"))
        {
            _config.WardrobeCardWidth = Math.Clamp(cardW, 120f, 360f);
            _scheduleSaveConfig();
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) _saveConfig();
        ImGui.TextDisabled("竖版与宽屏均会按此宽度自动计算列数（主界面画报上方也可随时拖动调节）。");

        ImGui.Dummy(new Vector2(0f, 8f));
        DrawSectionTitle("窗口位置与新手引导");
        float actionW = MathF.Min(260f, MathF.Max(180f, avail * 0.52f));
        using (UiTheme.PushPillButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("恢复默认窗口位置与大小##ResetMainWindowGeometry", new Vector2(actionW, 30f)))
            {
                if (_onResetWindowGeometry != null)
                {
                    _onResetWindowGeometry();
                    _geometryResetNotice = "已恢复默认窗口位置与大小（440×820 靠右停靠）";
                }
            }
        }
        if (_onOpenGuideTour != null)
        {
            ImGui.SameLine(0f, 8f);
            using (UiTheme.PushPillButton(ButtonKind.Chip))
            {
                if (ImGui.Button("打开 7 步新手引导##SetOpenGuide", new Vector2(0f, 30f)))
                {
                    _onOpenGuideTour();
                    IsOpen = false;
                }
            }
        }
        if (!string.IsNullOrEmpty(_geometryResetNotice))
            ImGui.TextColored(UiTheme.Emerald, "✓ " + _geometryResetNotice);
        ImGui.TextDisabled("主窗口手动拖动或缩放的位置、大小会自动记住；点击上方按钮可随时复位。");
    }

    // ===================== Tab 1：换装与联动 =====================
    private void DrawWardrobeLinkTab()
    {
        DrawSectionTitle("自动化开关");
        bool autoJob = _config.AutoApplyOnJobChange;
        if (ImGui.Checkbox("切职业自动换装（600ms 防抖）##SetAutoJob", ref autoJob))
        {
            _config.AutoApplyOnJobChange = autoJob;
            _saveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("切职业时按「职业直绑 → 职能组 → 全职业兜底」自动换装，并叠加该职业单独绑定的武器。\n建议关闭 Glamourer 自带的旧自动化，避免两边同时抢着换装。");

        bool autoHeel = _config.AutoApplyHeelHeight;
        if (ImGui.Checkbox("试穿脚部 / 套装时自动调高跟（SimpleHeels）##SetAutoHeel", ref autoHeel))
        {
            _config.AutoApplyHeelHeight = autoHeel;
            _saveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("优先应用你手动记住的高度，其次解析 Mod 名称/描述/子选项中的高度值，未命中则恢复 SimpleHeels 自身规则。");

        ImGui.Dummy(new Vector2(0f, 8f));
        DrawSectionTitle("Penumbra 本地角色集合");
        if (_modSource == null || !_modSource.IsAvailable)
        {
            ImGui.TextColored(UiTheme.Amber, "Penumbra 暂未连接。");
        }
        else
        {
            if (_collectionCacheUtc == DateTime.MinValue || (DateTime.UtcNow - _collectionCacheUtc).TotalSeconds >= 10.0)
                RefreshCollectionCache();

            string currentLabel = string.IsNullOrWhiteSpace(_currentCollectionName) ? "未选择" : _currentCollectionName;
            ImGui.SetNextItemWidth(AdaptiveControlWidth(340f, 0.60f));
            if (ImGui.BeginCombo("##SetPenumbraColl", currentLabel))
            {
                try
                {
                    foreach (var (id, name) in _collectionCache)
                    {
                        bool selected = id == _currentCollectionId;
                        if (ImGui.Selectable(name + "##SetColl_" + id, selected))
                        {
                            if (_modSource.TrySetLocalPlayerCollection(id))
                            {
                                _currentCollectionId = id;
                                _currentCollectionName = name;
                                _indexService.RefreshLivePenumbraStatesAndConflicts();
                                _collectionNotice = $"已切换到集合「{name}」并同步冲突状态";
                            }
                            else
                            {
                                _collectionNotice = $"切换集合「{name}」失败，请检查 Penumbra 状态";
                            }
                        }
                        if (selected) ImGui.SetItemDefaultFocus();
                    }
                }
                finally { ImGui.EndCombo(); }
            }
            ImGui.SameLine(0f, 8f);
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("刷新列表##SetCollRefresh", new Vector2(88f, 0f)))
                {
                    RefreshCollectionCache();
                    _collectionNotice = $"已刷新集合列表（共 {_collectionCache.Count} 个集合）";
                }
            }
            if (!string.IsNullOrEmpty(_collectionNotice))
                ImGui.TextColored(UiTheme.Emerald, _collectionNotice);
            ImGui.TextDisabled("切换本地玩家使用的 Penumbra 集合后会立即刷新冲突与启用状态。");
        }

        ImGui.Dummy(new Vector2(0f, 8f));
        DrawSectionTitle("Mod 收录范围");
        bool onlyWearable = _config.OnlyGlamourerWearableMods;
        if (ImGui.Checkbox("仅收录 Glamourer 可直接试穿的 Mod（服装/发型/饰品/武器）##OnlyGlamourerWearableMods", ref onlyWearable))
        {
            _config.OnlyGlamourerWearableMods = onlyWearable;
            _saveConfig();
            _indexService.RefreshLivePenumbraStatesAndConflicts();
        }
        ImGui.TextDisabled($"全库 {_indexService.TotalModCount} 个 · 可试穿 {_indexService.WearableModCount} 个 · 当前收录 {(_config.OnlyGlamourerWearableMods ? _indexService.WearableModCount : _indexService.TotalModCount)} 个");
    }

    // ===================== Tab 2：截图设置 =====================
    private void DrawCaptureTab()
    {
        float ctrlW = AdaptiveControlWidth(340f, 0.58f);

        DrawSectionTitle("抓拍时机与裁切比例");
        int delay = _config.CaptureRedrawDelayMs;
        ImGui.SetNextItemWidth(ctrlW);
        if (ImGui.SliderInt("重绘等待时间 (ms)##CaptureDelay", ref delay, 500, 4000))
        {
            _config.CaptureRedrawDelayMs = delay;
            _scheduleSaveConfig();
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) _saveConfig();

        float cropW = _config.CaptureCropWidthRatio;
        ImGui.SetNextItemWidth(ctrlW);
        if (ImGui.SliderFloat("居中裁切宽度比例##CropWidth", ref cropW, 0.25f, 1.0f, "%.2f"))
        {
            _config.CaptureCropWidthRatio = cropW;
            _scheduleSaveConfig();
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) _saveConfig();

        float cropH = _config.CaptureCropHeightRatio;
        ImGui.SetNextItemWidth(ctrlW);
        if (ImGui.SliderFloat("居中裁切高度比例##CropHeight", ref cropH, 0.35f, 1.0f, "%.2f"))
        {
            _config.CaptureCropHeightRatio = cropH;
            _scheduleSaveConfig();
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) _saveConfig();

        bool autoHideHud = _config.AutoHideGameHudOnCapture;
        if (ImGui.Checkbox("抓拍时自动隐藏游戏 HUD##AutoHideHudOnCapture", ref autoHideHud))
        {
            _config.AutoHideGameHudOnCapture = autoHideHud;
            _saveConfig();
        }

        bool hideUnrelated = _config.CaptureHideUnrelatedSlots;
        if (ImGui.Checkbox("连拍单件时临时隐藏无关部位防遮挡##CaptureHideUnrelatedSlots", ref hideUnrelated))
        {
            _config.CaptureHideUnrelatedSlots = hideUnrelated;
            _saveConfig();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("连拍头部/上衣/手部/下装/脚部/饰品/发型时，临时隐藏其他遮挡部位，拍完自动恢复原穿搭。");

        ImGui.Dummy(new Vector2(0f, 8f));
        DrawSectionTitle("截图方式与热键适配");
        int mode = Math.Clamp(_config.CaptureScreenshotMode, 0, ScreenshotModeLabels.Length - 1);
        ImGui.SetNextItemWidth(AdaptiveControlWidth(380f, 0.68f));
        if (ImGui.BeginCombo("截图模式##CaptureMode", ScreenshotModeLabels[mode]))
        {
            try
            {
                for (int i = 0; i < ScreenshotModeLabels.Length; i++)
                {
                    bool sel = i == mode;
                    if (ImGui.Selectable(ScreenshotModeLabels[i] + "##CapMode_" + i, sel))
                    {
                        _config.CaptureScreenshotMode = i;
                        _saveConfig();
                    }
                    if (sel) ImGui.SetItemDefaultFocus();
                }
            }
            finally { ImGui.EndCombo(); }
        }

        string nativeKey = string.IsNullOrWhiteSpace(_config.CaptureNativeScreenshotKey) ? "PrintScreen" : _config.CaptureNativeScreenshotKey.Trim();
        ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X * 0.36f, 130f, 190f));
        if (ImGui.BeginCombo("原生截图按键##NativeScreenshotKey", nativeKey))
        {
            try
            {
                foreach (var preset in NativeScreenshotKeyPresets)
                {
                    bool sel = string.Equals(nativeKey, preset, StringComparison.OrdinalIgnoreCase);
                    if (ImGui.Selectable(preset + "##NatKey_" + preset, sel))
                    {
                        _config.CaptureNativeScreenshotKey = preset;
                        _saveConfig();
                    }
                    if (sel) ImGui.SetItemDefaultFocus();
                }
            }
            finally { ImGui.EndCombo(); }
        }
        if (PreviewCacheService.TryResolveNativeScreenshotVk(_config.CaptureNativeScreenshotKey, out _, out var normNative))
        {
            ImGui.SameLine(0f, 8f);
            ImGui.TextColored(UiTheme.Emerald, $"✓ 有效（{normNative}）");
        }
        else
        {
            ImGui.SameLine(0f, 8f);
            ImGui.TextColored(UiTheme.Coral, "✕ 无效键位（将回退 PrintScreen）");
        }
        ImGui.TextDisabled("笔记本/无 PrtSc 键玩家可在游戏键位设置中把截图改绑到 F12/F11 并在此保持一致，或直接切换「纯净窗口抓拍」。");

        ImGui.Dummy(new Vector2(0f, 6f));
        DrawSectionTitle("武器连拍拔刀按键");
        string curDrawKey = (_config.CaptureDrawWeaponKey ?? string.Empty).Trim();
        int presetIdx = Array.FindIndex(DrawWeaponKeyPresets, 0, DrawWeaponKeyPresets.Length - 1,
            p => string.Equals(p, curDrawKey, StringComparison.OrdinalIgnoreCase));
        if (presetIdx < 0) presetIdx = DrawWeaponKeyPresets.Length - 1;

        ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X * 0.28f, 104f, 150f));
        if (ImGui.BeginCombo("常用拔刀键##DrawKeyPreset", DrawWeaponKeyPresets[presetIdx]))
        {
            try
            {
                for (int i = 0; i < DrawWeaponKeyPresets.Length; i++)
                {
                    bool sel = i == presetIdx;
                    if (ImGui.Selectable(DrawWeaponKeyPresets[i] + "##DrawPreset_" + i, sel))
                    {
                        if (i < DrawWeaponKeyPresets.Length - 1)
                        {
                            _config.CaptureDrawWeaponKey = DrawWeaponKeyPresets[i];
                            _saveConfig();
                        }
                    }
                    if (sel) ImGui.SetItemDefaultFocus();
                }
            }
            finally { ImGui.EndCombo(); }
        }
        ImGui.SameLine(0f, 8f);
        ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X * 0.22f, 84f, 120f));
        string drawKeyEdit = _config.CaptureDrawWeaponKey ?? string.Empty;
        if (ImGui.InputText("##CaptureDrawWeaponKey", ref drawKeyEdit, 16))
        {
            _config.CaptureDrawWeaponKey = drawKeyEdit.Trim();
            _scheduleSaveConfig();
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) _saveConfig();

        bool drawKeyValid = GearsetSwitcherService.TryValidateDrawWeaponKey(_config.CaptureDrawWeaponKey, out var normDrawKey, out _);
        ImGui.SameLine(0f, 8f);
        if (drawKeyValid)
            ImGui.TextColored(UiTheme.Emerald, $"✓ 生效键位：{normDrawKey}");
        else
            ImGui.TextColored(UiTheme.Coral, "✕ 仅支持 A-Z / 0-9 / Tab / F1~F12");
    }

    // ===================== Tab 4：图库与维护 =====================
    private void DrawMaintenanceTab()
    {
        float avail = ImGui.GetContentRegionAvail().X;
        float spacing = ImGui.GetStyle().ItemSpacing.X;

        DrawSectionTitle("Mod 库回退路径与索引");
        ImGui.TextDisabled("Mod 库路径（未连接 Penumbra IPC 时的回退路径）");
        string modRoot = _config.ModRootPath ?? string.Empty;
        string effectiveRoot = _indexService.ResolveModRootPath();
        bool rootInputEmpty = string.IsNullOrWhiteSpace(modRoot);
        bool rootValid = !rootInputEmpty ? Directory.Exists(modRoot.Trim()) : (!string.IsNullOrWhiteSpace(effectiveRoot) && Directory.Exists(effectiveRoot));

        const float openBtnW = 76f;
        const float statusW = 58f;
        float rootInputW = MathF.Max(140f, avail - openBtnW - statusW - spacing * 2f);
        ImGui.SetNextItemWidth(rootInputW);
        if (ImGui.InputTextWithHint("##ModRootPath", "留空则自动读取 Penumbra IPC 目录...", ref modRoot, 512))
        {
            _config.ModRootPath = modRoot;
            _scheduleSaveConfig();
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) _saveConfig();

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        if (rootValid)
            ImGui.TextColored(UiTheme.Emerald, rootInputEmpty ? "✓ IPC" : "✓ 存在");
        else
            ImGui.TextColored(UiTheme.Coral, "✕ 无效");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(string.IsNullOrWhiteSpace(effectiveRoot) ? "未检测到有效的 Mod 目录" : $"当前生效目录：{effectiveRoot}");

        ImGui.SameLine();
        bool canOpenRoot = !string.IsNullOrWhiteSpace(effectiveRoot) && Directory.Exists(effectiveRoot);
        ImGui.BeginDisabled(!canOpenRoot);
        try
        {
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("打开目录##OpenModRootDir", new Vector2(openBtnW, 0f)))
                    OpenDirectoryInExplorer(effectiveRoot);
            }
        }
        finally { ImGui.EndDisabled(); }

        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("强制全量重建索引##RebuildIndex", new Vector2(MathF.Min(200f, avail * 0.45f), 28f)))
            {
                _indexService.StartBackgroundScan(forceFullRescan: true);
                _indexRebuildNotice = "已启动后台全量扫描，请稍候…";
            }
        }
        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        if (_indexService.IsScanning)
            ImGui.TextColored(UiTheme.Amber, $"扫描中：{_indexService.ScannedCount}/{_indexService.TotalToScan}");
        else if (!string.IsNullOrEmpty(_indexRebuildNotice))
            ImGui.TextColored(UiTheme.Emerald, "✓ " + _indexService.LastStatusMessage);
        else
            ImGui.TextDisabled(_indexService.LastStatusMessage);

        ImGui.Dummy(new Vector2(0f, 8f));
        DrawSectionTitle("显存与缩略图磁盘缓存");
        int maxTex = _config.MaxCachedTextures;
        ImGui.SetNextItemWidth(AdaptiveControlWidth(320f, 0.56f));
        if (ImGui.SliderInt("LRU 显存纹理上限##MaxCachedTextures", ref maxTex, 16, 200))
        {
            _config.MaxCachedTextures = maxTex;
            _scheduleSaveConfig();
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) _saveConfig();

        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("立即释放显存纹理缓存##ClearTextureCache", new Vector2(0f, 28f)))
            {
                int before = _previewCache.CachedTextureCount;
                _previewCache.ClearMemoryCache();
                _memoryCacheNotice = $"已释放 {before} 张显存纹理，当前纹理数：{_previewCache.CachedTextureCount}";
            }
        }
        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        if (!string.IsNullOrEmpty(_memoryCacheNotice))
            ImGui.TextColored(UiTheme.Emerald, "✓ " + _memoryCacheNotice);
        else
            ImGui.TextDisabled($"当前已驻留显存纹理：{_previewCache.CachedTextureCount} / {_config.MaxCachedTextures}");

        EnsureDiskStatsFresh();
        string diskSizeText = FormatBytes(_diskCacheTotalBytes);
        ImGui.TextDisabled($"缩略图磁盘缓存：共 {_diskCacheFileCount} 个文件 · 占用 {diskSizeText}");
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("打开缓存目录##OpenThumbCacheDir", new Vector2(0f, 28f)))
                OpenDirectoryInExplorer(_previewCache.ThumbnailDirectory);
        }
        ImGui.SameLine(0f, 8f);
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("清理无效孤立缩略图##CleanOrphanThumbs", new Vector2(0f, 28f)))
            {
                var (deleted, prunedMeta, freed) = _previewCache.CleanupOrphanThumbnails();
                RefreshDiskStatsNow();
                _diskCacheNotice = deleted == 0 && prunedMeta == 0
                    ? "未发现无效或孤立缩略图，缓存已很干净"
                    : $"已清理 {deleted} 个孤立文件（释放 {FormatBytes(freed)}）与 {prunedMeta} 条断链记录";
            }
        }
        ImGui.SameLine(0f, 8f);
        using (UiTheme.PushButton(ButtonKind.Chip))
        {
            if (ImGui.Button("刷新统计##RefreshDiskStats", new Vector2(0f, 28f)))
            {
                RefreshDiskStatsNow();
                _diskCacheNotice = $"已刷新：{_diskCacheFileCount} 个文件，共 {FormatBytes(_diskCacheTotalBytes)}";
            }
        }
        if (!string.IsNullOrEmpty(_diskCacheNotice))
            ImGui.TextColored(UiTheme.Emerald, "✓ " + _diskCacheNotice);

        ImGui.Dummy(new Vector2(0f, 8f));
        DrawSectionTitle("下载目录收件箱监控");
        bool enableInbox = _config.EnableInboxWatcher;
        if (ImGui.Checkbox("启用下载目录监控##EnableInboxWatcher", ref enableInbox))
        {
            _config.EnableInboxWatcher = enableInbox;
            _saveConfig();
            _inbox.RestartWatchers();
        }

        bool autoSingle = _config.AutoImportSinglePmp;
        if (ImGui.Checkbox("单 .pmp 文件自动直装（多文件压缩包仍进收件箱勾选）##AutoImportSingle", ref autoSingle))
        {
            _config.AutoImportSinglePmp = autoSingle;
            _saveConfig();
        }

        if (_config.InboxWatchPaths.Count == 0)
            ImGui.TextDisabled("尚未配置监控目录。");
        for (int i = 0; i < _config.InboxWatchPaths.Count; i++)
        {
            ImGui.PushID(i);
            try
            {
                string watchPath = _config.InboxWatchPaths[i];
                bool exists = !string.IsNullOrWhiteSpace(watchPath) && Directory.Exists(watchPath);
                const float openW = 54f;
                const float removeW = 54f;
                const float badgeW = 24f;
                float pathW = MathF.Max(100f, avail - openW - removeW - badgeW - spacing * 3f);

                ImGui.SetNextItemWidth(pathW);
                ImGui.BeginDisabled();
                try { ImGui.InputText("##WatchPath", ref watchPath, 512); }
                finally { ImGui.EndDisabled(); }

                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(exists ? UiTheme.Emerald : UiTheme.Coral, exists ? "✓" : "✕");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(exists ? "目录存在，正在监控" : "目录不存在或无法访问");

                ImGui.SameLine();
                ImGui.BeginDisabled(!exists);
                try
                {
                    using (UiTheme.PushButton(ButtonKind.Secondary))
                    {
                        if (ImGui.Button("打开##OpenWatch", new Vector2(openW, 0f)))
                            OpenDirectoryInExplorer(watchPath);
                    }
                }
                finally { ImGui.EndDisabled(); }

                ImGui.SameLine();
                using (UiTheme.PushButton(ButtonKind.Secondary))
                {
                    if (ImGui.Button("移除##RemoveWatch", new Vector2(removeW, 0f)))
                    {
                        _config.InboxWatchPaths.RemoveAt(i);
                        _saveConfig();
                        _inbox.RestartWatchers();
                        _inboxNotice = "已移除监控目录";
                        break;
                    }
                }
            }
            finally { ImGui.PopID(); }
        }

        const float addW = 78f;
        string trimmedNewWatch = _newWatchPath.Trim();
        bool newWatchExists = trimmedNewWatch.Length > 0 && Directory.Exists(trimmedNewWatch);
        ImGui.SetNextItemWidth(MathF.Max(120f, avail - addW - spacing));
        ImGui.InputTextWithHint("##NewWatchPath", "输入要监控的文件夹路径...", ref _newWatchPath, 512);
        ImGui.SameLine();
        using (UiTheme.PushButton(ButtonKind.Primary))
        {
            if (ImGui.Button("添加目录##AddWatchPath", new Vector2(addW, 0f)) && trimmedNewWatch.Length > 0)
            {
                if (!Directory.Exists(trimmedNewWatch))
                {
                    _inboxNotice = $"目录不存在：{trimmedNewWatch}";
                }
                else if (_config.InboxWatchPaths.Any(p => string.Equals(p, trimmedNewWatch, StringComparison.OrdinalIgnoreCase)))
                {
                    _inboxNotice = "该目录已在监控列表中";
                }
                else
                {
                    _config.InboxWatchPaths.Add(trimmedNewWatch);
                    _saveConfig();
                    _inbox.RestartWatchers();
                    _inboxNotice = $"已添加监控目录：{trimmedNewWatch}";
                    _newWatchPath = string.Empty;
                }
            }
        }
        if (trimmedNewWatch.Length > 0)
            ImGui.TextColored(newWatchExists ? UiTheme.Emerald : UiTheme.Coral, newWatchExists ? "✓ 目标目录存在" : "✕ 目标目录不存在");
        else if (!string.IsNullOrEmpty(_inboxNotice))
            ImGui.TextColored(UiTheme.TextMuted, _inboxNotice);

        ImGui.Dummy(new Vector2(0f, 8f));
        DrawSectionTitle("全功能自检与诊断日志");
        using (UiTheme.PushButton(ButtonKind.Amber))
        {
            if (ImGui.Button("运行全功能自检##RunSelfTest", new Vector2(0f, 32f)))
            {
                try
                {
                    _lastReport = _selfTest.RunAll();
                    _selfTestStatus = "自检已完成，报告已生成。";
                }
                catch (Exception ex)
                {
                    _lastReport = $"自检执行异常：{ex.Message}";
                    _selfTestStatus = "自检过程中出现异常，请查看报告。";
                }
                _openReportPopup = true;
            }
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("执行索引、Penumbra IPC、Glamourer 试穿/还原、截屏和冲突检测全链路自检（请勿同时操作角色）。");

        if (_onExportDiagnosticLog != null)
        {
            ImGui.SameLine(0f, 8f);
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("导出诊断日志##ExportDiagnosticLog", new Vector2(0f, 32f)))
                {
                    try
                    {
                        var path = _onExportDiagnosticLog();
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            _lastExportedLogPath = path;
                            try { Clipboard.SetText(path); } catch { }
                            _exportLogNotice = $"已导出：{Path.GetFileName(path)}（路径已复制）";
                        }
                        else
                        {
                            _exportLogNotice = "导出失败：未生成日志文件。";
                        }
                    }
                    catch (Exception ex)
                    {
                        _exportLogNotice = $"导出失败：{ex.Message}";
                    }
                }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("导出 Mixwell 配置摘要、联动插件 IPC 状态与 Dalamud 日志到 txt 文件，方便排查问题。");

            if (!string.IsNullOrEmpty(_lastExportedLogPath) && File.Exists(_lastExportedLogPath))
            {
                ImGui.SameLine(0f, 8f);
                using (UiTheme.PushButton(ButtonKind.Chip))
                {
                    if (ImGui.Button("打开位置##OpenExportedLogFolder", new Vector2(0f, 32f)))
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastExportedLogPath}\"") { UseShellExecute = true });
                        }
                        catch { }
                    }
                }
            }
        }

        if (_lastReport != null)
        {
            ImGui.SameLine(0f, 8f);
            using (UiTheme.PushButton(ButtonKind.Chip))
            {
                if (ImGui.Button("查看上次报告##OpenLastReport", new Vector2(0f, 32f)))
                    _openReportPopup = true;
            }
        }

        if (!string.IsNullOrEmpty(_exportLogNotice))
            ImGui.TextColored(UiTheme.Emerald, "✓ " + _exportLogNotice);
        if (!string.IsNullOrEmpty(_selfTestStatus))
            ImGui.TextColored(UiTheme.TextMuted, _selfTestStatus);
        else
            ImGui.TextDisabled("自检会真实执行试穿、截屏并自动还原角色外观，运行期间请勿手动切换装备。");
    }

    private int GetCachedBatchPendingCount()
    {
        if (_autoCapture == null) return 0;
        long dataRev = _indexService.DataRevision;
        long prevRev = _previewCache.Revision;
        if (_batchPendingDataRev != dataRev || _batchPendingPreviewRev != prevRev || _batchPendingScopeIdx != _batchScopeIdx)
        {
            var (label, scope) = BatchCaptureScopes[_batchScopeIdx];
            var mods = FilterModsForBatchScope(label);
            _batchPendingCount = _autoCapture.CountPendingBatch(mods, scope);
            _batchPendingDataRev = dataRev;
            _batchPendingPreviewRev = prevRev;
            _batchPendingScopeIdx = _batchScopeIdx;
        }
        return _batchPendingCount;
    }

    private void EnsureDiskStatsFresh()
    {
        if (_diskStatsFetchedUtc == DateTime.MinValue || (DateTime.UtcNow - _diskStatsFetchedUtc).TotalSeconds >= 15.0)
            RefreshDiskStatsNow();
    }

    private void RefreshDiskStatsNow()
    {
        (_diskCacheFileCount, _diskCacheTotalBytes) = _previewCache.GetDiskCacheStats();
        _diskStatsFetchedUtc = DateTime.UtcNow;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024.0) return $"{kb:F1} KB";
        double mb = kb / 1024.0;
        if (mb < 1024.0) return $"{mb:F2} MB";
        return $"{mb / 1024.0:F2} GB";
    }

    private static void OpenDirectoryInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void RefreshCollectionCache()
    {
        _collectionCacheUtc = DateTime.UtcNow;
        if (_modSource == null || !_modSource.IsAvailable)
        {
            _collectionCache = Array.Empty<(Guid, string)>();
            _currentCollectionId = Guid.Empty;
            _currentCollectionName = string.Empty;
            return;
        }
        try
        {
            _collectionCache = _modSource.GetCollections() ?? Array.Empty<(Guid, string)>();
            var current = _modSource.GetCurrentCollection();
            _currentCollectionId = current.HasValue ? current.Value.Id : Guid.Empty;
            _currentCollectionName = current.HasValue ? (current.Value.Name ?? string.Empty) : string.Empty;
        }
        catch
        {
            _collectionCache = Array.Empty<(Guid, string)>();
        }
    }

    private List<ModEntry> FilterModsForBatchScope(string category)
    {
        var all = _indexService.GetSnapshot() ?? Array.Empty<ModEntry>();
        var list = new List<ModEntry>();
        for (int i = 0; i < all.Count; i++)
        {
            var m = all[i];
            if (m == null || string.IsNullOrWhiteSpace(m.DirectoryName)) continue;
            if (m.Categories != null && m.Categories.Any(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase)))
                list.Add(m);
        }
        return list;
    }

    private void DrawSelfTestPopup()
    {
        if (!_openReportPopup)
            return;

        ImGui.OpenPopup("MixwellSelfTestReport");
        bool open = true;
        ImGui.SetNextWindowSize(new Vector2(640f, 430f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("MixwellSelfTestReport", ref open, ImGuiWindowFlags.NoSavedSettings))
        {
            try
            {
                ImGui.TextColored(UiTheme.Cyan, "Mixwell 全功能自检报告");
                ImGui.SameLine();
                ImGui.TextDisabled("同时已写入插件配置目录 selftest_report.txt");
                ImGui.Separator();

                ImGui.BeginChild("##SelfTestReportScroll", new Vector2(0f, 300f), true);
                try
                {
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextUnformatted(_lastReport ?? "尚未生成报告。");
                    ImGui.PopTextWrapPos();
                }
                finally { ImGui.EndChild(); }

                ImGui.Dummy(new Vector2(0f, 3f));
                const float closeW = 140f;
                float avail = ImGui.GetContentRegionAvail().X;
                if (avail > closeW)
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (avail - closeW));
                using (UiTheme.PushButton(ButtonKind.Primary))
                {
                    if (ImGui.Button("关闭报告##CloseSelfTestReport", new Vector2(closeW, 32f)))
                    {
                        _openReportPopup = false;
                        ImGui.CloseCurrentPopup();
                    }
                }

                if (!open)
                    _openReportPopup = false;
            }
            finally
            {
                ImGui.EndPopup();
            }
        }
        else if (!open)
        {
            _openReportPopup = false;
        }
    }

    private static void DrawSectionTitle(string title)
    {
        var dl = ImGui.GetWindowDrawList();
        Vector2 pos = ImGui.GetCursorScreenPos();
        float lineHeight = ImGui.GetTextLineHeight();
        dl.AddRectFilled(pos + new Vector2(0f, 2f), pos + new Vector2(3f, lineHeight - 1f), UiTheme.U32(UiTheme.Primary), 1.5f);
        dl.AddText(pos + new Vector2(10f, 0f), UiTheme.U32(UiTheme.Text), title);
        ImGui.Dummy(new Vector2(ImGui.GetContentRegionAvail().X, lineHeight + 2f));
    }
}
