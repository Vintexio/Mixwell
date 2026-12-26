using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;
using ModAtlas.Modules.DynamicPriority;
using ModAtlas.Services;

namespace ModAtlas.UI;

/// <summary>
/// Mixwell 统一设置窗口：收纳所有低频配置与维护功能（外观与偏好 / 换装与联动 / 自动提权 / 图库与维护），
/// 让主衣橱界面保持极致纯粹。
/// </summary>
public sealed class SettingsWindow : Window
{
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

    private readonly Configuration _config;
    private readonly ModIndexService _indexService;
    private readonly InboxWatcherService _inbox;
    private readonly PreviewCacheService _previewCache;
    private readonly SelfTestService _selfTest;
    private readonly Action _saveConfig;
    private readonly IModSourceAdapter? _modSource;
    private readonly AutoCaptureService? _autoCapture;
    private readonly PresetService? _presetService;
    private readonly DynamicPriorityModule? _dynamicPriorityModule;

    private IDisposable? _windowThemeScope;
    private int _requestedTab = -1;
    private string _newWatchPath = string.Empty;
    private string? _lastReport;
    private string _selfTestStatus = "自检会真实执行试穿、截屏并自动还原角色外观，请勿同时操作角色。";
    private bool _openReportPopup;
    private string _geometryResetNotice = string.Empty;
    private readonly Action? _onResetWindowGeometry;

    // Penumbra 集合缓存（仅在打开设置或点击刷新时拉取，绝不每帧 IPC）
    private IReadOnlyList<(Guid Id, string Name)> _collectionCache = Array.Empty<(Guid Id, string Name)>();
    private Guid _currentCollectionId = Guid.Empty;
    private string _currentCollectionName = string.Empty;
    private DateTime _collectionCacheUtc = DateTime.MinValue;
    private int _batchScopeIdx;
    private string _batchFeedback = string.Empty;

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
        Action? onResetWindowGeometry = null)
        : base("Mixwell · 设置###MixwellSettingsWindow")
    {
        _config = config;
        _indexService = indexService;
        _inbox = inbox;
        _previewCache = previewCache;
        _selfTest = selfTest;
        _saveConfig = saveConfig;
        _modSource = modSource;
        _autoCapture = autoCapture;
        _presetService = presetService;
        _dynamicPriorityModule = dynamicPriorityModule;
        _onResetWindowGeometry = onResetWindowGeometry;

        Size = new Vector2(660, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(520f, 440f),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    /// <summary>打开设置窗口并切到指定分页（0=外观与偏好，1=换装与联动，2=自动提权，3=图库与维护）。</summary>
    public void OpenToTab(int tabIndex)
    {
        _requestedTab = tabIndex;
        IsOpen = true;
    }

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
        float footerH = 48f;
        float bodyH = MathF.Max(180f, ImGui.GetContentRegionAvail().Y - footerH);

        if (ImGui.BeginTabBar("##MixwellSettingsTabs", ImGuiTabBarFlags.None))
        {
            ImGuiTabItemFlags f0 = _requestedTab == 0 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            if (ImGui.BeginTabItem("外观与偏好##SetTabLook", f0))
            {
                if (_requestedTab == 0) _requestedTab = -1;
                DrawScrollBody(bodyH - 28f, DrawLookTab);
                ImGui.EndTabItem();
            }

            ImGuiTabItemFlags f1 = _requestedTab == 1 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            if (ImGui.BeginTabItem("换装与联动##SetTabWardrobe", f1))
            {
                if (_requestedTab == 1) _requestedTab = -1;
                DrawScrollBody(bodyH - 28f, DrawWardrobeLinkTab);
                ImGui.EndTabItem();
            }

            if (_dynamicPriorityModule != null)
            {
                ImGuiTabItemFlags f2 = _requestedTab == 2 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                if (ImGui.BeginTabItem("自动提权##SetTabPdp", f2))
                {
                    if (_requestedTab == 2) _requestedTab = -1;
                    DrawScrollBody(bodyH - 28f, () => _dynamicPriorityModule.DrawTab());
                    ImGui.EndTabItem();
                }
            }

            ImGuiTabItemFlags f3 = _requestedTab == 3 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            if (ImGui.BeginTabItem("图库与维护##SetTabMaint", f3))
            {
                if (_requestedTab == 3) _requestedTab = -1;
                DrawScrollBody(bodyH - 28f, DrawMaintenanceTab);
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        ImGui.Separator();
        DrawFooterSelfTest();
        DrawSelfTestPopup();
    }

    private static void DrawScrollBody(float height, Action drawContent)
    {
        ImGui.BeginChild("##SettingsTabScroll", new Vector2(0f, MathF.Max(140f, height)), false);
        try
        {
            ImGui.Dummy(new Vector2(0f, 4f));
            drawContent();
            ImGui.Dummy(new Vector2(0f, 6f));
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    // ===================== Tab 1：外观与偏好 =====================
    private void DrawLookTab()
    {
        DrawSectionTitle("主题皮肤");
        for (int i = 0; i < UiTheme.ThemeCount; i++)
        {
            if (i > 0) ImGui.SameLine(0f, 8f);
            bool active = _config.ThemePreset == i;
            using (UiTheme.PushPillButton(active ? ButtonKind.Primary : ButtonKind.Secondary))
            {
                if (ImGui.Button(UiTheme.ThemeNames[i] + "##SetTheme" + i, new Vector2(118f, 30f)))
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
        float alpha = _config.WindowBgAlpha;
        ImGui.SetNextItemWidth(300f);
        if (ImGui.SliderFloat("主窗口背景透明度##SetAlpha", ref alpha, 0.45f, 1.0f, "%.2f"))
        {
            _config.WindowBgAlpha = Math.Clamp(alpha, 0.45f, 1.0f);
            _saveConfig();
        }

        float cardW = Math.Clamp(_config.WardrobeCardWidth, 120f, 360f);
        ImGui.SetNextItemWidth(300f);
        if (ImGui.SliderFloat("画报卡片基准宽度##SetCardWidth", ref cardW, 120f, 360f, "%.0f px"))
        {
            _config.WardrobeCardWidth = Math.Clamp(cardW, 120f, 360f);
            _saveConfig();
        }
        ImGui.TextDisabled("竖版与宽屏均会按此宽度自动计算列数（主界面画报上方也可随时拖动调节）。");

        ImGui.Dummy(new Vector2(0f, 8f));
        DrawSectionTitle("界面与窗口");
        using (UiTheme.PushPillButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("恢复默认窗口位置与大小##ResetMainWindowGeometry", new Vector2(280f, 30f)))
            {
                if (_onResetWindowGeometry != null)
                {
                    _onResetWindowGeometry();
                    _geometryResetNotice = "已恢复默认窗口位置与大小";
                }
            }
        }
        if (!string.IsNullOrEmpty(_geometryResetNotice))
        {
            ImGui.SameLine(0f, 10f);
            ImGui.TextColored(UiTheme.Emerald, _geometryResetNotice);
        }
        ImGui.TextDisabled("主窗口会回到竖版 440×820 并靠右停靠；之后手动拖动或缩放的位置、大小会自动记住。");
    }

    // ===================== Tab 2：换装与联动 =====================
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
            ImGui.TextDisabled("Penumbra 暂未连接。");
        }
        else
        {
            if (_collectionCacheUtc == DateTime.MinValue || (DateTime.UtcNow - _collectionCacheUtc).TotalSeconds >= 10.0)
                RefreshCollectionCache();

            string currentLabel = string.IsNullOrWhiteSpace(_currentCollectionName) ? "未选择" : _currentCollectionName;
            ImGui.SetNextItemWidth(300f);
            if (ImGui.BeginCombo("##SetPenumbraColl", currentLabel))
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
                        }
                    }
                    if (selected) ImGui.SetItemDefaultFocus();
                }
                ImGui.EndCombo();
            }
            ImGui.SameLine(0f, 8f);
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("刷新列表##SetCollRefresh", new Vector2(88f, 0f)))
                    RefreshCollectionCache();
            }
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

    // ===================== Tab 4：图库与维护 =====================
    private void DrawMaintenanceTab()
    {
        DrawSectionTitle("批量补拍封面");
        if (_autoCapture != null)
        {
            bool running = _autoCapture.IsRunning;
            ImGui.SetNextItemWidth(160f);
            if (ImGui.BeginCombo("分类##SetBatchScope", BatchCaptureScopes[_batchScopeIdx].Label))
            {
                for (int i = 0; i < BatchCaptureScopes.Length; i++)
                {
                    bool sel = i == _batchScopeIdx;
                    if (ImGui.Selectable(BatchCaptureScopes[i].Label + "##BatchScope_" + i, sel))
                        _batchScopeIdx = i;
                    if (sel) ImGui.SetItemDefaultFocus();
                }
                ImGui.EndCombo();
            }
            ImGui.SameLine(0f, 8f);
            using (UiTheme.PushButton(running ? ButtonKind.Danger : ButtonKind.Primary))
            {
                if (ImGui.Button(running ? "暂停连拍##SetBatchStop" : "开始连拍缺图 Mod##SetBatchStart", new Vector2(156f, 0f)))
                {
                    if (running)
                    {
                        _autoCapture.RequestPause();
                        _batchFeedback = "正在暂停连拍并还原外观…";
                    }
                    else
                    {
                        var (label, scope) = BatchCaptureScopes[_batchScopeIdx];
                        var mods = FilterModsForBatchScope(label);
                        int pending = _autoCapture.CountPendingBatch(mods, scope);
                        if (pending == 0)
                        {
                            _batchFeedback = $"「{label}」分类下没有需要补封面的 Mod。";
                        }
                        else
                        {
                            if (_presetService?.HasActiveOutfit == true) _presetService.ReleaseForModTryOn();
                            bool ok = _autoCapture.StartBatch(mods, out string fb, scope);
                            _batchFeedback = fb;
                            if (ok) IsOpen = false;
                        }
                    }
                }
            }
            if (!string.IsNullOrEmpty(_batchFeedback))
                ImGui.TextColored(UiTheme.TextMuted, _batchFeedback);
            else
                ImGui.TextDisabled("仅补拍所选分类下缺封面的 Mod，不覆盖已有全身封面；拍图期间主界面顶部会显示暂停入口。");
        }

        ImGui.Dummy(new Vector2(0f, 6f));
        DrawSectionTitle("存储与索引");
        ImGui.TextDisabled("Mod 库路径（未连接 Penumbra IPC 时的回退路径）");
        string modRoot = _config.ModRootPath;
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputText("##ModRootPath", ref modRoot, 512))
        {
            _config.ModRootPath = modRoot;
            _saveConfig();
        }
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("强制全量重建索引##RebuildIndex", new Vector2(180f, 28f)))
                _indexService.StartBackgroundScan(forceFullRescan: true);
        }

        ImGui.Dummy(new Vector2(0f, 6f));
        DrawSectionTitle("显存与缩略图缓存");
        int maxTex = _config.MaxCachedTextures;
        ImGui.SetNextItemWidth(260f);
        if (ImGui.SliderInt("LRU 显存纹理上限##MaxCachedTextures", ref maxTex, 16, 200))
        {
            _config.MaxCachedTextures = maxTex;
            _saveConfig();
        }
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("立即释放当前显存纹理缓存##ClearTextureCache", new Vector2(220f, 28f)))
                _previewCache.ClearMemoryCache();
        }

        ImGui.Dummy(new Vector2(0f, 6f));
        DrawSectionTitle("自动拍封面参数");
        int delay = _config.CaptureRedrawDelayMs;
        ImGui.SetNextItemWidth(260f);
        if (ImGui.SliderInt("重绘等待时间 (ms)##CaptureDelay", ref delay, 500, 4000))
        {
            _config.CaptureRedrawDelayMs = delay;
            _saveConfig();
        }

        float cropW = _config.CaptureCropWidthRatio;
        ImGui.SetNextItemWidth(260f);
        if (ImGui.SliderFloat("居中裁切宽度比例##CropWidth", ref cropW, 0.25f, 1.0f))
        {
            _config.CaptureCropWidthRatio = cropW;
            _saveConfig();
        }

        float cropH = _config.CaptureCropHeightRatio;
        ImGui.SetNextItemWidth(260f);
        if (ImGui.SliderFloat("居中裁切高度比例##CropHeight", ref cropH, 0.35f, 1.0f))
        {
            _config.CaptureCropHeightRatio = cropH;
            _saveConfig();
        }

        bool autoHideHud = _config.AutoHideGameHudOnCapture;
        if (ImGui.Checkbox("抓拍时自动隐藏游戏 HUD##AutoHideHudOnCapture", ref autoHideHud))
        {
            _config.AutoHideGameHudOnCapture = autoHideHud;
            _saveConfig();
        }

        string drawKey = _config.CaptureDrawWeaponKey ?? string.Empty;
        ImGui.SetNextItemWidth(120f);
        if (ImGui.InputText("武器连拍拔刀按键##CaptureDrawWeaponKey", ref drawKey, 16))
        {
            _config.CaptureDrawWeaponKey = drawKey.Trim();
            _saveConfig();
        }

        ImGui.Dummy(new Vector2(0f, 6f));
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
            string watchPath = _config.InboxWatchPaths[i];
            float removeW = 64f;
            float pathW = MathF.Max(100f, ImGui.GetContentRegionAvail().X - removeW - ImGui.GetStyle().ItemSpacing.X);
            ImGui.SetNextItemWidth(pathW);
            ImGui.BeginDisabled();
            ImGui.InputText("##WatchPath", ref watchPath, 512);
            ImGui.EndDisabled();
            ImGui.SameLine();
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                if (ImGui.Button("移除##RemoveWatch", new Vector2(removeW, 0f)))
                {
                    _config.InboxWatchPaths.RemoveAt(i);
                    _saveConfig();
                    _inbox.RestartWatchers();
                    ImGui.PopID();
                    break;
                }
            }
            ImGui.PopID();
        }

        float addW = 78f;
        ImGui.SetNextItemWidth(MathF.Max(100f, ImGui.GetContentRegionAvail().X - addW - ImGui.GetStyle().ItemSpacing.X));
        ImGui.InputTextWithHint("##NewWatchPath", "输入要监控的文件夹路径...", ref _newWatchPath, 512);
        ImGui.SameLine();
        using (UiTheme.PushButton(ButtonKind.Primary))
        {
            if (ImGui.Button("添加目录##AddWatchPath", new Vector2(addW, 0f)) && !string.IsNullOrWhiteSpace(_newWatchPath))
            {
                _config.InboxWatchPaths.Add(_newWatchPath.Trim());
                _newWatchPath = string.Empty;
                _saveConfig();
                _inbox.RestartWatchers();
            }
        }
    }

    private List<ModEntry> FilterModsForBatchScope(string category)
    {
        var all = _indexService.GetSnapshot() ?? Array.Empty<ModEntry>();
        var list = new List<ModEntry>();
        foreach (var m in all)
        {
            if (m == null || string.IsNullOrWhiteSpace(m.DirectoryName)) continue;
            if (m.Categories != null && m.Categories.Any(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase)))
                list.Add(m);
        }
        return list;
    }

    private void DrawFooterSelfTest()
    {
        float footerAvail = ImGui.GetContentRegionAvail().X;
        using (UiTheme.PushButton(ButtonKind.Amber))
        {
            if (ImGui.Button("运行全功能自检##RunSelfTest", new Vector2(156f, 28f)))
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
            ImGui.SetTooltip("执行索引、Penumbra IPC、Glamourer 试穿/还原、截屏和冲突检测全链路自检。");

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        var statusSize = ImGui.CalcTextSize(_selfTestStatus);
        if (statusSize.X > footerAvail - 180f)
            ImGui.TextColored(UiTheme.WithAlpha(UiTheme.Amber, 0.95f), "自检会真实试穿并自动还原");
        else
            ImGui.TextDisabled(_selfTestStatus);

        if (_lastReport != null)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            if (ImGui.SmallButton("查看上次报告##OpenLastReport"))
                _openReportPopup = true;
        }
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
            ImGui.TextColored(UiTheme.Cyan, "Mixwell 全功能自检报告");
            ImGui.SameLine();
            ImGui.TextDisabled("同时已写入插件配置目录 selftest_report.txt");
            ImGui.Separator();

            ImGui.BeginChild("##SelfTestReportScroll", new Vector2(0f, 300f), true);
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(_lastReport ?? "尚未生成报告。");
            ImGui.PopTextWrapPos();
            ImGui.EndChild();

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
            ImGui.EndPopup();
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
