using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using ModAtlas;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;
using ModAtlas.Modules.DynamicPriority;
using ModAtlas.Services;

namespace ModAtlas.UI;

public sealed partial class MainWindow : Window
{
    private const float LeftWidth = 190f;
    private const float CardPad = 6f;
    private const float CardGapX = 10f;
    private const float CardGapY = 10f;
    private const float StatusBarHeight = 26f;

    private static readonly string[] SortLabels = { "默认名称", "已启用优先", "冲突优先", "优先级从高到低" };
    private static readonly string[] QuickFilterLabels = { "全部", "已启用", "冲突", "缺封面", "新导入" };

    // 精简收录模式下左侧栏只展示的可穿戴分类（固定顺序：玩家最常点的部位排前面）。
    private static readonly string[] WearableCategoryOrder =
    {
        "套装", "上衣", "下装", "头部", "手部", "脚部", "发型", "饰品", "武器",
    };

    // 服装类标签：分类器会先写总标签「服装」，再写具体部位标签；旧缓存里没有独立的「上衣」主分类，
    // 所以左侧栏与「全部服装」页签按 mod.Categories 的包含关系判断，而不是只看第一个主分类。
    private static readonly HashSet<string> ClothingCategorySet = new(StringComparer.OrdinalIgnoreCase)
    {
        "服装", "套装", "上衣", "下装", "头部", "手部", "脚部",
    };

    private readonly Configuration _config;
    private readonly IModSourceAdapter _modSource;
    private readonly IAppearanceAdapter _appearance;
    private readonly ModIndexService _indexService;
    private readonly PreviewCacheService _previewCache;
    private readonly AutoCaptureService _autoCapture;
    private readonly InboxWatcherService _inbox;
    private readonly IReadOnlyList<IFeatureModule> _featureModules;
    private readonly Action _openInbox;
    private readonly Action _openSettings;
    private readonly Action _saveConfig;
    private readonly Action _scheduleSaveConfig;
    private readonly PresetService _presetService;
    private readonly DynamicPriorityModule? _dynamicPriorityModule;
    private readonly WardrobeSlotService _wardrobe;
    private readonly GearsetSwitcherService _gearsetSwitcher;
    private readonly IObjectTable _objectTable;
    private readonly SimpleHeelsAdapter? _simpleHeels;
    private readonly CustomizePlusAdapter? _customizePlus;

    /// <summary>主窗口主题作用域：PreDraw 中 Push，PostDraw 中成对 Dispose。</summary>
    private IDisposable? _windowThemeScope;

    // ---------- 主窗口位置/大小永久记忆 ----------
    private const float WindowGeometrySaveDelaySeconds = 0.6f;
    private const float WindowGeometryChangeEpsilon = 1f;
    private bool _windowGeometryInitialized;
    private bool _windowGeometryResetRequested;
    private bool _windowGeometrySavePending;
    private DateTime _windowGeometrySaveDueUtc;
    private Vector2 _windowGeometryLastPos;
    private Vector2 _windowGeometryLastSize;
    private readonly ITargetManager _targetManager;
    private readonly string _brandIconPath;

    private bool _proDiagnosticView;
    private string _selectedModDir = "";
    private string _proCtxModDir = "";
    private string _inspectorModDir = "";
    private int _activePreviewIdx;
    private string _searchQuery = "";
    private string _selectedCategory = "";
    private int _quickFilterMode;
    private int _sortMode;
    private string? _selectedCustomTag;
    private string _lightboxImagePath = "";
    private string _toastMessage = "";
    private bool _toastIsWarning;
    private bool _showLeftSidebar = true;
    private bool _showRightInspector = true;
    private readonly Dictionary<string, string> _tagInputs = new(StringComparer.OrdinalIgnoreCase);

    // 专业模式每帧渲染缓存（仅在 DataRevision / 预览版本号 / 筛选条件变化时重算）
    private string _proFilterCacheKey = string.Empty;
    private IReadOnlyList<ModEntry> _proFilteredCache = Array.Empty<ModEntry>();
    private long _proFilteredCacheVersion;
    private long _proQuickCountsDataRev = -1;
    private long _proQuickCountsPreviewRev = -1;
    private int _proQuickCountsNewImportCount = -1;
    private readonly int[] _proQuickCounts = new int[5];
    private long _proSidebarCacheRev = -1;
    private bool _proSidebarCacheOnlyWearable;
    private List<(string Category, int Count)> _proSidebarCategoryGroups = new();
    private List<(string Tag, int Count)> _proSidebarTagGroups = new();

    public MainWindow(
        Configuration config,
        IModSourceAdapter modSource,
        IAppearanceAdapter appearance,
        ModIndexService indexService,
        PreviewCacheService previewCache,
        AutoCaptureService autoCapture,
        InboxWatcherService inbox,
        SelfTestService selfTest,
        IEnumerable<IFeatureModule> featureModules,
        Action openInbox,
        Action openSettings,
        Action saveConfig,
        PresetService presetService,
        WardrobeSlotService wardrobe,
        GearsetSwitcherService gearsetSwitcher,
        IObjectTable objectTable,
        ITargetManager targetManager,
        IPluginLog log,
        SimpleHeelsAdapter? simpleHeels = null,
        CustomizePlusAdapter? customizePlus = null,
        string? pluginDir = null,
        Action? scheduleSaveConfig = null)
        : base("Mixwell###MixwellMainWindow")
    {
        _ = selfTest;
        _ = log;
        _config = config;
        var baseDir = !string.IsNullOrWhiteSpace(pluginDir)
            ? pluginDir
            : (Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty);
        var imgIcon = Path.Combine(baseDir, "images", "icon.png");
        var rootIcon = Path.Combine(baseDir, "icon.png");
        _brandIconPath = File.Exists(imgIcon) ? imgIcon : (File.Exists(rootIcon) ? rootIcon : imgIcon);
        // 竖版侧边衣橱 440×820；宽屏大墙 1080×740（首次使用按配置决定初始尺寸）。
        Size = _config.WardrobeCompactSidebar ? new Vector2(440f, 820f) : new Vector2(1080f, 740f);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(420f, 340f),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        _modSource = modSource;
        _appearance = appearance;
        _indexService = indexService;
        _previewCache = previewCache;
        _autoCapture = autoCapture;
        _inbox = inbox;
        _featureModules = featureModules.OrderBy(m => m.Order).ToList();
        _dynamicPriorityModule = _featureModules.OfType<DynamicPriorityModule>().FirstOrDefault();
        _openInbox = openInbox;
        _openSettings = openSettings;
        _saveConfig = saveConfig;
        _scheduleSaveConfig = scheduleSaveConfig ?? saveConfig;
        _presetService = presetService;
        _objectTable = objectTable;
        _targetManager = targetManager;
        _simpleHeels = simpleHeels;
        _customizePlus = customizePlus;
        // 直接复用 Plugin 创建的同一个 WardrobeSlotService 单例：绝不在窗口里再 new 第二个实例（否则 450ms 延迟补穿、
        // 自动提权让路、卸载释放临时层等状态会分裂成两套）。
        _wardrobe = wardrobe;
        _gearsetSwitcher = gearsetSwitcher;
    }

    /// <summary>
    /// 在 ImGui.Begin() 之前压入主窗口主题（窗口背景透明度、标题栏、1px 细边、圆角），
    /// 确保时尚主题外框真正作用于窗口本身；作用域在 PostDraw 中成对 Dispose。
    /// </summary>
    public override void PreDraw()
    {
        base.PreDraw();
        _windowThemeScope?.Dispose();
        _windowThemeScope = UiTheme.Push(_config.ThemePreset, _config.WindowBgAlpha);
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

    // 拍照进入等待重绘/抓帧阶段（或手动抓拍隐藏 UI 期间）自动隐藏界面，避免 UI 与右键菜单被截进封面。
    public override bool DrawConditions()
    {
        bool canDraw = !_manualCapturePending && !_autoCapture.HideUiForCapture && !_presetService.HideUiForCapture;
        if (!canDraw)
        {
            // 隐藏界面时不再有 Draw 末尾的采样机会：把已经采到的最后一次位置/大小立即落盘，防止丢失手动调整。
            FlushPendingWindowGeometry();
        }
        return canDraw;
    }

    /// <summary>
    /// 关闭主窗口：立即落盘尚未到防抖时间的几何变更，并清掉一次性初始化标记，
    /// 这样本次会话里再次打开窗口时也会按已保存的位置/大小恢复，而不是回原位。
    /// </summary>
    public override void OnClose()
    {
        FlushPendingWindowGeometry();
        _windowGeometryInitialized = false;
        base.OnClose();
    }

    /// <summary>供外部调用：打开统一设置窗口（自动提权已迁入设置窗口的「自动提权」分页）。</summary>
    public void OpenDynamicPriority()
    {
        _openSettings();
    }

    /// <summary>供设置窗口调用：切回衣橱并启动 7 步新手引导。</summary>
    public void OpenGuideTourFromSettings()
    {
        _proDiagnosticView = false;
        if (!_guideTourActive)
            ToggleGuideTour();
    }

    public override void Draw()
    {
        // 首次绘制（或重开后的首次绘制）：只做一次位置/大小恢复或默认靠右停靠，此后切分类/切模式绝不再挪窗。
        InitializeWindowGeometryOnce();
        // 主窗口外框主题已在 PreDraw()/PostDraw() 成对压入/弹出。
        if (_proDiagnosticView)
        {
            DrawProDiagnosticBanner();
            DrawLibraryTab();
        }
        else
        {
            DrawWardrobe();
        }
        DrawWorkspaceModals();
        DrawToastIfDue();
        // 必须在主窗口上下文内、所有子窗口/弹窗成对关闭之后采样：记录用户手动拖拽与缩放的最终几何并启动防抖保存。
        CaptureWindowGeometryForAutoSave();
    }

    private void DrawProDiagnosticBanner()
    {
        using (UiTheme.PushPillButton(ButtonKind.Primary))
        {
            if (ImGui.Button("← 返回时尚衣橱##BackToWardrobe", new Vector2(0f, 26f)))
                _proDiagnosticView = false;
        }
        ImGui.SameLine(0f, 10f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.Primary, "高级排查视图");
        ImGui.SameLine(0f, 6f);
        ImGui.TextDisabled("· 查看原始优先级、同路径冲突详情与自定义标签");
        ImGui.Separator();
    }

    /// <summary>获取当前主视口的工作区（排除任务栏）；视口尚不可用时回退到 IO.DisplaySize。</summary>
    private static bool TryGetWindowWorkArea(out Vector2 workPos, out Vector2 workSize)
    {
        try
        {
            var vp = ImGui.GetMainViewport();
            workPos = vp.WorkPos;
            workSize = vp.WorkSize;
        }
        catch
        {
            workPos = Vector2.Zero;
            workSize = ImGui.GetIO().DisplaySize;
        }
        return workSize.X >= 64f && workSize.Y >= 64f
            && float.IsFinite(workPos.X) && float.IsFinite(workPos.Y)
            && float.IsFinite(workSize.X) && float.IsFinite(workSize.Y);
    }

    /// <summary>
    /// 一次性几何初始化：有合法的已保存位置/大小时按当前视口工作区夹紧后恢复（只在这里 SetWindowPos/SetWindowSize 一次）；
    /// 否则（真正首次启动，或刚点过「恢复默认」）按默认靠右停靠的竖版 440×820 应用并记下初始值。
    /// </summary>
    private void InitializeWindowGeometryOnce()
    {
        if (_windowGeometryInitialized) return;

        bool hasSavedGeometry = !_windowGeometryResetRequested
            && _config.MainWindowWidth >= 320f && _config.MainWindowHeight >= 300f
            && _config.MainWindowPosX >= 0f && _config.MainWindowPosY >= 0f;
        if (hasSavedGeometry)
        {
            // 视口暂时还不可用时不要用默认值覆盖已保存的位置，下一帧重试恢复。
            if (!TryGetWindowWorkArea(out var workPos, out var workSize)) return;
            _windowGeometryInitialized = true;
            // 主窗口 SizeConstraints 的最小尺寸为 420×340；按实际生效的最小值夹紧，保证恢复后的窗口完整落在工作区内。
            const float minW = 420f, minH = 340f;
            float maxW = MathF.Max(minW, workSize.X);
            float maxH = MathF.Max(minH, workSize.Y);
            float w = Math.Clamp(_config.MainWindowWidth, minW, maxW);
            float h = Math.Clamp(_config.MainWindowHeight, minH, maxH);
            float minX = workPos.X;
            float minY = workPos.Y;
            float maxX = workPos.X + MathF.Max(0f, workSize.X - w);
            float maxY = workPos.Y + MathF.Max(0f, workSize.Y - h);
            float x = Math.Clamp(_config.MainWindowPosX, minX, MathF.Max(minX, maxX));
            float y = Math.Clamp(_config.MainWindowPosY, minY, MathF.Max(minY, maxY));
            ImGui.SetWindowPos(new Vector2(x, y));
            ImGui.SetWindowSize(new Vector2(w, h));
            _wardrobeLastSidebarState = _config.WardrobeCompactSidebar ? 1 : 0;
            return;
        }

        // 真正首次启动 / 刚恢复默认：默认靠右停靠，并把实际初始值记进配置（之后交给防抖保存持续跟踪手动调整）。
        // 视口暂时不可用时 ApplyWardrobeWindowGeometry 返回 false：保持“未初始化”，下一帧重试默认停靠。
        if (ApplyWardrobeWindowGeometry(_config.WardrobeCompactSidebar, reposition: true, out var defaultPos, out var defaultSize))
        {
            _windowGeometryInitialized = true;
            _windowGeometryResetRequested = false;
            _wardrobeLastSidebarState = _config.WardrobeCompactSidebar ? 1 : 0;
            _config.MainWindowPosX = defaultPos.X;
            _config.MainWindowPosY = defaultPos.Y;
            _config.MainWindowWidth = defaultSize.X;
            _config.MainWindowHeight = defaultSize.Y;
            _saveConfig();
            _windowGeometryLastPos = defaultPos;
            _windowGeometryLastSize = defaultSize;
            _windowGeometrySavePending = false;
        }
    }

    /// <summary>
    /// 恢复默认窗口位置与大小：配置回写为 -1 并保存，竖版模式复位为 true；
    /// 主窗口已打开时在下一帧主窗口绘制中立即靠右停靠 440×820，未打开则等下次打开时应用；几何操作始终在主窗口自己的 ImGui 上下文中执行。
    /// </summary>
    public void ResetWindowGeometryToDefault()
    {
        _config.MainWindowPosX = -1f;
        _config.MainWindowPosY = -1f;
        _config.MainWindowWidth = -1f;
        _config.MainWindowHeight = -1f;
        _config.WardrobeCompactSidebar = true;
        _saveConfig();

        _windowGeometrySavePending = false;
        // 设置窗口绘制期间当前 ImGui 上下文是设置窗，绝不能在这里直接 SetWindowPos/SetWindowSize；
        // 只登记一次性的默认停靠请求，下一次主窗口 Draw 在自己的上下文里立即应用（用户感知为即点即生效）。
        _wardrobeLastSidebarState = 1;
        _windowGeometryInitialized = false;
        _windowGeometryResetRequested = true;
        SetToast("已恢复默认窗口位置与大小");
    }

    /// <summary>在主窗口 Draw() 末尾读取实际几何；只有与配置相差超过 1px 才进入待保存，并在停止变化约 0.6s 后落盘。</summary>
    private void CaptureWindowGeometryForAutoSave()
    {
        if (!_windowGeometryInitialized) return;
        Vector2 pos = ImGui.GetWindowPos();
        Vector2 size = ImGui.GetWindowSize();
        if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(size.X) || !float.IsFinite(size.Y)) return;
        if (size.X < 1f || size.Y < 1f) return;

        bool changed = MathF.Abs(pos.X - _config.MainWindowPosX) > WindowGeometryChangeEpsilon
            || MathF.Abs(pos.Y - _config.MainWindowPosY) > WindowGeometryChangeEpsilon
            || MathF.Abs(size.X - _config.MainWindowWidth) > WindowGeometryChangeEpsilon
            || MathF.Abs(size.Y - _config.MainWindowHeight) > WindowGeometryChangeEpsilon;
        if (!changed)
        {
            _windowGeometrySavePending = false;
            _windowGeometryLastPos = pos;
            _windowGeometryLastSize = size;
            return;
        }

        // 防抖：拖拽/缩放过程中几何每帧都在变，截止时间随之顺延；停手 0.6s 后才真正写配置。
        bool geometryMovedSinceLastSample = !_windowGeometrySavePending
            || MathF.Abs(pos.X - _windowGeometryLastPos.X) > 0.01f
            || MathF.Abs(pos.Y - _windowGeometryLastPos.Y) > 0.01f
            || MathF.Abs(size.X - _windowGeometryLastSize.X) > 0.01f
            || MathF.Abs(size.Y - _windowGeometryLastSize.Y) > 0.01f;
        _windowGeometryLastPos = pos;
        _windowGeometryLastSize = size;
        if (geometryMovedSinceLastSample)
        {
            _windowGeometrySavePending = true;
            _windowGeometrySaveDueUtc = DateTime.UtcNow.AddSeconds(WindowGeometrySaveDelaySeconds);
        }
    }

    /// <summary>若防抖计时已到则立即落盘；由 TickWardrobe 每帧调用，窗口被隐藏期间也不会丢失待保存的几何。</summary>
    private void FlushPendingWindowGeometryIfDue()
    {
        if (_windowGeometrySavePending && DateTime.UtcNow >= _windowGeometrySaveDueUtc)
            FlushPendingWindowGeometry();
    }

    /// <summary>把最近一次采样到的位置/大小写入配置并落盘（关闭/隐藏时也会调用）。</summary>
    private void FlushPendingWindowGeometry()
    {
        if (!_windowGeometrySavePending) return;
        _windowGeometrySavePending = false;
        Vector2 pos = _windowGeometryLastPos;
        Vector2 size = _windowGeometryLastSize;
        if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(size.X) || !float.IsFinite(size.Y)) return;
        if (size.X < 1f || size.Y < 1f) return;
        _config.MainWindowPosX = pos.X;
        _config.MainWindowPosY = pos.Y;
        _config.MainWindowWidth = size.X;
        _config.MainWindowHeight = size.Y;
        _saveConfig();
    }

    /// <summary>
    /// 插件卸载 / 重载时由 Plugin.Dispose 调用：窗口不再绘制后防抖计时不会再被推进，
    /// 这里把尚未到点的几何变更立即写盘，避免退出游戏或重载插件丢掉最后的手动拖拽/缩放。
    /// </summary>
    public void FlushWindowGeometryOnUnload()
    {
        FlushPendingWindowGeometry();
    }

    // ---------------------------------------------------------------------
    // 图库总布局：顶部双行工具栏 + 左/中/右三栏 + 底部状态栏
    // ---------------------------------------------------------------------
    private void DrawLibraryTab()
    {
        var allMods = _indexService.GetSnapshot();
        var filtered = ApplyFilters(allMods);

        DrawTopToolbar(allMods, filtered);
        if (_autoCapture.IsRunning)
            DrawCaptureProgressBar();

        float avail = ImGui.GetContentRegionAvail().X;
        float contentHeight = MathF.Max(160f, ImGui.GetContentRegionAvail().Y - StatusBarHeight - 6f);
        float gapX = ImGui.GetStyle().ItemSpacing.X;

        // 响应式三栏宽度：窄窗口时自动按比例收缩，绝不把右栏挤出窗口外
        bool showLeft = _showLeftSidebar && avail >= 520f;
        bool showRight = _showRightInspector && avail >= 620f;
        int visiblePanes = 1 + (showLeft ? 1 : 0) + (showRight ? 1 : 0);
        float totalGap = gapX * (visiblePanes - 1);

        float leftWidth = showLeft ? Math.Clamp(avail * 0.17f, 136f, LeftWidth) : 0f;
        float rightWidth = showRight ? Math.Clamp(avail * 0.30f, 250f, 400f) : 0f;
        float centerWidth = avail - leftWidth - rightWidth - totalGap;
        if (centerWidth < 190f && showRight)
        {
            float deficit = 190f - centerWidth;
            rightWidth = MathF.Max(210f, rightWidth - deficit);
            centerWidth = MathF.Max(150f, avail - leftWidth - rightWidth - totalGap);
        }

        if (showLeft)
        {
            ImGui.BeginChild("MixwellLeft", new Vector2(leftWidth, contentHeight), true);
            try { DrawLeftSidebar(allMods); }
            finally { ImGui.EndChild(); }
            ImGui.SameLine();
        }

        ImGui.BeginChild("MixwellCenter", new Vector2(showRight ? centerWidth : 0f, contentHeight), true);
        try { DrawCenterGrid(filtered); }
        finally { ImGui.EndChild(); }

        if (showRight)
        {
            ImGui.SameLine();
            ImGui.BeginChild("MixwellRight", new Vector2(0f, contentHeight), true);
            try { DrawRightInspector(ResolveSelected(filtered)); }
            finally { ImGui.EndChild(); }
        }

        DrawStatusBar(allMods);
    }

    private ModEntry? ResolveSelected(IReadOnlyList<ModEntry> filtered)
    {
        if (string.IsNullOrEmpty(_selectedModDir))
            return filtered.FirstOrDefault();

        return filtered.FirstOrDefault(m => m.DirectoryName.Equals(_selectedModDir, StringComparison.OrdinalIgnoreCase))
            ?? _indexService.FindByDir(_selectedModDir);
    }

    private IReadOnlyList<ModEntry> ApplyFilters(IReadOnlyList<ModEntry> allMods)
    {
        long dataRev = _indexService.DataRevision;
        long previewRev = _quickFilterMode == 3 ? _previewCache.Revision : 0;
        string key = $"{dataRev}|{previewRev}|{_config.OnlyGlamourerWearableMods}|{_selectedCategory}|{_selectedCustomTag}|{_quickFilterMode}|{_sortMode}|{_searchQuery}|{_config.NewImportedMods.Count}";
        if (string.Equals(_proFilterCacheKey, key, StringComparison.Ordinal))
            return _proFilteredCache;

        IEnumerable<ModEntry> query = allMods;

        if (!string.IsNullOrEmpty(_selectedCategory))
        {
            if (_config.OnlyGlamourerWearableMods)
            {
                // 精简模式：按可穿戴分类的包含关系筛选（一套多件会同时出现在上衣/下装/套装等部位里）。
                string selectedCategory = _selectedCategory;
                query = query.Where(m => HasCategory(m, selectedCategory));
            }
            else
            {
                query = query.Where(m => GetPrimaryCategory(m).Equals(_selectedCategory, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (!string.IsNullOrEmpty(_selectedCustomTag))
        {
            query = query.Where(m => GetCustomTags(m.DirectoryName).Any(t => t.Equals(_selectedCustomTag, StringComparison.OrdinalIgnoreCase)));
        }

        query = _quickFilterMode switch
        {
            1 => query.Where(m => m.IsEnabled),
            2 => query.Where(m => m.ConflictingModDirs.Count > 0),
            3 => query.Where(m => !_previewCache.HasAnyPreview(m.DirectoryName)),
            4 => query.Where(m => _config.NewImportedMods.Contains(m.DirectoryName)),
            _ => query,
        };

        string search = _searchQuery.Trim();
        if (search.Length > 0)
            query = query.Where(m => MatchesSearch(m, search));

        _proFilteredCache = _sortMode switch
        {
            1 => query.OrderByDescending(m => m.IsEnabled)
                .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            2 => query.OrderByDescending(m => m.ConflictingModDirs.Count > 0)
                .ThenByDescending(m => m.IsShadowedByConflict)
                .ThenByDescending(m => m.ConflictingModDirs.Count)
                .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            3 => query.OrderByDescending(m => m.Priority)
                .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => query.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
        };
        _proFilterCacheKey = key;
        _proFilteredCacheVersion++;
        return _proFilteredCache;
    }

    private bool MatchesSearch(ModEntry mod, string search)
    {
        // 空格分词后逐词 AND：如「JK 上衣」必须同时命中 JK 与上衣（可命中不同字段）。
        var tokens = (search ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return true;
        foreach (var token in tokens)
        {
            if (!(Contains(mod.DisplayName, token)
                || Contains(mod.DirectoryName, token)
                || Contains(mod.Author, token)
                || mod.VanillaItems.Any(item => Contains(item.Name, token) || Contains(item.SlotName, token))
                || (mod.Categories != null && mod.Categories.Any(c => Contains(c, token)))
                || (mod.Slots != null && mod.Slots.Any(slot => Contains(slot, token)))
                || GetCustomTags(mod.DirectoryName).Any(tag => Contains(tag, token))))
                return false;
        }
        return true;
    }

    private static bool Contains(string? source, string search)
        => !string.IsNullOrEmpty(source) && source.Contains(search, StringComparison.OrdinalIgnoreCase);

    private static string GetPrimaryCategory(ModEntry mod)
    {
        string? category = mod.Categories.FirstOrDefault();
        return string.IsNullOrWhiteSpace(category) ? "未分类" : category;
    }

    private static bool HasCategory(ModEntry mod, string category)
        => mod.Categories != null && mod.Categories.Any(c => c.Equals(category, StringComparison.OrdinalIgnoreCase));

    private IEnumerable<string> GetCustomTags(string directoryName)
        => _config.CustomTags.TryGetValue(directoryName, out var tags) ? tags : Enumerable.Empty<string>();

    // ---------------------------------------------------------------------
    // 顶部导航：第一行主操作栏 + 第二行筛选/排序/封面大小
    // ---------------------------------------------------------------------
    private void DrawTopToolbar(IReadOnlyList<ModEntry> allMods, IReadOnlyList<ModEntry> filtered)
    {
        _ = filtered;
        float avail = ImGui.GetContentRegionAvail().X;
        float gap = ImGui.GetStyle().ItemSpacing.X;

        string inboxLabel = $"收件箱 ({_inbox.PendingCount})";
        const string refreshLabel = "刷新";
        const string settingsLabel = "设置";

        float toggleW = 46f;
        float inboxW = MeasureButton(inboxLabel, 68f);
        float refreshW = MeasureButton(refreshLabel, 50f);
        float settingsW = MeasureButton(settingsLabel, 50f);
        float togglesBlockW = toggleW * 2f + gap * 2f;
        float buttonsW = inboxW + refreshW + settingsW + gap * 2f;
        bool compactTop = avail < togglesBlockW + buttonsW + 170f;
        float searchW = compactTop
            ? MathF.Max(140f, avail - togglesBlockW)
            : MathF.Max(160f, avail - togglesBlockW - buttonsW - gap);

        // ---- 第一行：侧栏折叠开关 + 搜索框 (+ 宽屏时右侧功能按钮) ----
        using (UiTheme.PushButton(_showLeftSidebar ? ButtonKind.ChipActive : ButtonKind.Secondary))
        {
            if (ImGui.Button("分类##ToggleLeft", new Vector2(toggleW, 28f)))
                _showLeftSidebar = !_showLeftSidebar;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(_showLeftSidebar ? "折叠左侧分类栏（省出空间看角色）" : "展开左侧分类栏");
        }
        ImGui.SameLine();
        using (UiTheme.PushButton(_showRightInspector ? ButtonKind.ChipActive : ButtonKind.Secondary))
        {
            if (ImGui.Button("详情##ToggleRight", new Vector2(toggleW, 28f)))
                _showRightInspector = !_showRightInspector;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(_showRightInspector ? "折叠右侧详情栏（只看精简图库）" : "展开右侧详情栏");
        }
        ImGui.SameLine();

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10f, 6f));
        ImGui.SetNextItemWidth(searchW);
        ImGui.InputTextWithHint("##MixwellSearch", "搜索 Mod 名 / 国服原装中文名 / 作者 / 标签...", ref _searchQuery, 256);
        ImGui.PopStyleVar();

        Vector2 searchMin = ImGui.GetItemRectMin();
        Vector2 searchMax = ImGui.GetItemRectMax();
        if (_searchQuery.Length > 0)
        {
            var dl = ImGui.GetWindowDrawList();
            const float clearSize = 22f;
            Vector2 clearMin = new(searchMax.X - clearSize - 6f, searchMin.Y + (searchMax.Y - searchMin.Y - clearSize) * 0.5f);
            Vector2 clearMax = clearMin + new Vector2(clearSize, clearSize);
            bool clearHover = ImGui.IsMouseHoveringRect(clearMin, clearMax);
            if (clearHover)
                dl.AddRectFilled(clearMin, clearMax, UiTheme.U32(UiTheme.SecondaryHover), 6f);
            Vector2 xs = ImGui.CalcTextSize("×");
            dl.AddText(clearMin + new Vector2((clearSize - xs.X) * 0.5f, (clearSize - xs.Y) * 0.5f),
                UiTheme.U32(clearHover ? UiTheme.Text : UiTheme.TextMuted), "×");
            if (clearHover && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                _searchQuery = "";
        }

        // 收件箱（专业排查视图精简掉重复的「批量拍封面」，拍图统一在衣橱或设置页操作）
        if (!compactTop)
            ImGui.SameLine();
        using (UiTheme.PushButton(_inbox.PendingCount > 0 ? ButtonKind.Amber : ButtonKind.Secondary))
        {
            if (ImGui.Button($"{inboxLabel}##TopInbox", new Vector2(inboxW, 28f)))
                _openInbox();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"打开下载目录收件箱（待处理 {_inbox.PendingCount} 项）。");
        }

        // 刷新
        ImGui.SameLine();
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            ImGui.BeginDisabled(_indexService.IsScanning);
            bool refresh = ImGui.Button($"{refreshLabel}##TopRefresh", new Vector2(refreshW, 28f));
            ImGui.EndDisabled();
            if (refresh)
            {
                _indexService.StartBackgroundScan(forceFullRescan: false);
                SetToast("已启动后台增量刷新。");
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(_indexService.IsScanning
                    ? $"正在扫描：{_indexService.ScannedCount}/{_indexService.TotalToScan}"
                    : "后台增量刷新 Mod 索引（不阻塞游戏）。");
            }
        }

        // 设置
        ImGui.SameLine();
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button($"{settingsLabel}##TopSettings", new Vector2(settingsW, 28f)))
                _openSettings();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("打开 Mixwell 设置。");
        }

        ImGui.Dummy(new Vector2(0f, 1f));

        // ---- 第二行：快捷筛选胶囊 + 排序 + 封面大小滑条 ----
        float rowStartX = ImGui.GetCursorPosX();
        float rowStartY = ImGui.GetCursorPosY();

        long curDataRev = _indexService.DataRevision;
        long curPrevRev = _previewCache.Revision;
        int curNewCount = _config.NewImportedMods.Count;
        if (_proQuickCountsDataRev != curDataRev || _proQuickCountsPreviewRev != curPrevRev || _proQuickCountsNewImportCount != curNewCount)
        {
            int enabledCnt = 0, conflictCnt = 0, missingPrevCnt = 0, newImpCnt = 0;
            for (int i = 0; i < allMods.Count; i++)
            {
                var m = allMods[i];
                if (m.IsEnabled) enabledCnt++;
                if (m.ConflictingModDirs.Count > 0) conflictCnt++;
                if (!_previewCache.HasAnyPreview(m.DirectoryName)) missingPrevCnt++;
                if (_config.NewImportedMods.Contains(m.DirectoryName)) newImpCnt++;
            }
            _proQuickCounts[0] = allMods.Count;
            _proQuickCounts[1] = enabledCnt;
            _proQuickCounts[2] = conflictCnt;
            _proQuickCounts[3] = missingPrevCnt;
            _proQuickCounts[4] = newImpCnt;
            _proQuickCountsDataRev = curDataRev;
            _proQuickCountsPreviewRev = curPrevRev;
            _proQuickCountsNewImportCount = curNewCount;
        }
        int[] quickCounts = _proQuickCounts;

        for (int i = 0; i < QuickFilterLabels.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();

            string label = QuickFilterLabels[i];
            bool active = _quickFilterMode == i;
            float pillW = ImGui.CalcTextSize(label).X + 26f;
            using (UiTheme.PushPillButton(active ? ButtonKind.ChipActive : ButtonKind.Chip))
            {
                if (ImGui.Button($"{label}##QuickFilter_{i}", new Vector2(pillW, 28f)))
                    _quickFilterMode = i;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{label}：{quickCounts[i]} 个 Mod");
            }
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("排序");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(136f);
        ImGui.Combo("##SortMode", ref _sortMode, SortLabels.AsSpan());
        float afterLeftY = ImGui.GetCursorPosY();

        const float sliderW = 136f;
        float labelW = ImGui.CalcTextSize("封面大小").X;
        float rightBlockW = labelW + gap + sliderW;
        float rightX = rowStartX + MathF.Max(0f, avail - rightBlockW);

        if (rightX > ImGui.GetCursorPosX() + 16f)
        {
            ImGui.SetCursorPos(new Vector2(rightX, rowStartY));
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("封面大小");
            ImGui.SameLine();
            DrawCardSizeSlider(sliderW);
            ImGui.SetCursorPos(new Vector2(rowStartX, afterLeftY));
        }
        else
        {
            ImGui.SetCursorPos(new Vector2(rowStartX, afterLeftY));
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("封面大小");
            ImGui.SameLine();
            DrawCardSizeSlider(sliderW);
        }
    }

    private void DrawCardSizeSlider(float width)
    {
        float cardWidth = Math.Clamp(_config.CardWidth, 160f, 380f);
        ImGui.SetNextItemWidth(width);
        if (ImGui.SliderFloat("##CardSizeSlider", ref cardWidth, 160f, 380f, "%.0f px"))
        {
            _config.CardWidth = Math.Clamp(cardWidth, 160f, 380f);
            _scheduleSaveConfig();
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
            _saveConfig();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("拖动调整图库封面卡片宽度（160 ~ 380 px）。");
    }

    private void DrawCaptureProgressBar()
    {
        float ratio = _autoCapture.TotalCount > 0
            ? Math.Clamp((float)_autoCapture.CompletedCount / _autoCapture.TotalCount, 0f, 1f)
            : 0f;
        string overlay = $"{_autoCapture.StatusText}  {_autoCapture.CompletedCount}/{_autoCapture.TotalCount}";
        ImGui.ProgressBar(ratio, new Vector2(-1f, 22f), overlay);
    }

    private static float MeasureButton(string label, float minWidth)
        => MathF.Max(minWidth, ImGui.CalcTextSize(label).X + 26f);

    // ---------------------------------------------------------------------
    // 左侧分类栏：智能分类 + 自定义标签（显存/索引信息移到状态栏）
    // ---------------------------------------------------------------------
    private void EnsureProSidebarCache(IReadOnlyList<ModEntry> allMods)
    {
        long rev = _indexService.DataRevision;
        bool onlyWearable = _config.OnlyGlamourerWearableMods;
        if (_proSidebarCacheRev == rev && _proSidebarCacheOnlyWearable == onlyWearable)
            return;

        _proSidebarCategoryGroups.Clear();
        if (onlyWearable)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < allMods.Count; i++)
            {
                var cats = allMods[i].Categories;
                if (cats == null) continue;
                for (int c = 0; c < cats.Count; c++)
                {
                    var cat = cats[c];
                    if (string.IsNullOrWhiteSpace(cat)) continue;
                    counts[cat] = counts.TryGetValue(cat, out int cnt) ? cnt + 1 : 1;
                }
            }
            foreach (var category in WearableCategoryOrder)
            {
                if (counts.TryGetValue(category, out int count) && count > 0)
                    _proSidebarCategoryGroups.Add((category, count));
            }
        }
        else
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < allMods.Count; i++)
            {
                string cat = GetPrimaryCategory(allMods[i]);
                counts[cat] = counts.TryGetValue(cat, out int cnt) ? cnt + 1 : 1;
            }
            _proSidebarCategoryGroups = counts
                .OrderByDescending(g => g.Value)
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.Key, g.Value))
                .ToList();
        }

        var tagCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < allMods.Count; i++)
        {
            foreach (var tag in GetCustomTags(allMods[i].DirectoryName))
            {
                if (string.IsNullOrWhiteSpace(tag)) continue;
                tagCounts[tag] = tagCounts.TryGetValue(tag, out int count) ? count + 1 : 1;
            }
        }
        _proSidebarTagGroups = tagCounts
            .OrderByDescending(p => p.Value)
            .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => (p.Key, p.Value))
            .ToList();

        _proSidebarCacheRev = rev;
        _proSidebarCacheOnlyWearable = onlyWearable;
    }

    private void DrawLeftSidebar(IReadOnlyList<ModEntry> allMods)
    {
        EnsureProSidebarCache(allMods);
        DrawSectionHeading("智能分类");

        if (!string.IsNullOrEmpty(_selectedCategory)
            && !_proSidebarCategoryGroups.Any(g => g.Category.Equals(_selectedCategory, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedCategory = "";
        }

        string allLabel = _config.OnlyGlamourerWearableMods ? "全部" : "全部模组";
        DrawSidebarFilterRow(allLabel, allMods.Count, string.IsNullOrEmpty(_selectedCategory), "side_cat_all", () => _selectedCategory = "");
        for (int i = 0; i < _proSidebarCategoryGroups.Count; i++)
        {
            var (category, count) = _proSidebarCategoryGroups[i];
            DrawSidebarFilterRow(category, count, _selectedCategory.Equals(category, StringComparison.OrdinalIgnoreCase), $"side_cat_{category}", () => _selectedCategory = category);
        }

        ImGui.Dummy(new Vector2(0f, 4f));
        DrawSectionHeading("自定义标签");

        if (!string.IsNullOrEmpty(_selectedCustomTag)
            && !_proSidebarTagGroups.Any(t => t.Tag.Equals(_selectedCustomTag, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedCustomTag = null;
        }

        if (_proSidebarTagGroups.Count == 0)
        {
            ImGui.TextDisabled("暂无自定义标签");
        }
        else
        {
            for (int i = 0; i < _proSidebarTagGroups.Count; i++)
            {
                var (tag, count) = _proSidebarTagGroups[i];
                DrawSidebarFilterRow($"# {tag}", count, string.Equals(_selectedCustomTag, tag, StringComparison.OrdinalIgnoreCase), $"side_tag_{tag}", () => _selectedCustomTag = tag);
            }
        }

        ImGui.Dummy(new Vector2(0f, 3f));
        bool clearHovered = false;
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("清除标签筛选##ClearTagFilter", new Vector2(ImGui.GetContentRegionAvail().X, 30f)))
                _selectedCustomTag = null;
            clearHovered = ImGui.IsItemHovered();
        }
        if (clearHovered)
            ImGui.SetTooltip("一键清除当前的自定义标签筛选。");
    }

    private static void DrawSectionHeading(string title)
    {
        var dl = ImGui.GetWindowDrawList();
        Vector2 pos = ImGui.GetCursorScreenPos();
        float lineHeight = ImGui.GetTextLineHeight();
        dl.AddRectFilled(pos + new Vector2(0f, 2f), pos + new Vector2(3f, lineHeight - 1f), UiTheme.U32(UiTheme.Blue), 1.5f);
        dl.AddText(pos + new Vector2(10f, 0f), UiTheme.U32(UiTheme.TextDim), title);
        ImGui.Dummy(new Vector2(ImGui.GetContentRegionAvail().X, lineHeight));
    }

    private static void DrawSidebarFilterRow(string label, int count, bool active, string id, Action onClick)
    {
        var dl = ImGui.GetWindowDrawList();
        float width = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        const float rowH = 30f;
        Vector2 min = ImGui.GetCursorScreenPos();

        ImGui.PushID(id);
        ImGui.InvisibleButton("##row", new Vector2(width, rowH));
        bool hovered = ImGui.IsItemHovered();
        if (ImGui.IsItemClicked())
            onClick();
        ImGui.PopID();

        if (active)
            dl.AddRectFilled(min + new Vector2(1f, 0f), min + new Vector2(width - 1f, rowH), UiTheme.U32(UiTheme.SelectionBg), 6f);
        else if (hovered)
            dl.AddRectFilled(min + new Vector2(1f, 0f), min + new Vector2(width - 1f, rowH), UiTheme.U32(UiTheme.WithAlpha(UiTheme.White, 0.045f)), 6f);

        if (active)
            dl.AddRectFilled(min + new Vector2(3f, 6f), min + new Vector2(6f, rowH - 6f), UiTheme.U32(UiTheme.Blue), 1.5f);

        string countText = count.ToString();
        Vector2 countSize = ImGui.CalcTextSize(countText);
        float badgeH = 20f;
        float badgeW = MathF.Max(24f, countSize.X + 14f);
        Vector2 badgeMin = new(min.X + width - 8f - badgeW, min.Y + (rowH - badgeH) * 0.5f);
        Vector2 badgeMax = badgeMin + new Vector2(badgeW, badgeH);

        float labelMax = MathF.Max(20f, width - 14f - 8f - badgeW - 10f);
        string shown = TruncateToWidth(label, labelMax);
        float lineHeight = ImGui.GetTextLineHeight();
        Vector4 textColor = active ? UiTheme.White : hovered ? UiTheme.Text : UiTheme.TextMuted;
        dl.AddText(new Vector2(min.X + 14f, min.Y + (rowH - lineHeight) * 0.5f), UiTheme.U32(textColor), shown);

        dl.AddRectFilled(badgeMin, badgeMax, UiTheme.U32(active ? UiTheme.Primary : UiTheme.BadgeBg), badgeH * 0.5f);
        dl.AddText(badgeMin + new Vector2((badgeW - countSize.X) * 0.5f, (badgeH - countSize.Y) * 0.5f),
            UiTheme.U32(active ? UiTheme.White : UiTheme.TextDim), countText);

        if (hovered && shown != label)
            ImGui.SetTooltip(label);
    }

    // ---------------------------------------------------------------------
    // 中间图库：虚拟滚动卡片
    // ---------------------------------------------------------------------
    private void DrawCenterGrid(IReadOnlyList<ModEntry> filtered)
    {
        float avail = ImGui.GetContentRegionAvail().X;
        float startX = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled($"当前显示 {filtered.Count} 个模组");

        float syncW = MathF.Max(76f, ImGui.CalcTextSize("同步状态").X + 26f);
        ImGui.SameLine(startX + MathF.Max(0f, avail - syncW));
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("同步状态##SyncStates", new Vector2(syncW, 0f)))
            {
                _indexService.RefreshLivePenumbraStatesAndConflicts();
                SetToast("已从 Penumbra 同步启用状态、优先级与冲突。");
            }
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("重新读取 Penumbra 的启停状态、优先级与冲突。");

        ImGui.Dummy(new Vector2(0f, 2f));

        ImGui.BeginChild("MixwellCardScroll", new Vector2(0f, 0f), false, ImGuiWindowFlags.None);
        try
        {
            if (filtered.Count == 0)
                DrawEmptyGridPlaceholder();
            else
                DrawCards(filtered);
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    private static float GetThumbHeight(float cardWidth)
        => MathF.Round((cardWidth - CardPad * 2f) * 0.92f);

    private static float GetCardHeight(float cardWidth)
        => CardPad + GetThumbHeight(cardWidth) + 6f + ImGui.GetFrameHeight() + 3f + ImGui.GetTextLineHeight() + CardPad;

    private static void DrawEmptyGridPlaceholder()
    {
        float avail = ImGui.GetContentRegionAvail().X;
        ImGui.Dummy(new Vector2(0f, 48f));
        var dl = ImGui.GetWindowDrawList();
        Vector2 center = ImGui.GetCursorScreenPos() + new Vector2(avail * 0.5f, 0f);

        dl.AddCircleFilled(center + new Vector2(0f, 24f), 28f, UiTheme.U32(UiTheme.WithAlpha(UiTheme.White, 0.045f)));
        dl.AddCircle(center + new Vector2(-3f, 21f), 9f, UiTheme.U32(UiTheme.PlaceholderIcon));
        dl.AddLine(center + new Vector2(4f, 28f), center + new Vector2(12f, 36f), UiTheme.U32(UiTheme.PlaceholderIcon), 2f);
        DrawCenteredText(dl, "没有匹配的模组", center.X, center.Y + 64f, UiTheme.TextMuted);
        DrawCenteredText(dl, "试试调整搜索关键词或清除筛选条件。", center.X, center.Y + 88f, UiTheme.TextDim);
        ImGui.Dummy(new Vector2(0f, 120f));
    }

    private void DrawCards(IReadOnlyList<ModEntry> filtered)
    {
        float cardW = Math.Clamp(_config.CardWidth, 160f, 380f);
        float availW = MathF.Max(cardW, ImGui.GetContentRegionAvail().X);
        float availH = MathF.Max(120f, ImGui.GetWindowHeight());
        int cols = Math.Max(1, (int)((availW + CardGapX) / (cardW + CardGapX)));
        float actualW = (availW - (cols - 1) * CardGapX) / cols;
        float cardH = GetCardHeight(actualW);
        int rows = (filtered.Count + cols - 1) / cols;
        float rowPitch = cardH + CardGapY;

        Vector2 origin = ImGui.GetCursorScreenPos();
        float scrollY = ImGui.GetScrollY();
        int firstRow = Math.Max(0, (int)MathF.Floor(scrollY / rowPitch) - 1);
        int lastRow = Math.Min(rows - 1, (int)MathF.Ceiling((scrollY + availH) / rowPitch) + 1);
        bool openContextPopup = false;

        for (int row = firstRow; row <= lastRow; row++)
        {
            float rowY = origin.Y + row * rowPitch;
            for (int col = 0; col < cols; col++)
            {
                int index = row * cols + col;
                if (index >= filtered.Count) break;
                Vector2 pos = new(origin.X + col * (actualW + CardGapX), rowY);
                if (DrawModCard(filtered[index], pos, actualW, cardH))
                    openContextPopup = true;
            }
        }

        if (openContextPopup)
            ImGui.OpenPopup("ModCardContext");

        if (ImGui.BeginPopup("ModCardContext"))
        {
            try
            {
                var ctxMod = filtered.FirstOrDefault(m => string.Equals(m.DirectoryName, _proCtxModDir, StringComparison.OrdinalIgnoreCase))
                    ?? _indexService.FindByDir(_proCtxModDir);
                if (ctxMod != null)
                    DrawCardContextMenu(ctxMod);
                else
                    ImGui.CloseCurrentPopup();
            }
            finally
            {
                ImGui.EndPopup();
            }
        }

        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(actualW, MathF.Max(1f, rows * rowPitch)));
    }

    private bool DrawModCard(ModEntry mod, Vector2 cardMin, float cardW, float cardH)
    {
        bool requestedContextMenu = false;
        ImGui.SetCursorScreenPos(cardMin);
        ImGui.PushID(mod.DirectoryName);
        try
        {
            bool selected = string.Equals(_selectedModDir, mod.DirectoryName, StringComparison.OrdinalIgnoreCase);
            ImGui.InvisibleButton("##CardHit", new Vector2(cardW, cardH));
            bool hovered = ImGui.IsItemHovered();
            bool leftClicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);
            bool doubleClicked = hovered && leftClicked && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
            bool rightClicked = hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right);
            Vector2 mouse = ImGui.GetMousePos();

            Vector2 cardMax = cardMin + new Vector2(cardW, cardH);
            Vector2 thumbMin = cardMin + new Vector2(CardPad, CardPad);
            Vector2 thumbMax = new Vector2(cardMax.X - CardPad, thumbMin.Y + GetThumbHeight(cardW));
            float rowH = ImGui.GetFrameHeight();
            float infoY = thumbMax.Y + 6f;
            float boxSize = 18f;
            Vector2 checkMin = new(thumbMin.X + 1f, infoY + (rowH - boxSize) * 0.5f);
            Vector2 checkMax = checkMin + new Vector2(boxSize, boxSize);
            bool checkHit = mouse.X >= checkMin.X - 3f && mouse.X <= checkMax.X + 3f && mouse.Y >= checkMin.Y - 4f && mouse.Y <= checkMax.Y + 4f;

            if (rightClicked)
            {
                SelectMod(mod);
                _proCtxModDir = mod.DirectoryName;
                requestedContextMenu = true;
            }

            var dl = ImGui.GetWindowDrawList();
            Vector4 border = selected ? UiTheme.Blue
                : mod.IsShadowedByConflict ? UiTheme.Coral
                : mod.ConflictingModDirs.Count > 0 ? UiTheme.Amber
                : mod.IsEnabled ? UiTheme.Emerald
                : UiTheme.Border;
            if (!selected && hovered)
                border = UiTheme.Mix(border, UiTheme.White, 0.32f);

            dl.AddRectFilled(cardMin, cardMax, UiTheme.U32(selected ? UiTheme.CardSelectedBg : hovered ? UiTheme.CardHoverBg : UiTheme.CardBg), 10f);
            dl.AddRect(cardMin + Vector2.One, cardMax - Vector2.One, UiTheme.U32(border), 10f, ImDrawFlags.RoundCornersAll, selected ? 2f : hovered ? 1.6f : 1f);

            // 封面：保持等比居中裁切
            var previews = _previewCache.GetPreviewPaths(mod.DirectoryName);
            if (previews.Count == 0)
                _previewCache.EnsureEmbeddedThumbnailsAsync(mod.DirectoryName, mod.DiscoveredEmbeddedImages);

            dl.AddRectFilled(thumbMin, thumbMax, UiTheme.U32(UiTheme.PlaceholderBg), 8f);
            IDalamudTextureWrap? wrap = previews.Count > 0 ? _previewCache.GetThumbnailWrap(previews[0]) : null;
            if (wrap != null)
                DrawImageCover(dl, thumbMin, thumbMax, wrap, 8f);
            else
                DrawPlaceholder(dl, thumbMin, thumbMax, previews.Count > 0 ? "封面加载中..." : "暂无封面", null);

            // 右上角悬浮星标：任意 Mod 都能一键收藏；点击星标不触发试穿。
            bool isFavorite = IsFavoriteMod(mod);
            const float starSize = 26f;
            Vector2 starMin = new Vector2(thumbMax.X - starSize - 4f, thumbMin.Y + 4f);
            Vector2 starCenter = starMin + new Vector2(starSize * 0.5f, starSize * 0.5f);
            bool starHit = mouse.X >= starMin.X && mouse.X <= starMin.X + starSize && mouse.Y >= starMin.Y && mouse.Y <= starMin.Y + starSize;
            dl.AddCircleFilled(starCenter, 13f, UiTheme.U32(isFavorite ? UiTheme.Hex(0xF5A524) : starHit ? UiTheme.WithAlpha(UiTheme.SecondaryHover, 0.94f) : UiTheme.WithAlpha(UiTheme.Hex(0x0B1220), 0.66f)));
            Vector2 starTextSize = ImGui.CalcTextSize("★");
            dl.AddText(starCenter - starTextSize * 0.5f, UiTheme.U32(isFavorite ? UiTheme.Hex(0x2A1B02) : UiTheme.White), "★");

            // 左上角：启用状态药丸
            DrawBadge(dl, thumbMin + new Vector2(6f, 6f),
                mod.IsEnabled ? "已启用" : "未启用",
                UiTheme.WithAlpha(UiTheme.Hex(0x0B1220), 0.78f),
                mod.IsEnabled ? UiTheme.Hex(0xD1FAE5) : UiTheme.Hex(0xCBD5E1),
                dot: true,
                dotColor: mod.IsEnabled ? UiTheme.Emerald : UiTheme.Hex(0x94A3B8));

            // 右上角：冲突/覆盖/NEW 按垂直方向堆叠，避免窄卡片互相遮挡
            float badgeY = thumbMin.Y + 6f;
            float badgeRight = starMin.X - 4f;
            if (mod.IsShadowedByConflict)
            {
                DrawBadgeAtRight(dl, badgeRight, badgeY, "被覆盖", UiTheme.WithAlpha(UiTheme.Hex(0xD93B4A), 0.95f), UiTheme.White);
                badgeY += 26f;
            }
            if (mod.ConflictingModDirs.Count > 0)
            {
                DrawBadgeAtRight(dl, badgeRight, badgeY, $"冲突 {mod.ConflictingModDirs.Count}", UiTheme.WithAlpha(UiTheme.Amber, 0.95f), UiTheme.Hex(0x2A1B02));
                badgeY += 26f;
            }
            if (_config.NewImportedMods.Contains(mod.DirectoryName))
            {
                DrawBadgeAtRight(dl, badgeRight, badgeY, "NEW", UiTheme.WithAlpha(UiTheme.Blue, 0.95f), UiTheme.Hex(0x0B1B33));
            }
            if (previews.Count > 1)
            {
                DrawBadgeAtRight(dl, thumbMax.X - 6f, thumbMax.Y - 6f - 22f, $"1/{previews.Count}",
                    UiTheme.WithAlpha(UiTheme.WindowBg, 0.80f), UiTheme.White);
            }

            // 信息区第一行：启用复选框 + 单行截断标题
            if (mod.IsEnabled)
            {
                dl.AddRectFilled(checkMin, checkMax, UiTheme.U32(UiTheme.Emerald), 4f);
                dl.AddLine(checkMin + new Vector2(4.4f, 9f), checkMin + new Vector2(7.8f, 12.4f), UiTheme.U32(UiTheme.Hex(0x052E22)), 2f);
                dl.AddLine(checkMin + new Vector2(7.8f, 12.4f), checkMin + new Vector2(13.6f, 5.9f), UiTheme.U32(UiTheme.Hex(0x052E22)), 2f);
            }
            else
            {
                dl.AddRectFilled(checkMin, checkMax, UiTheme.U32(UiTheme.WithAlpha(UiTheme.WindowBg, 0.65f)), 4f);
                dl.AddRect(checkMin, checkMax, UiTheme.U32(hovered && checkHit ? UiTheme.Blue : UiTheme.Hex(0x5B687F)), 4f, ImDrawFlags.RoundCornersAll, 1.4f);
            }

            float titleX = checkMax.X + 8f;
            float titleMaxW = MathF.Max(20f, thumbMax.X - titleX);
            string title = TruncateToWidth(mod.DisplayName, titleMaxW);
            Vector2 titleSize = ImGui.CalcTextSize(title);
            Vector4 titleColor = selected ? UiTheme.White : mod.IsEnabled ? UiTheme.Text : UiTheme.Hex(0xC2CAD9);
            dl.AddText(new Vector2(titleX, infoY + (rowH - titleSize.Y) * 0.5f), UiTheme.U32(titleColor), title);

            // 信息区第二行：国服原装中文名 / 发型 / 主分类
            string subtitle = GetCardSubtitle(mod);
            string subtitleShown = TruncateToWidth(subtitle, MathF.Max(20f, thumbMax.X - thumbMin.X - 2f));
            Vector2 subtitleSize = ImGui.CalcTextSize(subtitleShown);
            dl.AddText(new Vector2(thumbMin.X + 2f, infoY + rowH + 3f), UiTheme.U32(UiTheme.TextDim), subtitleShown);

            if (hovered && starHit)
                ImGui.SetTooltip(isFavorite ? "取消收藏" : "收藏这个 Mod");
            else if (hovered && title != mod.DisplayName)
                ImGui.SetTooltip(mod.DisplayName);
            else if (hovered && subtitleShown != subtitle)
                ImGui.SetTooltip(subtitle);

            // 交互与管理模式同步：单击封面即试穿，双击信息区也可试穿；星标和复选框各自独立。
            if (leftClicked)
            {
                SelectMod(mod);
                bool inThumb = thumbMax.X >= mouse.X && mouse.X >= thumbMin.X && thumbMax.Y >= mouse.Y && mouse.Y >= thumbMin.Y;
                if (starHit)
                {
                    ToggleModFavorite(mod);
                }
                else if (checkHit)
                {
                    ApplyModEnabled(mod, !mod.IsEnabled);
                }
                else if (!doubleClicked && inThumb)
                {
                    ToggleTryOn(mod);
                }
                else if (doubleClicked && !inThumb)
                {
                    ToggleTryOn(mod);
                }
            }
        }
        finally
        {
            ImGui.PopID();
        }
        return requestedContextMenu;
    }

    private static string GetCardSubtitle(ModEntry mod)
    {
        if (mod.VanillaItems.Count > 0)
            return mod.VanillaItems[0].Name;

        if (mod.HairIds.Count > 0)
        {
            if (mod.HairIds.Count == 1)
                return $"发型 #{mod.HairIds[0]}";
            return $"发型 {string.Join(" / ", mod.HairIds.Take(2).Select(id => $"#{id}"))}{(mod.HairIds.Count > 2 ? " …" : "")}";
        }

        return GetPrimaryCategory(mod);
    }

    private bool IsTryingModInWardrobe(ModEntry mod)
    {
        if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName)) return false;
        foreach (var kv in _wardrobe.ActiveTemporaryMods)
        {
            if (string.Equals(kv.Value, mod.DirectoryName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void DrawCardContextMenu(ModEntry mod)
    {
        bool isTryingThis = IsTryingModInWardrobe(mod);

        if (ImGui.MenuItem(IsFavoriteMod(mod) ? "取消收藏 ★" : "收藏 ★"))
        {
            ToggleModFavorite(mod);
            ImGui.CloseCurrentPopup();
        }
        ImGui.Separator();

        if (ImGui.MenuItem(isTryingThis ? "结束试穿并还原" : "衣橱临时试穿"))
        {
            ToggleTryOn(mod);
            ImGui.CloseCurrentPopup();
        }

        if (!isTryingThis && _wardrobe.ActiveTemporaryMods.Count > 0 && ImGui.MenuItem("还原当前全部临时试穿"))
        {
            _wardrobe.RestoreBeforeWardrobe(out var fb);
            SetToast(string.IsNullOrWhiteSpace(fb) ? "已结束试穿并还原原始外观。" : fb);
            ImGui.CloseCurrentPopup();
        }

        ImGui.Separator();

        if (ImGui.MenuItem(mod.IsEnabled ? "禁用 Mod" : "启用 Mod"))
        {
            ApplyModEnabled(mod, !mod.IsEnabled);
            ImGui.CloseCurrentPopup();
        }

        if (ImGui.MenuItem("单张自动拍封面"))
        {
            StartSingleCapture(mod);
            ImGui.CloseCurrentPopup();
        }

        ImGui.Separator();

        if (ImGui.MenuItem("在资源管理器中打开 Mod 文件夹"))
        {
            OpenModFolder(mod);
            ImGui.CloseCurrentPopup();
        }
    }

    private void SelectMod(ModEntry mod)
    {
        if (!_selectedModDir.Equals(mod.DirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            _selectedModDir = mod.DirectoryName;
            _activePreviewIdx = 0;
        }
    }

    // ---------------------------------------------------------------------
    // 右侧详情检查器：固定顶部（标题/预览/主操作）+ 三个标签页
    // ---------------------------------------------------------------------
    private void DrawRightInspector(ModEntry? mod)
    {
        if (mod == null)
        {
            _inspectorModDir = "";
            _lightboxImagePath = "";
            DrawInspectorEmpty();
            return;
        }

        if (!_inspectorModDir.Equals(mod.DirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            _inspectorModDir = mod.DirectoryName;
            _activePreviewIdx = 0;
        }

        float fullAvailH = ImGui.GetContentRegionAvail().Y;
        float availW = ImGui.GetContentRegionAvail().X;

        DrawInspectorHeader(mod, availW);

        var previews = _previewCache.GetPreviewPaths(mod.DirectoryName);
        if (previews.Count == 0)
            _previewCache.EnsureEmbeddedThumbnailsAsync(mod.DirectoryName, mod.DiscoveredEmbeddedImages);

        float previewH = Math.Clamp(MathF.Min(availW * 0.88f, fullAvailH * 0.44f), 200f, 380f);
        DrawInspectorPreview(mod, availW, previewH, previews);

        if (previews.Count > 1)
            DrawPreviewSwitcher(previews.Count);

        DrawInspectorMainActions(mod, availW);
        DrawInspectorTabs(mod);
        DrawLightboxPopup();
    }

    private static void DrawInspectorEmpty()
    {
        var dl = ImGui.GetWindowDrawList();
        float availW = ImGui.GetContentRegionAvail().X;
        float top = MathF.Max(40f, ImGui.GetContentRegionAvail().Y * 0.20f);
        ImGui.Dummy(new Vector2(0f, top));
        Vector2 center = ImGui.GetCursorScreenPos() + new Vector2(availW * 0.5f, 0f);
        Vector2 iconCenter = center + new Vector2(0f, 22f);
        dl.AddCircleFilled(iconCenter, 34f, UiTheme.U32(UiTheme.WithAlpha(UiTheme.White, 0.04f)));
        Vector2 rectMin = iconCenter + new Vector2(-14f, -11f);
        Vector2 rectMax = iconCenter + new Vector2(14f, 11f);
        dl.AddRect(rectMin, rectMax, UiTheme.U32(UiTheme.PlaceholderIcon), 6f, ImDrawFlags.RoundCornersAll, 1.8f);
        dl.AddLine(rectMin + new Vector2(4f, 4f), rectMin + new Vector2(12f, 4f), UiTheme.U32(UiTheme.PlaceholderIcon), 1.6f);
        dl.AddLine(rectMin + new Vector2(4f, 8f), rectMin + new Vector2(9f, 8f), UiTheme.U32(UiTheme.PlaceholderIcon), 1.6f);
        DrawCenteredText(dl, "选择一个 Mod 查看详情", center.X, center.Y + 70f, UiTheme.TextMuted);
        DrawCenteredText(dl, "双击封面可直接试穿，右键打开快捷菜单。", center.X, center.Y + 94f, UiTheme.TextDim);
        ImGui.Dummy(new Vector2(0f, 130f));
    }

    private void DrawInspectorHeader(ModEntry mod, float availW)
    {
        Vector2 start = ImGui.GetCursorScreenPos();
        const float folderW = 46f;
        const float folderH = 26f;
        float titleW = MathF.Max(80f, availW - folderW - 8f);

        ImGui.SetWindowFontScale(1.28f);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + titleW);
        ImGui.TextWrapped(mod.DisplayName);
        ImGui.PopTextWrapPos();
        ImGui.SetWindowFontScale(1.0f);

        Vector2 afterTitle = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(start.X + availW - folderW, start.Y + 1f));
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("目录##OpenFolderInspector", new Vector2(folderW, folderH)))
                OpenModFolder(mod);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("在资源管理器中打开 Mod 文件夹");

        float nextY = MathF.Max(afterTitle.Y, start.Y + 1f + folderH + ImGui.GetStyle().ItemSpacing.Y);
        ImGui.SetCursorScreenPos(new Vector2(start.X, nextY));
        ImGui.TextDisabled(string.IsNullOrWhiteSpace(mod.Author) ? "作者未知" : $"作者 · {mod.Author}");
    }

    private void DrawInspectorPreview(ModEntry mod, float width, float height, IReadOnlyList<string> previews)
    {
        Vector2 boxMin = ImGui.GetCursorScreenPos();
        Vector2 boxMax = boxMin + new Vector2(width, height);

        ImGui.InvisibleButton("##InspectorPreview", new Vector2(width, height));
        bool hovered = ImGui.IsItemHovered();
        bool clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(boxMin, boxMax, UiTheme.U32(UiTheme.PlaceholderBg), 10f);

        string activePath = "";
        if (previews.Count > 0)
        {
            _activePreviewIdx = Math.Clamp(_activePreviewIdx, 0, previews.Count - 1);
            activePath = previews[_activePreviewIdx];
            IDalamudTextureWrap? wrap = _previewCache.GetThumbnailWrap(activePath);
            if (wrap != null)
                DrawImageCover(dl, boxMin, boxMax, wrap, 10f);
            else
                DrawPlaceholder(dl, boxMin, boxMax, "封面加载中...", null);
        }
        else
        {
            DrawPlaceholder(dl, boxMin, boxMax, "暂无预览封面", "试穿后拍封面，或按 Ctrl+V 直接贴图");
        }

        dl.AddRect(boxMin + Vector2.One, boxMax - Vector2.One, UiTheme.U32(hovered ? UiTheme.Blue : UiTheme.Border), 10f, ImDrawFlags.RoundCornersAll, hovered ? 1.8f : 1f);

        if (previews.Count > 1)
        {
            DrawBadgeAtRight(dl, boxMax.X - 8f, boxMax.Y - 8f - 22f, $"{_activePreviewIdx + 1}/{previews.Count}",
                UiTheme.WithAlpha(UiTheme.WindowBg, 0.80f), UiTheme.White);
        }

        if (hovered && activePath.Length > 0)
            ImGui.SetTooltip("点击查看高清大图");

        if (clicked && activePath.Length > 0)
        {
            _lightboxImagePath = activePath;
            ImGui.OpenPopup("MixwellLightbox");
        }
    }

    private void DrawPreviewSwitcher(int count)
    {
        float maxW = ImGui.GetContentRegionAvail().X;
        float spacing = ImGui.GetStyle().ItemSpacing.X;
        const float btnW = 28f;
        const float btnH = 24f;
        float usedX = 0f;

        for (int i = 0; i < count; i++)
        {
            bool sameLine = i > 0 && usedX + spacing + btnW <= maxW;
            if (sameLine)
            {
                ImGui.SameLine();
                usedX += spacing + btnW;
            }
            else
            {
                usedX = btnW;
            }

            bool active = Math.Clamp(_activePreviewIdx, 0, count - 1) == i;
            bool hovered;
            using (UiTheme.PushButton(active ? ButtonKind.Primary : ButtonKind.Secondary))
            {
                if (ImGui.Button($"{i + 1}##PreviewSwitch_{i}", new Vector2(btnW, btnH)))
                    _activePreviewIdx = i;
                hovered = ImGui.IsItemHovered();
            }
            if (hovered)
                ImGui.SetTooltip($"查看第 {i + 1} 张预览图");
        }
    }

    private void DrawInspectorMainActions(ModEntry mod, float width)
    {
        bool isTryingThis = IsTryingModInWardrobe(mod);
        string tryLabel = GetTryOnLabel(mod, isTryingThis);

        bool tryClicked;
        using (UiTheme.PushButton(isTryingThis ? ButtonKind.Orange : ButtonKind.Primary))
        {
            tryClicked = ImGui.Button($"{tryLabel}##InspectorTryOn", new Vector2(width, 36f));
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(isTryingThis
                ? "结束 Glamourer 试穿，并还原到试穿前的原始外观。"
                : "使用 Glamourer 试穿该 Mod 的整套服装/发型；多件装备会自动避让 AutoDesigns。");
        }
        if (tryClicked)
            ToggleTryOn(mod);

        float gap = ImGui.GetStyle().ItemSpacing.X;
        float btnW = MathF.Floor((width - gap * 2f) / 3f);
        bool toggle, capture, paste, hToggle, hCapture, hPaste;

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(5f, 5f));
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            toggle = ImGui.Button($"{(mod.IsEnabled ? "禁用" : "启用")}##InspectorToggle", new Vector2(btnW, 30f));
        }
        hToggle = ImGui.IsItemHovered();
        ImGui.SameLine();
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            capture = ImGui.Button("拍封面##InspectorCapture", new Vector2(btnW, 30f));
        }
        hCapture = ImGui.IsItemHovered();
        ImGui.SameLine();
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            paste = ImGui.Button("Ctrl+V 贴图##InspectorPaste", new Vector2(btnW, 30f));
        }
        hPaste = ImGui.IsItemHovered();
        ImGui.PopStyleVar();

        if (hToggle)
            ImGui.SetTooltip(mod.IsEnabled ? "禁用该 Mod（不删除文件）。" : "在 Penumbra 中启用该 Mod。");
        if (hCapture)
            ImGui.SetTooltip("只对该 Mod 执行一次自动拍封面；若正在试穿会保持试穿。");
        if (hPaste)
            ImGui.SetTooltip("将剪贴板图片保存为该 Mod 的本地预览封面。");

        if (toggle)
            ApplyModEnabled(mod, !mod.IsEnabled);
        if (capture)
            StartSingleCapture(mod);
        if (paste)
            PasteCoverImage(mod);

        ImGui.Dummy(new Vector2(0f, 1f));
    }

    private static string GetTryOnLabel(ModEntry mod, bool isTryingThis)
    {
        if (isTryingThis)
            return "结束试穿并还原原外观";
        if (mod.HairIds.Count > 0 && mod.VanillaItems.Count == 0)
            return $"Glamourer 一键试穿发型 (#{mod.HairIds[0]})";
        if (mod.HairIds.Count > 0)
            return $"Glamourer 一键试穿整套 ({mod.VanillaItems.Count} 件 + 发型 #{mod.HairIds[0]})";
        return $"Glamourer 一键试穿整套 ({mod.VanillaItems.Count} 件)";
    }

    private void DrawInspectorTabs(ModEntry mod)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6f, 4f));
        try
        {
            if (ImGui.BeginTabBar("InspectorTabs"))
            {
                try
                {
                    if (ImGui.BeginTabItem("概览与装备"))
                    {
                        try
                        {
                            bool open = ImGui.BeginChild("##InspectorOverview", new Vector2(0f, 0f), false, ImGuiWindowFlags.None);
                            try { if (open) DrawOverviewTab(mod); }
                            finally { ImGui.EndChild(); }
                        }
                        finally { ImGui.EndTabItem(); }
                    }

                    if (ImGui.BeginTabItem("选项与优先级"))
                    {
                        try
                        {
                            bool open = ImGui.BeginChild("##InspectorOptions", new Vector2(0f, 0f), false, ImGuiWindowFlags.None);
                            try { if (open) DrawOptionsTab(mod); }
                            finally { ImGui.EndChild(); }
                        }
                        finally { ImGui.EndTabItem(); }
                    }

                    string conflictLabel = mod.ConflictingModDirs.Count > 0 ? $"冲突管理 ({mod.ConflictingModDirs.Count})" : "冲突管理";
                    if (ImGui.BeginTabItem($"{conflictLabel}##InspectorConflicts"))
                    {
                        try
                        {
                            bool open = ImGui.BeginChild("##InspectorConflictsBody", new Vector2(0f, 0f), false, ImGuiWindowFlags.None);
                            try { if (open) DrawConflictsTab(mod); }
                            finally { ImGui.EndChild(); }
                        }
                        finally { ImGui.EndTabItem(); }
                    }
                }
                finally
                {
                    ImGui.EndTabBar();
                }
            }
        }
        finally
        {
            ImGui.PopStyleVar();
        }
    }

    private void DrawOverviewTab(ModEntry mod)
    {
        ImGui.PushID(mod.DirectoryName);
        try
        {
            DrawSectionHeading("替换的国服原装中文名");
            if (mod.VanillaItems.Count == 0)
            {
                ImGui.TextDisabled("未识别到国服原装装备映射。");
            }
            else
            {
                foreach (var item in mod.VanillaItems)
                    DrawTaggedLine(item.SlotName, item.Name);
            }

            ImGui.Dummy(new Vector2(0f, 2f));
            DrawSectionHeading("替换原版发型");
            if (mod.HairIds.Count > 0)
                DrawStaticTagFlow(mod.HairIds.Select(id => $"#{id}").ToList(), UiTheme.TagBg, UiTheme.TagText);
            else
                ImGui.TextDisabled("未替换原版发型。");

            ImGui.Dummy(new Vector2(0f, 3f));
            DrawSectionHeading("自定义标签");
            if (!_config.CustomTags.TryGetValue(mod.DirectoryName, out var tags))
                tags = new List<string>();

            if (tags.Count == 0)
            {
                ImGui.TextDisabled("还没有标签，可在下方添加。");
            }
            else
            {
                int removeIndex = -1;
                float maxW = MathF.Max(60f, ImGui.GetContentRegionAvail().X);
                float spacing = ImGui.GetStyle().ItemSpacing.X;
                float usedX = 0f;
                for (int i = 0; i < tags.Count; i++)
                {
                    string tag = tags[i];
                    float w = MathF.Min(maxW, ImGui.CalcTextSize($"{tag} ×").X + 18f);
                    bool sameLine = i > 0 && usedX + spacing + w <= maxW;
                    if (sameLine)
                    {
                        ImGui.SameLine();
                        usedX += spacing + w;
                    }
                    else
                    {
                        usedX = w;
                    }

                    bool tagHovered;
                    using (UiTheme.PushButton(ButtonKind.Chip))
                    {
                        if (ImGui.Button($"{tag} ×##InspectorTag_{i}", new Vector2(w, 26f)))
                            removeIndex = i;
                        tagHovered = ImGui.IsItemHovered();
                    }
                    if (tagHovered)
                        ImGui.SetTooltip($"点击删除标签：{tag}");
                }

                if (removeIndex >= 0)
                    RemoveCustomTag(mod, removeIndex);
            }

            ImGui.Dummy(new Vector2(0f, 1f));
            string draft = _tagInputs.TryGetValue(mod.DirectoryName, out var savedDraft) ? savedDraft : "";
            float addW = MathF.Max(52f, ImGui.CalcTextSize("添加").X + 22f);
            float inputW = MathF.Max(80f, ImGui.GetContentRegionAvail().X - addW - ImGui.GetStyle().ItemSpacing.X);
            ImGui.SetNextItemWidth(inputW);
            ImGui.InputTextWithHint("##InspectorTagInput", "输入新标签...", ref draft, 64);
            _tagInputs[mod.DirectoryName] = draft;
            ImGui.SameLine();
            bool addClicked;
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                addClicked = ImGui.Button("添加##InspectorAddTag", new Vector2(addW, 0f));
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("为当前 Mod 添加自定义标签。");
            if (addClicked)
                AddCustomTag(mod, draft);

            ImGui.Dummy(new Vector2(0f, 3f));
            DrawSectionHeading("简短描述");
            if (string.IsNullOrWhiteSpace(mod.Description))
            {
                ImGui.TextDisabled("暂无描述。");
            }
            else
            {
                ImGui.PushTextWrapPos(0f);
                ImGui.TextWrapped(mod.Description);
                ImGui.PopTextWrapPos();
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private static void DrawTaggedLine(string tag, string name)
    {
        var dl = ImGui.GetWindowDrawList();
        float avail = MathF.Max(40f, ImGui.GetContentRegionAvail().X);
        const float h = 24f;
        Vector2 pos = ImGui.GetCursorScreenPos();
        tag = string.IsNullOrWhiteSpace(tag) ? "部位" : tag.Trim();
        Vector2 tagSize = ImGui.CalcTextSize(tag);
        float tagW = MathF.Max(38f, tagSize.X + 16f);

        dl.AddRectFilled(pos, pos + new Vector2(tagW, h), UiTheme.U32(UiTheme.TagBg), 6f);
        dl.AddText(pos + new Vector2((tagW - tagSize.X) * 0.5f, (h - tagSize.Y) * 0.5f), UiTheme.U32(UiTheme.TagText), tag);

        float textMax = MathF.Max(20f, avail - tagW - 8f);
        string shown = TruncateToWidth(name, textMax);
        Vector2 nameSize = ImGui.CalcTextSize(shown);
        Vector2 namePos = new(pos.X + tagW + 8f, pos.Y + (h - nameSize.Y) * 0.5f);
        dl.AddText(namePos, UiTheme.U32(UiTheme.Text), shown);

        ImGui.Dummy(new Vector2(avail, h));
        if (shown != name && ImGui.IsMouseHoveringRect(namePos, new Vector2(pos.X + avail, pos.Y + h)))
            ImGui.SetTooltip(name);
    }

    private static void DrawStaticTagFlow(IReadOnlyList<string> items, Vector4 bg, Vector4 fg)
    {
        var dl = ImGui.GetWindowDrawList();
        float maxW = MathF.Max(40f, ImGui.GetContentRegionAvail().X);
        const float gap = 6f;
        const float pillH = 24f;
        Vector2 start = ImGui.GetCursorScreenPos();
        float x = 0f;
        float rowY = 0f;
        bool any = false;

        foreach (var raw in items)
        {
            string text = TruncateToWidth(raw, MathF.Max(20f, maxW - 20f));
            Vector2 ts = ImGui.CalcTextSize(text);
            float w = ts.X + 18f;
            if (x > 0f && x + gap + w > maxW)
            {
                x = 0f;
                rowY += pillH + gap;
            }
            Vector2 p = start + new Vector2(x, rowY);
            dl.AddRectFilled(p, p + new Vector2(w, pillH), UiTheme.U32(bg), pillH * 0.5f);
            dl.AddText(p + new Vector2(9f, (pillH - ts.Y) * 0.5f), UiTheme.U32(fg), text);
            x += w + gap;
            any = true;
        }

        if (any)
            ImGui.Dummy(new Vector2(maxW, rowY + pillH));
    }

    private void AddCustomTag(ModEntry mod, string raw)
    {
        string tag = raw.Trim();
        if (tag.Length == 0)
        {
            SetToast("请输入要添加的标签。", true);
            return;
        }

        if (!_config.CustomTags.TryGetValue(mod.DirectoryName, out var tags))
        {
            tags = new List<string>();
            _config.CustomTags[mod.DirectoryName] = tags;
        }

        if (tags.Any(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase)))
        {
            SetToast($"标签「{tag}」已经存在。", true);
            return;
        }

        tags.Add(tag);
        _saveConfig();
        _tagInputs.Remove(mod.DirectoryName);
        SetToast($"已为「{mod.DisplayName}」添加标签：{tag}");
    }

    private void RemoveCustomTag(ModEntry mod, int index)
    {
        if (!_config.CustomTags.TryGetValue(mod.DirectoryName, out var tags) || index < 0 || index >= tags.Count)
            return;

        string removed = tags[index];
        tags.RemoveAt(index);
        if (tags.Count == 0)
            _config.CustomTags.Remove(mod.DirectoryName);
        _saveConfig();
        SetToast($"已删除标签：{removed}");
    }

    private void DrawOptionsTab(ModEntry mod)
    {
        ImGui.PushID(mod.DirectoryName);
        try
        {
            DrawSectionHeading("优先级");
            ImGui.PushTextWrapPos(0f);
            ImGui.TextDisabled("数值越高，在路径冲突时越优先。");
            ImGui.PopTextWrapPos();

            float gap = ImGui.GetStyle().ItemSpacing.X;
            const float fieldW = 92f;
            float stepW = MathF.Max(54f, ImGui.CalcTextSize("-10").X + 22f);
            int currentPriority = mod.Priority;

            bool dec, inc;
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                dec = ImGui.Button("-10##PriorityMinus", new Vector2(stepW, 0f));
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("优先级降低 10。");
            if (dec)
            {
                ApplyModPriority(mod, currentPriority - 10);
                currentPriority = mod.Priority;
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(fieldW);
            ImGui.InputInt("##PriorityInput", ref currentPriority);
            if (ImGui.IsItemDeactivatedAfterEdit() && currentPriority != mod.Priority)
                ApplyModPriority(mod, currentPriority);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("直接输入优先级（-99999 ~ 99999），回车或离开输入框后生效。");

            ImGui.SameLine();
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                inc = ImGui.Button("+10##PriorityPlus", new Vector2(stepW, 0f));
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("优先级提高 10。");
            if (inc)
                ApplyModPriority(mod, mod.Priority + 10);

            ImGui.Dummy(new Vector2(0f, 2f));

            // 收集实际冲突项并计算冲突避让优先级（替代无脑 99999，避免把大量 Mod 堆在 99999 再次冲突）
            var conflictEntries = new List<ModEntry>();
            int maxConflictPriority = int.MinValue;
            int minConflictPriority = int.MaxValue;
            if (mod.ConflictingModDirs.Count > 0)
            {
                var allSnap = _indexService.GetAllEntriesSnapshot();
                var dirSet = new HashSet<string>(mod.ConflictingModDirs, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < allSnap.Count; i++)
                {
                    var other = allSnap[i];
                    if (other == null || !dirSet.Contains(other.DirectoryName)) continue;
                    conflictEntries.Add(other);
                    if (other.Priority > maxConflictPriority) maxConflictPriority = other.Priority;
                    if (other.Priority < minConflictPriority) minConflictPriority = other.Priority;
                }
            }

            bool hasConflicts = conflictEntries.Count > 0;
            int aboveTarget = hasConflicts ? Math.Clamp(maxConflictPriority + 1, -99999, 99999) : mod.Priority;
            int belowTarget = hasConflicts ? Math.Clamp(minConflictPriority - 1, -99999, 99999) : 0;

            float rowW = MathF.Max(120f, ImGui.GetContentRegionAvail().X);
            float aboveW = MathF.Floor(rowW * 0.48f);
            float otherW = MathF.Floor((rowW - aboveW - gap * 2f) * 0.5f);

            bool setAbove, setZero, setBelow;
            using (UiTheme.PushButton(hasConflicts && mod.IsShadowedByConflict ? ButtonKind.Primary : ButtonKind.Secondary))
            {
                string aboveLabel = hasConflicts ? $"高于冲突项 ({aboveTarget})##PriorityAbove" : "无冲突##PriorityAbove";
                ImGui.BeginDisabled(!hasConflicts || mod.Priority > maxConflictPriority);
                try { setAbove = ImGui.Button(aboveLabel, new Vector2(aboveW, 28f)); }
                finally { ImGui.EndDisabled(); }
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                if (!hasConflicts)
                    ImGui.SetTooltip("当前没有同路径冲突项，无需盲目拉高优先级。");
                else if (mod.Priority > maxConflictPriority)
                    ImGui.SetTooltip($"当前优先级 ({mod.Priority}) 已高于全部 {conflictEntries.Count} 个冲突项（最高 {maxConflictPriority}）。");
                else
                    ImGui.SetTooltip($"一键设置为「最高冲突项 + 1 = {aboveTarget}」（避免把大量 Mod 堆在 99999）。");
            }

            ImGui.SameLine();
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                setZero = ImGui.Button("归零 (0)##PriorityZero", new Vector2(otherW, 28f));
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("恢复为 Penumbra 默认优先级 0。");

            ImGui.SameLine();
            using (UiTheme.PushButton(ButtonKind.Secondary))
            {
                ImGui.BeginDisabled(!hasConflicts || mod.Priority < minConflictPriority);
                try { setBelow = ImGui.Button("低于冲突##PriorityBelow", new Vector2(otherW, 28f)); }
                finally { ImGui.EndDisabled(); }
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip(hasConflicts
                    ? $"设为「最低冲突项 - 1 = {belowTarget}」，让其他冲突项优先于本 Mod。"
                    : "当前无冲突项。");
            }

            if (setAbove && hasConflicts)
                ApplyModPriority(mod, aboveTarget);
            else if (setZero)
                ApplyModPriority(mod, 0);
            else if (setBelow && hasConflicts)
                ApplyModPriority(mod, belowTarget);

            if (hasConflicts)
            {
                ImGui.Dummy(new Vector2(0f, 2f));
                ImGui.PushTextWrapPos(0f);
                var preview = string.Join("、", conflictEntries.OrderByDescending(c => c.Priority).Take(3).Select(c => $"{c.DisplayName}({c.Priority})"));
                string more = conflictEntries.Count > 3 ? $" 等共 {conflictEntries.Count} 项" : string.Empty;
                ImGui.TextColored(mod.IsShadowedByConflict ? UiTheme.Amber : UiTheme.TextMuted, $"当前冲突：{preview}{more}");
                ImGui.PopTextWrapPos();
            }

            ImGui.Dummy(new Vector2(0f, 4f));
            DrawSectionHeading("Penumbra 子选项");

            if (mod.OptionGroups.Count == 0)
            {
                ImGui.TextDisabled("该 Mod 没有额外的 Penumbra 子选项。");
                return;
            }

            var currentSettings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            Guid collectionId = _indexService.CurrentCollectionId;
            if (collectionId != Guid.Empty)
                _modSource.TryGetModSettings(collectionId, mod.DirectoryName, out _, out _, out currentSettings);

            for (int groupIndex = 0; groupIndex < mod.OptionGroups.Count; groupIndex++)
            {
                var group = mod.OptionGroups[groupIndex];
                if (group.Options.Count == 0)
                    continue;

                ImGui.PushID(groupIndex);
                string groupName = string.IsNullOrWhiteSpace(group.GroupName) ? "未命名分组" : group.GroupName;
                string shownName = TruncateToWidth(groupName, MathF.Max(60f, ImGui.GetContentRegionAvail().X));
                ImGui.TextUnformatted(shownName);
                if (shownName != groupName && ImGui.IsItemHovered())
                    ImGui.SetTooltip(groupName);

                int selectedIndex = 0;
                if (currentSettings.TryGetValue(group.GroupName, out var chosen) && chosen.Count > 0)
                {
                    int found = group.Options.FindIndex(option => option.Equals(chosen[0], StringComparison.OrdinalIgnoreCase));
                    if (found >= 0) selectedIndex = found;
                }

                ImGui.SetNextItemWidth(-1f);
                int newIndex = selectedIndex;
                if (ImGui.Combo("##OptionCombo", ref newIndex, group.Options.ToArray()) && newIndex >= 0 && newIndex < group.Options.Count)
                    ApplySubOption(mod, group, group.Options[newIndex]);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"切换分组「{groupName}」的选项。");
                ImGui.PopID();
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private void DrawConflictsTab(ModEntry mod)
    {
        ImGui.PushID(mod.DirectoryName);
        try
        {
            int count = mod.ConflictingModDirs.Count;
            if (count == 0)
            {
                var dl = ImGui.GetWindowDrawList();
                Vector2 pos = ImGui.GetCursorScreenPos();
                float lineHeight = ImGui.GetTextLineHeight();
                dl.AddCircleFilled(pos + new Vector2(5f, lineHeight * 0.5f), 4f, UiTheme.U32(UiTheme.Emerald));
                dl.AddText(pos + new Vector2(16f, 0f), UiTheme.U32(UiTheme.Emerald), "当前没有冲突。");
                ImGui.Dummy(new Vector2(1f, lineHeight));
                ImGui.Dummy(new Vector2(0f, 2f));
                ImGui.PushTextWrapPos(0f);
                ImGui.TextDisabled("该 Mod 替换的资源路径目前没有其他 Mod 争用。");
                ImGui.PopTextWrapPos();
                return;
            }

            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(mod.IsShadowedByConflict ? UiTheme.Coral : UiTheme.Amber,
                mod.IsShadowedByConflict ? "当前优先级低于冲突项，游戏内可能不会显示本 Mod。" : $"检测到 {count} 个同路径冲突项，请选择保留哪一个。");
            ImGui.PopTextWrapPos();
            ImGui.Dummy(new Vector2(0f, 2f));

            bool exclusive;
            using (UiTheme.PushButton(ButtonKind.Danger))
            {
                exclusive = ImGui.Button("一键独占启用（关闭所有冲突项并重绘）##ExclusiveEnable", new Vector2(ImGui.GetContentRegionAvail().X, 36f));
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("关闭以下所有冲突 Mod，启用当前 Mod，然后让 Penumbra 重绘。");
            if (exclusive)
                ApplyExclusiveEnable(mod);

            ImGui.Dummy(new Vector2(0f, 2f));
            DrawSectionHeading("冲突 Mod 列表");

            foreach (string otherDir in mod.ConflictingModDirs)
            {
                var other = _indexService.FindByDir(otherDir);
                string display = other?.DisplayName ?? otherDir;
                string meta = other != null
                    ? $"优先级 {other.Priority} · {(other.IsEnabled ? "已启用" : "未启用")} · {(other.IsShadowedByConflict ? "被覆盖" : "生效中")}"
                    : "索引中未找到该 Mod";

                float rowW = MathF.Max(80f, ImGui.GetContentRegionAvail().X);
                const float rowH = 46f;
                var dl = ImGui.GetWindowDrawList();
                Vector2 p = ImGui.GetCursorScreenPos();

                ImGui.PushID(otherDir);
                ImGui.InvisibleButton("##ConflictModRow", new Vector2(rowW, rowH));
                bool hovered = ImGui.IsItemHovered();
                bool clicked = ImGui.IsItemClicked();
                ImGui.PopID();

                dl.AddRectFilled(p, p + new Vector2(rowW, rowH), UiTheme.U32(hovered ? UiTheme.CardHoverBg : UiTheme.CardBg), 8f);
                Vector4 rowBorder = other?.IsShadowedByConflict == true ? UiTheme.WithAlpha(UiTheme.Coral, 0.70f) : hovered ? UiTheme.Hex(0x3B4A66) : UiTheme.Border;
                dl.AddRect(p + Vector2.One, p + new Vector2(rowW, rowH) - Vector2.One, UiTheme.U32(rowBorder), 8f, ImDrawFlags.RoundCornersAll, 1f);

                Vector4 dotColor = other == null ? UiTheme.TextDim : other.IsEnabled ? (other.IsShadowedByConflict ? UiTheme.Coral : UiTheme.Emerald) : UiTheme.TextFaint;
                dl.AddCircleFilled(p + new Vector2(14f, 17f), 3.5f, UiTheme.U32(dotColor));
                string shownName = TruncateToWidth(display, MathF.Max(30f, rowW - 46f));
                dl.AddText(p + new Vector2(24f, 8f), UiTheme.U32(UiTheme.Text), shownName);
                string shownMeta = TruncateToWidth(meta, MathF.Max(30f, rowW - 26f));
                dl.AddText(p + new Vector2(13f, 27f), UiTheme.U32(UiTheme.TextDim), shownMeta);
                dl.AddText(p + new Vector2(rowW - 20f, 13f), UiTheme.U32(hovered ? UiTheme.Blue : UiTheme.TextFaint), "›");

                if (hovered && (shownName != display || shownMeta != meta))
                    ImGui.SetTooltip($"{display}\n{meta}\n点击选中该 Mod");

                if (clicked && other != null)
                {
                    _selectedModDir = other.DirectoryName;
                    _activePreviewIdx = 0;
                    SetToast($"已跳转到冲突项「{other.DisplayName}」。");
                }
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private void DrawLightboxPopup()
    {
        if (string.IsNullOrEmpty(_lightboxImagePath))
            return;

        // 主视口工作区（异常时回退到 IO.DisplaySize）：弹窗按可用区域居中，尺寸上限放宽到 92%。
        Vector2 vpPos, vp;
        try
        {
            var viewport = ImGui.GetMainViewport();
            vpPos = viewport.WorkPos;
            vp = viewport.WorkSize;
        }
        catch
        {
            vpPos = Vector2.Zero;
            vp = ImGui.GetIO().DisplaySize;
        }
        ImGui.SetNextWindowPos(vpPos + vp * 0.5f, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSizeConstraints(new Vector2(320f, 220f), new Vector2(MathF.Max(320f, vp.X * 0.92f), MathF.Max(220f, vp.Y * 0.92f)));

        PushWardrobePopupStyle(16f, 14f);
        try
        {
            bool open = true;
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings;
            if (!ImGui.BeginPopupModal("MixwellLightbox", ref open, flags))
            {
                _lightboxImagePath = "";
                _lightboxOpenRequested = false;
                return;
            }
            try
            {
                string fileName = Path.GetFileName(_lightboxImagePath);
                IDalamudTextureWrap? wrap = _previewCache.GetThumbnailWrap(_lightboxImagePath);

                // 目标框取主视口 78%（小屏兜底 640×560），限制最大放大倍率为 1.5x（避免旧版低分辨率缩略图被强拉 3 倍发糊）。
                Vector2 imageSize = Vector2.Zero;
                if (wrap != null && wrap.Width > 0 && wrap.Height > 0)
                {
                    float maxW = MathF.Max(640f, vp.X * 0.78f);
                    float maxH = MathF.Max(560f, vp.Y * 0.78f);
                    float scale = MathF.Min(maxW / wrap.Width, maxH / wrap.Height);
                    scale = Math.Clamp(scale, 0.2f, 1.5f);
                    imageSize = new Vector2(wrap.Width * scale, wrap.Height * scale);
                }

                const float closeW = 50f;
                const float headerH = 26f;
                float contentW = MathF.Max(360f, imageSize.X);
                Vector2 rowStart = ImGui.GetCursorScreenPos();

                // 顶部标题行：左侧「封面高清预览」+ 分辨率信息，右侧干净的「关闭」按钮（避免 ✕ 缺字成 =）。
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiTheme.Primary, "封面高清预览");
                if (wrap != null && wrap.Width > 0 && wrap.Height > 0)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled($"· {wrap.Width}×{wrap.Height}");
                }

                ImGui.SetCursorScreenPos(new Vector2(rowStart.X + contentW - closeW, rowStart.Y));
                bool closeRequested = false;
                using (UiTheme.PushButton(ButtonKind.Secondary))
                {
                    if (ImGui.Button("关闭##LightboxClose", new Vector2(closeW, headerH)))
                        closeRequested = true;
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("关闭预览（Esc）");
                ImGui.Separator();

                if (wrap == null)
                {
                    Vector2 boxTopLeft = ImGui.GetCursorScreenPos();
                    ImGui.Dummy(new Vector2(contentW, 100f));
                    DrawCenteredText(ImGui.GetWindowDrawList(), "无法加载该图片。", boxTopLeft.X + contentW * 0.5f, boxTopLeft.Y + (100f - ImGui.GetTextLineHeight()) * 0.5f, UiTheme.Coral);
                }
                else
                {
                    Vector2 imageTopLeft = ImGui.GetCursorScreenPos();
                    float offsetX = MathF.Max(0f, (contentW - imageSize.X) * 0.5f);
                    ImGui.SetCursorScreenPos(new Vector2(imageTopLeft.X + offsetX, imageTopLeft.Y));
                    ImGui.Image(wrap.Handle, imageSize);
                    bool imageHovered = ImGui.IsItemHovered();
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                        closeRequested = true;
                    if (imageHovered)
                    {
                        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        ImGui.SetTooltip("点击图片关闭高清预览");
                    }
                }

                if (closeRequested || ImGui.IsKeyPressed(ImGuiKey.Escape))
                {
                    _lightboxImagePath = "";
                    _lightboxOpenRequested = false;
                    ImGui.CloseCurrentPopup();
                }
            }
            finally
            {
                ImGui.EndPopup();
            }

            if (!open)
            {
                _lightboxImagePath = "";
                _lightboxOpenRequested = false;
            }
        }
        finally
        {
            PopWardrobePopupStyle();
        }
    }

    // ---------------------------------------------------------------------
    // 底部状态栏：26px 固定高度
    // ---------------------------------------------------------------------
    private void DrawStatusBar(IReadOnlyList<ModEntry> allMods)
    {
        var dl = ImGui.GetWindowDrawList();
        float width = ImGui.GetContentRegionAvail().X;
        Vector2 min = ImGui.GetCursorScreenPos();
        Vector2 max = min + new Vector2(width, StatusBarHeight);

        dl.AddRectFilled(min, max, UiTheme.U32(UiTheme.Hex(0x141822)), 8f);
        dl.AddRect(min + Vector2.One, max - Vector2.One, UiTheme.U32(UiTheme.BorderSoft), 8f, ImDrawFlags.RoundCornersAll, 1f);

        float textY = min.Y + (StatusBarHeight - ImGui.GetTextLineHeight()) * 0.5f;
        float x = min.X + 12f;

        bool penumbraOk = _modSource.IsAvailable;
        string collectionName = string.IsNullOrWhiteSpace(_indexService.CurrentCollectionName) ? "未选择合集" : _indexService.CurrentCollectionName;
        string penumbraText = penumbraOk ? $"Penumbra · {collectionName}" : "Penumbra 未连接";
        dl.AddCircleFilled(new Vector2(x + 4f, min.Y + StatusBarHeight * 0.5f), 4f, UiTheme.U32(penumbraOk ? UiTheme.Emerald : UiTheme.Coral));
        x += 14f;
        string penumbraShown = TruncateToWidth(penumbraText, 230f);
        dl.AddText(new Vector2(x, textY), UiTheme.U32(penumbraOk ? UiTheme.TextMuted : UiTheme.Coral), penumbraShown);
        x += ImGui.CalcTextSize(penumbraShown).X + 10f;

        dl.AddText(new Vector2(x, textY), UiTheme.U32(UiTheme.Border), "|");
        x += ImGui.CalcTextSize("|").X + 10f;

        bool glamourerOk = _appearance.IsAvailable;
        dl.AddCircleFilled(new Vector2(x + 4f, min.Y + StatusBarHeight * 0.5f), 4f, UiTheme.U32(glamourerOk ? UiTheme.Emerald : UiTheme.Coral));
        x += 14f;
        string glamourerText = glamourerOk ? "Glamourer" : "Glamourer 未连接";
        dl.AddText(new Vector2(x, textY), UiTheme.U32(glamourerOk ? UiTheme.TextMuted : UiTheme.Coral), glamourerText);
        float leftEnd = x + ImGui.CalcTextSize(glamourerText).X;

        // allMods 是当前实际收录的集合（开启精简后只含可试穿 Mod），状态栏直接把当前收录数量说清楚。
        string includedText = _config.OnlyGlamourerWearableMods
            ? $"已收录 {allMods.Count} 个可试穿 Mod"
            : $"已收录 {allMods.Count} 个 Mod（全库）";
        string rightText = $"{includedText}  |  显存纹理 LRU {_previewCache.CachedTextureCount}/{_config.MaxCachedTextures}";
        float rightW = ImGui.CalcTextSize(rightText).X;
        float rightX = min.X + width - 12f - rightW;
        dl.AddText(new Vector2(rightX, textY), UiTheme.U32(UiTheme.TextDim), rightText);

        float midStart = leftEnd + 16f;
        float midEnd = rightX - 16f;
        float midW = midEnd - midStart;
        if (midW > 40f)
        {
            bool hasToast = !string.IsNullOrEmpty(_toastMessage);
            string toast = hasToast ? _toastMessage : "就绪 · 双击封面试穿，右键查看更多";
            Vector4 toastColor = !hasToast ? UiTheme.TextDim : _toastIsWarning ? UiTheme.Amber : UiTheme.Cyan;
            string shown = TruncateToWidth(toast, midW);
            Vector2 toastSize = ImGui.CalcTextSize(shown);
            float toastX = midStart + MathF.Max(0f, (midW - toastSize.X) * 0.5f);
            dl.AddText(new Vector2(toastX, textY), UiTheme.U32(toastColor), shown);
            if (shown != toast && ImGui.IsMouseHoveringRect(new Vector2(toastX, min.Y), new Vector2(toastX + toastSize.X, max.Y)))
                ImGui.SetTooltip(toast);
        }

        ImGui.Dummy(new Vector2(width, StatusBarHeight));
    }

    // ---------------------------------------------------------------------
    // 公共操作封装（与业务服务交互，UI 层不改变既有语义）
    // ---------------------------------------------------------------------
    private void SetToast(string message, bool warning = false)
    {
        _toastMessage = message ?? "";
        _toastIsWarning = warning;
        _toastSetAtUtc = DateTime.UtcNow;
    }

    private bool IsFavoriteMod(ModEntry mod)
        => mod != null && _config.FavoriteModDirs != null && _config.FavoriteModDirs.Contains(mod.DirectoryName);

    private void ToggleModFavorite(ModEntry mod)
    {
        _presetService.ToggleModFavorite(mod);
        bool on = IsFavoriteMod(mod);
        SetToast(on ? $"已收藏「{mod.DisplayName}」★" : $"已取消收藏「{mod.DisplayName}」。");
    }

    private void ToggleTryOn(ModEntry mod)
    {
        bool isTryingThis = IsTryingModInWardrobe(mod);
        if (isTryingThis)
        {
            _wardrobe.RestoreBeforeWardrobe(out var fb);
            SetToast(string.IsNullOrWhiteSpace(fb) ? "已结束试穿并还原原始外观。" : fb);
            return;
        }

        if (_presetService.HasActiveOutfit)
            _presetService.ReleaseForModTryOn();
        bool ok = _wardrobe.ApplyModInScope(mod, WardrobeApplyScope.OutfitSet, _wardrobeCurrentRaceCode, out string feedback, out string? conflictWarning);
        if (!string.IsNullOrWhiteSpace(conflictWarning))
            feedback += $"（冲突：{conflictWarning}）";
        SetToast(string.IsNullOrWhiteSpace(feedback) ? (ok ? $"已临时试穿「{mod.DisplayName}」" : "试穿失败") : feedback, !ok);
    }

    private void StartSingleCapture(ModEntry mod)
    {
        if (!_autoCapture.IsRunning && _presetService.HasActiveOutfit)
            _presetService.ReleaseForModTryOn();
        bool alreadyWearing = IsTryingModInWardrobe(mod);
        bool ok = _autoCapture.StartSingleCapture(mod, out string feedback, scope: null, alreadyWearing: alreadyWearing);
        SetToast(feedback, !ok);
    }

    private void PasteCoverImage(ModEntry mod)
    {
        bool ok = _previewCache.TryPasteFromClipboard(mod.DirectoryName, out string feedback);
        if (ok)
            _saveConfig();
        if (!string.IsNullOrWhiteSpace(feedback))
            SetToast(feedback, !ok);
        else
            SetToast(ok ? "已粘贴剪贴板图片作为封面。" : "剪贴板中没有可用的图片。", !ok);
    }

    private void ApplyModEnabled(ModEntry mod, bool enabled)
    {
        Guid collectionId = _indexService.CurrentCollectionId;
        if (collectionId == Guid.Empty)
        {
            SetToast("Penumbra 未连接，无法切换启用状态。", true);
            return;
        }

        if (_modSource.TrySetModEnabled(collectionId, mod.DirectoryName, enabled))
        {
            _modSource.RedrawSelf();
            _indexService.RefreshLivePenumbraStatesAndConflicts();
            SetToast(enabled ? $"已启用「{mod.DisplayName}」。" : $"已禁用「{mod.DisplayName}」。");
        }
        else
        {
            SetToast($"切换「{mod.DisplayName}」启用状态失败。", true);
        }
    }

    private void ApplyModPriority(ModEntry mod, int priority)
    {
        priority = Math.Clamp(priority, -99999, 99999);
        Guid collectionId = _indexService.CurrentCollectionId;
        if (collectionId == Guid.Empty)
        {
            SetToast("Penumbra 未连接，无法调整优先级。", true);
            return;
        }

        if (_modSource.TrySetModPriority(collectionId, mod.DirectoryName, priority))
        {
            _modSource.RedrawSelf();
            _indexService.RefreshLivePenumbraStatesAndConflicts();
            SetToast($"已将「{mod.DisplayName}」优先级设为 {priority}。");
        }
        else
        {
            SetToast($"设置「{mod.DisplayName}」优先级失败。", true);
        }
    }

    private void ApplySubOption(ModEntry mod, ModOptionGroup group, string option)
    {
        bool ok = _wardrobe.UpdateActiveTemporarySubOption(mod, group.GroupName, option, _wardrobeCurrentRaceCode, out var fb);
        SetToast(fb, !ok);
    }

    private void ApplyExclusiveEnable(ModEntry mod)
    {
        Guid collectionId = _indexService.CurrentCollectionId;
        if (collectionId == Guid.Empty)
        {
            SetToast("Penumbra 未连接，无法执行独占启用。", true);
            return;
        }

        int closed = 0;
        foreach (string otherDir in mod.ConflictingModDirs)
        {
            if (_modSource.TrySetModEnabled(collectionId, otherDir, false))
                closed++;
        }

        _modSource.TrySetModEnabled(collectionId, mod.DirectoryName, true);
        _modSource.RedrawSelf();
        _indexService.RefreshLivePenumbraStatesAndConflicts();
        SetToast($"已独占启用「{mod.DisplayName}」，并关闭 {closed} 个冲突项。");
    }

    private void OpenModFolder(ModEntry mod)
    {
        string? folder = !string.IsNullOrWhiteSpace(mod.FullPath) && Directory.Exists(mod.FullPath) ? mod.FullPath : null;
        if (folder == null)
        {
            string root = _indexService.ResolveModRootPath();
            string candidate = Path.Combine(root, mod.DirectoryName);
            if (Directory.Exists(candidate))
                folder = candidate;
        }

        if (folder == null)
        {
            SetToast($"找不到「{mod.DisplayName}」的 Mod 文件夹。", true);
            return;
        }

        try
        {
            Process.Start("explorer.exe", $"\"{folder}\"");
            SetToast($"已在资源管理器中打开「{mod.DisplayName}」。");
        }
        catch (Exception ex)
        {
            SetToast($"无法打开 Mod 文件夹：{ex.Message}", true);
        }
    }

    // ---------------------------------------------------------------------
    // 绘制辅助：封面裁切、占位、角标、文字截断
    // ---------------------------------------------------------------------
    private static void DrawImageCover(ImDrawListPtr dl, Vector2 pMin, Vector2 pMax, IDalamudTextureWrap wrap, float rounding)
    {
        if (wrap.Width <= 0 || wrap.Height <= 0)
            return;

        Vector2 boxSize = pMax - pMin;
        if (boxSize.X <= 0f || boxSize.Y <= 0f)
            return;

        Vector2 uv0 = Vector2.Zero;
        Vector2 uv1 = Vector2.One;
        float imgAspect = (float)wrap.Width / wrap.Height;
        float boxAspect = boxSize.X / boxSize.Y;

        if (imgAspect > boxAspect)
        {
            float scale = boxAspect / imgAspect;
            float pad = 1f - scale;
            uv0.X = pad * 0.5f;
            uv1.X = uv0.X + scale;
        }
        else if (imgAspect < boxAspect)
        {
            float scale = imgAspect / boxAspect;
            float pad = 1f - scale;
            uv0.Y = pad * 0.25f;
            uv1.Y = uv0.Y + scale;
        }

        dl.AddImageRounded(wrap.Handle, pMin, pMax, uv0, uv1, uint.MaxValue, rounding);
    }

    private static void DrawPlaceholder(ImDrawListPtr dl, Vector2 pMin, Vector2 pMax, string title, string? subtitle)
    {
        dl.AddRectFilled(pMin, pMax, UiTheme.U32(UiTheme.PlaceholderBg), 8f);
        Vector2 center = new((pMin.X + pMax.X) * 0.5f, (pMin.Y + pMax.Y) * 0.5f);
        float boxW = pMax.X - pMin.X;
        float iconY = center.Y - (string.IsNullOrEmpty(subtitle) ? 8f : 16f);
        Vector2 iconMin = new(center.X - 22f, iconY - 20f);
        Vector2 iconMax = new(center.X + 22f, iconY + 14f);

        dl.AddRect(iconMin, iconMax, UiTheme.U32(UiTheme.PlaceholderIcon), 6f, ImDrawFlags.RoundCornersAll, 2f);
        dl.AddCircleFilled(iconMin + new Vector2(11f, 10f), 3.5f, UiTheme.U32(UiTheme.PlaceholderIcon));
        dl.AddTriangleFilled(iconMin + new Vector2(5f, 29f), iconMin + new Vector2(17f, 16f), iconMin + new Vector2(29f, 29f), UiTheme.U32(UiTheme.PlaceholderIcon));
        dl.AddTriangleFilled(iconMin + new Vector2(23f, 29f), iconMin + new Vector2(32f, 21f), iconMin + new Vector2(39f, 29f), UiTheme.U32(UiTheme.PlaceholderIcon));

        Vector2 ts = ImGui.CalcTextSize(title);
        float titleY = iconMax.Y + 10f;
        dl.AddText(new Vector2(center.X - ts.X * 0.5f, titleY), UiTheme.U32(UiTheme.TextDim), title);

        if (!string.IsNullOrEmpty(subtitle))
        {
            string sub = TruncateToWidth(subtitle, MathF.Max(40f, boxW - 24f));
            Vector2 ss = ImGui.CalcTextSize(sub);
            float subY = titleY + ts.Y + 4f;
            if (subY + ss.Y <= pMax.Y - 6f)
                dl.AddText(new Vector2(center.X - ss.X * 0.5f, subY), UiTheme.U32(UiTheme.TextFaint), sub);
        }
    }

    private static float GetBadgeWidth(string text, bool dot = false)
        => ImGui.CalcTextSize(text).X + 16f + (dot ? 12f : 0f);

    private static void DrawBadge(ImDrawListPtr dl, Vector2 pos, string text, Vector4 bg, Vector4 fg, bool dot = false, Vector4? dotColor = null)
    {
        const float h = 22f;
        float w = GetBadgeWidth(text, dot);
        dl.AddRectFilled(pos, pos + new Vector2(w, h), UiTheme.U32(bg), h * 0.5f);

        float textX = pos.X + 8f;
        if (dot)
        {
            dl.AddCircleFilled(pos + new Vector2(11f, h * 0.5f), 3f, UiTheme.U32(dotColor ?? fg));
            textX = pos.X + 20f;
        }
        Vector2 ts = ImGui.CalcTextSize(text);
        dl.AddText(new Vector2(textX, pos.Y + (h - ts.Y) * 0.5f), UiTheme.U32(fg), text);
    }

    private static void DrawBadgeAtRight(ImDrawListPtr dl, float right, float top, string text, Vector4 bg, Vector4 fg, bool dot = false, Vector4? dotColor = null)
    {
        float w = GetBadgeWidth(text, dot);
        DrawBadge(dl, new Vector2(right - w, top), text, bg, fg, dot, dotColor);
    }

    private static void DrawCenteredText(ImDrawListPtr dl, string text, float centerX, float y, Vector4 color)
    {
        Vector2 ts = ImGui.CalcTextSize(text);
        dl.AddText(new Vector2(centerX - ts.X * 0.5f, y), UiTheme.U32(color), text);
    }

    private static string TruncateToWidth(string? text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0f)
            return "";

        text = text.Replace('\r', ' ').Replace('\n', ' ');
        if (ImGui.CalcTextSize(text).X <= maxWidth)
            return text;

        const string ellipsis = "…";
        float ellipsisW = ImGui.CalcTextSize(ellipsis).X;
        if (maxWidth <= ellipsisW)
            return ellipsis;

        int low = 0;
        int high = text.Length;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            string candidate = text.Substring(0, mid) + ellipsis;
            if (ImGui.CalcTextSize(candidate).X <= maxWidth)
                low = mid;
            else
                high = mid - 1;
        }

        if (low > 0 && low < text.Length && char.IsHighSurrogate(text[low - 1]))
            low--;
        if (low <= 0)
            return ellipsis;
        return text.Substring(0, low) + ellipsis;
    }
}
