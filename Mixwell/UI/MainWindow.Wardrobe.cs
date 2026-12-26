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

// ModAtlas Stage 2：时尚侧边竖版衣橱（主分类胶囊 / 3:4 画报卡片 / 多图画廊 / 智能聚焦）。
public sealed partial class MainWindow
{
    private static readonly string[] WardrobeModCategories = { "头部", "上衣", "手部", "下装", "脚部", "饰品", "发型", "武器" };
    private static readonly string[] WardrobeMainCategories = { "角色卡", "我的搭配", "⭐ 收藏", "套装", "头部", "上衣", "手部", "下装", "脚部", "饰品", "发型", "武器" };
    private static readonly (string Label, string Role)[] WardrobeRoleGroupTabs =
    {
        ("全防护", "Tank"), ("全治疗", "Healer"), ("全近战", "Melee"), ("全远敏", "Ranged"),
        ("全法系", "Caster"), ("全生产", "Crafter"), ("全采集", "Gatherer"), ("全职业兜底", "All"),
    };
    private static readonly string[] WardrobeCombatRoleOrder = { "Tank", "Healer", "Melee", "Ranged", "Caster" };

    private static string RoleGroupCn(string role) => role switch
    {
        "Tank" => "全防护", "Healer" => "全治疗", "Melee" => "全近战", "Ranged" => "全远敏",
        "Caster" => "全法系", "Crafter" => "全生产", "Gatherer" => "全采集", "All" => "全职业兜底", _ => role,
    };

    // ---------- 衣橱状态 ----------
    private string _wardrobeCategory = "我的搭配";
    private int _dragCategoryIndex = -1;
    private string _wardrobeRaceFilter = string.Empty;
    private uint _wardrobeJobFilter = 0;
    private string _wardrobeSearch = string.Empty;
    private bool _wardrobeBodyCompatOnly;
    private int _wardrobeBodyFilterMode; // 0 = 按兼容大类(放一起), 1 = 按每种细分体型
    private string _wardrobeBodyFilter = string.Empty;
    private string _wardrobeRaceOverride = string.Empty;
    private string _wardrobeConflictWarning = string.Empty;
    private WardrobeSlotService.PassiveCheckIssue? _wardrobePassiveIssue;
    private readonly Dictionary<string, float> _cardHoverT = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _cardImageIndex = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _wardrobeFrameUtc = DateTime.UtcNow;
    private float _wardrobeDt = 0.016f;
    private uint _wardrobeCurrentJobId;
    private string _wardrobeCurrentJobName = "未知职业";
    private string _wardrobeCurrentJobAbbr = string.Empty;
    private string _wardrobeCurrentRole = string.Empty;
    private string _wardrobeCurrentRaceCode = string.Empty;
    private string _wardrobeCurrentRaceName = RaceCatalog.UnknownRaceName;
    private int _wardrobeLastSidebarState = -1;

    // 2B-2 精调弹窗的开关占位：本任务只声明并由工具栏「精调」按钮置 true，弹窗内容在下一小任务实现。
    private bool _openFineTunePopup;
    private int _dragSubFilterIndex = -1;

    // ---------- 衣橱帧渲染缓存（消除每帧全量 LINQ 过滤/排序/统计分配） ----------
    private string _wardrobeCategoryModsCacheKey = string.Empty;
    private List<ModEntry> _wardrobeCategoryModsCache = new();
    private string _wardrobeFilteredCacheKey = string.Empty;
    private List<ModEntry> _wardrobeFilteredCache = new();
    private long _wardrobeFilteredCacheVersion;
    private long _wardrobePendingBatchFilteredVersion = -1;
    private long _wardrobePendingBatchPreviewRev = -1;
    private WardrobeApplyScope _wardrobePendingBatchScope;
    private int _wardrobePendingBatchCount;
    private string _wardrobeBodyStatsCacheKey = string.Empty;
    private int _wardrobeBodyCompatCount;
    private Dictionary<string, int> _wardrobeBodyFamCounts = new(StringComparer.OrdinalIgnoreCase);
    private List<(string SubKey, int Count)> _wardrobeBodySubCounts = new();
    private string _wardrobeHairStatsCacheKey = string.Empty;
    private List<(string Code, string Name, int Count)> _wardrobeHairOrderedCache = new();
    private string _wardrobeWeaponStatsCacheKey = string.Empty;
    private List<(uint Job, string Name, int Count)> _wardrobeWeaponOrderedCache = new();
    private long _wardrobeCustomTagsCacheRev = -1;
    private List<(string Tag, int Count)> _wardrobeCustomTagsCache = new();

    // 手动抓拍延迟隐藏 UI 队列：先隐藏 Mixwell 窗口（及按配置隐藏游戏 HUD）约 180ms 等画面刷干净后再抓屏，绝不把 UI/右键菜单截进封面。
    private bool _manualCapturePending;
    private DateTime _manualCaptureAtUtc;
    private string _manualCaptureKey = string.Empty;
    private string _manualCaptureSlotTag = string.Empty;
    private string _manualCaptureCategory = string.Empty;
    private bool _manualCaptureHidHud;
    private bool _manualCaptureNativeWaiting;
    private bool _manualCaptureNativeDisabledForSession;
    private bool _manualCaptureKeyHeld;
    private DateTime _manualCaptureKeyReleaseAtUtc;
    private DateTime _manualCaptureNativeDeadlineUtc;
    private DateTime _manualCaptureNativeSinceUtc;
    private string _manualCaptureScreenshotDir = string.Empty;
    private HashSet<string> _manualCaptureExistingFiles = new(StringComparer.OrdinalIgnoreCase);
    private Action<string?>? _manualCaptureCallback;

    private void ScheduleCleanManualCapture(string previewKey, string slotTag, string category, Action<string?>? onCaptured = null)
    {
        if (_manualCapturePending) return;
        _manualCaptureKey = previewKey;
        _manualCaptureSlotTag = slotTag;
        _manualCaptureCategory = category;
        _manualCaptureCallback = onCaptured;
        _manualCaptureHidHud = false;
        _manualCaptureNativeWaiting = false;
        _manualCaptureKeyHeld = false;
        _manualCaptureExistingFiles.Clear();
        if (_config.AutoHideGameHudOnCapture)
        {
            try { _manualCaptureHidHud = _gearsetSwitcher.EnsureHudHidden(); } catch { _manualCaptureHidHud = false; }
        }
        _manualCaptureAtUtc = DateTime.UtcNow.AddMilliseconds(200);
        _manualCapturePending = true;
    }

    private void ProcessPendingManualCapture()
    {
        if (!_manualCapturePending) return;

        int capMode = Math.Clamp(_config.CaptureScreenshotMode, 0, 2); // 0=自动, 1=仅窗口抓拍, 2=仅原生游戏截图
        string nativeKey = _config.CaptureNativeScreenshotKey;

        // 阶段 1：等游戏隐藏 HUD 渲染完成，先校验游戏窗口是否可见/前台
        if (!_manualCaptureNativeWaiting)
        {
            if (DateTime.UtcNow < _manualCaptureAtUtc) return;

            if (!PreviewCacheService.CheckGameWindowCapturable(out _, out var windowReason))
            {
                FinishManualCapture(false, null, isNative: false, failureReason: windowReason);
                return;
            }

            if (capMode != 1 && (!_manualCaptureNativeDisabledForSession || capMode == 2))
            {
                _manualCaptureScreenshotDir = PreviewCacheService.ResolveFfxivScreenshotDirectory();
                _manualCaptureExistingFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (Directory.Exists(_manualCaptureScreenshotDir))
                    {
                        foreach (var f in Directory.EnumerateFiles(_manualCaptureScreenshotDir))
                        {
                            if (PreviewCacheService.IsNativeScreenshotFile(f))
                                _manualCaptureExistingFiles.Add(f);
                        }
                    }
                }
                catch { }

                _manualCaptureNativeSinceUtc = DateTime.UtcNow.AddSeconds(-2);
                bool sent = PreviewCacheService.PressNativeScreenshotKey(nativeKey);
                if (sent && Directory.Exists(_manualCaptureScreenshotDir))
                {
                    _manualCaptureNativeWaiting = true;
                    _manualCaptureKeyHeld = true;
                    _manualCaptureKeyReleaseAtUtc = DateTime.UtcNow.AddMilliseconds(60);
                    _manualCaptureNativeDeadlineUtc = DateTime.UtcNow.AddMilliseconds(650);
                    return;
                }
                if (sent) PreviewCacheService.ReleaseNativeScreenshotKey(nativeKey);
                if (capMode == 2)
                {
                    FinishManualCapture(false, null, isNative: true, failureReason: $"原生截图目录不存在或按键「{nativeKey}」触发失败");
                    return;
                }
            }
        }
        else
        {
            if (_manualCaptureKeyHeld && DateTime.UtcNow >= _manualCaptureKeyReleaseAtUtc)
            {
                PreviewCacheService.ReleaseNativeScreenshotKey(nativeKey);
                _manualCaptureKeyHeld = false;
            }
            // 阶段 2：轮询原生截图目录的新文件；若成功则裁切保存并删除临时原生图
            try
            {
                if (Directory.Exists(_manualCaptureScreenshotDir))
                {
                    var newest = Directory.EnumerateFiles(_manualCaptureScreenshotDir)
                        .Where(f => PreviewCacheService.IsNativeScreenshotFile(f) && !_manualCaptureExistingFiles.Contains(f))
                        .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
                        .FirstOrDefault();

                    if (!string.IsNullOrEmpty(newest) && File.GetLastWriteTimeUtc(newest) >= _manualCaptureNativeSinceUtc)
                    {
                        if (_previewCache.TryCropAndSaveScreenshotFile(
                            _manualCaptureKey,
                            newest,
                            out var savedNative,
                            string.IsNullOrEmpty(_manualCaptureSlotTag) ? null : _manualCaptureSlotTag))
                        {
                            FinishManualCapture(true, savedNative, isNative: true);
                            return;
                        }
                    }
                }
            }
            catch { }

            if (DateTime.UtcNow < _manualCaptureNativeDeadlineUtc)
                return;
            if (_manualCaptureKeyHeld)
            {
                PreviewCacheService.ReleaseNativeScreenshotKey(nativeKey);
                _manualCaptureKeyHeld = false;
            }
            if (capMode == 2)
            {
                FinishManualCapture(false, null, isNative: true, failureReason: $"原生截图超时（请确认游戏截图键为「{nativeKey}」或在设置中切换为纯净窗口抓拍）");
                return;
            }
            // 本次原生截图未产出（如热键被改/被系统拦截），自动模式下本轮会话后续直接走极速窗口截屏
            _manualCaptureNativeDisabledForSession = true;
        }

        // 窗口区域截屏（模式 1 直接进入；模式 0 原生超时回退）
        bool ok = _previewCache.TryCaptureGameWindowCenter(
            _manualCaptureKey,
            out var savedFallback,
            string.IsNullOrEmpty(_manualCaptureSlotTag) ? null : _manualCaptureSlotTag,
            out var gdiReason);
        FinishManualCapture(ok, savedFallback, isNative: false, failureReason: gdiReason);
    }

    private void FinishManualCapture(bool ok, string? savedPath, bool isNative, string? failureReason = null)
    {
        string key = _manualCaptureKey;
        string category = _manualCaptureCategory;
        bool restoreHud = _manualCaptureHidHud;
        var cb = _manualCaptureCallback;

        _manualCapturePending = false;
        _manualCaptureNativeWaiting = false;
        _manualCaptureHidHud = false;
        _manualCaptureCallback = null;
        _manualCaptureExistingFiles.Clear();

        try
        {
            _cardImageIndex[key] = 0;
            _previewCache.ClearMemoryCache();
            if (ok) cb?.Invoke(savedPath);
            string prefix = string.IsNullOrEmpty(category) ? "已抓拍当前画面为封面" : $"已抓拍当前画面作为「{category}」封面";
            if (ok && isNative) prefix += "（纯游戏画面）";
            string failMsg = string.IsNullOrWhiteSpace(failureReason) ? "抓拍失败：未能获取到游戏画面" : $"抓拍失败：{failureReason}";
            SetToast(ok ? prefix : failMsg, !ok);
        }
        finally
        {
            if (restoreHud)
            {
                try { _gearsetSwitcher.RestoreHud(); } catch { }
            }
        }
    }

    // Penumbra 集合快捷切换：轻量缓存，避免每帧 IPC；点击展开下拉时强制刷新一次。
    private const double WardrobeCollectionCacheSeconds = 5.0;
    private IReadOnlyList<(Guid Id, string Name)> _wardrobeCollectionCache = Array.Empty<(Guid Id, string Name)>();
    private Guid _wardrobeCurrentCollectionId = Guid.Empty;
    private string _wardrobeCurrentCollectionName = string.Empty;
    private DateTime _wardrobeCollectionCacheUtc = DateTime.MinValue;

    /// <summary>供 Plugin.OnFrameworkUpdate 调用的衣橱轻量心跳。</summary>
    public void TickWardrobe()
    {
        // 窗口隐藏/关闭期间 Draw 不再执行：一旦主窗口已不是打开状态就立即落盘，仍打开时按 0.6s 防抖到点保存。
        if (_windowGeometrySavePending && !IsOpen) FlushPendingWindowGeometry();
        else FlushPendingWindowGeometryIfDue();
        ProcessPendingManualCapture();
        // 武器跨职业弹窗点了「切换到【目标职业】并预览」后，每帧检查职业是否已实际变化（≤8 秒）。
        ProcessPendingWeaponPreview();
    }

    private void EnsureWardrobeCollections()
    {
        _config.CharacterCards ??= new List<CharacterCard>();
        _config.ModNotes ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _config.RandomExcludedMods ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _config.FavoriteModDirs ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _config.WardrobeCategoryOrder ??= new List<string>();
        _config.PinnedModDirs ??= new List<string>();
        _config.PinnedPresetIds ??= new List<string>();
        _config.PreviewMetaTags ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _config.JobWeaponBindings ??= new Dictionary<uint, string>();
        _config.Presets ??= new List<ModPreset>();
    }

    private DateTime _lastGlaRacePollUtc = DateTime.MinValue;
    private string _cachedGlaRaceCode = string.Empty;

    private void RefreshWardrobeContext()
    {
        var jobs = _indexService.Jobs;
        uint jobId = 0;
        try { jobId = _objectTable?.LocalPlayer?.ClassJob.RowId ?? 0; } catch { jobId = 0; }
        _wardrobeCurrentJobId = jobId;
        var jn = jobs != null ? jobs.GetJobName(jobId) : string.Empty;
        if (string.IsNullOrWhiteSpace(jn) && jobId > 0) jn = GearsetSwitcherService.GetJobName(jobId);
        _wardrobeCurrentJobName = string.IsNullOrWhiteSpace(jn) ? "未知职业" : jn;
        _wardrobeCurrentJobAbbr = jobs?.GetAbbreviation(jobId) ?? string.Empty;
        _wardrobeCurrentRole = jobs?.GetRoleGroup(jobId) ?? string.Empty;

        var nowUtc = DateTime.UtcNow;
        if ((nowUtc - _lastGlaRacePollUtc).TotalMilliseconds >= 500)
        {
            _lastGlaRacePollUtc = nowUtc;
            _cachedGlaRaceCode = RaceCatalog.GetCurrentRaceCode(_appearance, _objectTable);
        }
        string liveRace = _cachedGlaRaceCode;
        if (string.IsNullOrWhiteSpace(liveRace))
        {
            try { liveRace = RaceCatalog.GetCurrentRaceCode(_objectTable); } catch { liveRace = string.Empty; }
        }
        if (_wardrobeRaceOverride.Length > 0 && liveRace.Length > 0
            && string.Equals(RaceCatalog.NormalizeRaceCode(liveRace), RaceCatalog.NormalizeRaceCode(_wardrobeRaceOverride), StringComparison.OrdinalIgnoreCase))
            _wardrobeRaceOverride = string.Empty;
        var code = _wardrobeRaceOverride.Length > 0 ? _wardrobeRaceOverride : liveRace;
        _wardrobeCurrentRaceCode = string.IsNullOrWhiteSpace(code) ? string.Empty : RaceCatalog.NormalizeRaceCode(code);
        _wardrobeCurrentRaceName = _wardrobeCurrentRaceCode.Length == 0 ? RaceCatalog.UnknownRaceName : RaceCatalog.GetRaceDisplayName(_wardrobeCurrentRaceCode);
    }

    private static WardrobeApplyScope? ScopeForCategory(string category)
    {
        if (!string.IsNullOrEmpty(category) && category[0] == '#')
            return WardrobeApplyScope.OutfitSet;
        return category switch
        {
            "套装" => WardrobeApplyScope.OutfitSet,
            "头部" => WardrobeApplyScope.Head,
            "上衣" => WardrobeApplyScope.Body,
            "手部" => WardrobeApplyScope.Hands,
            "下装" => WardrobeApplyScope.Legs,
            "脚部" => WardrobeApplyScope.Feet,
            "饰品" => WardrobeApplyScope.Accessories,
            "发型" => WardrobeApplyScope.Hair,
            "武器" => WardrobeApplyScope.Weapon,
            _ => null,
        };
    }

    private static string CardPreviewKey(string id) => "occard_" + id;

    // ===================== 主入口 =====================
    private void DrawWardrobe()
    {
        var now = DateTime.UtcNow;
        _wardrobeDt = Math.Clamp((float)(now - _wardrobeFrameUtc).TotalSeconds, 0.001f, 0.1f);
        _wardrobeFrameUtc = now;
        // 聚光灯目标矩形每帧由真实控件重新采样；当前步骤的目标不存在时不会残留上一帧/上一步的框。
        _guideTargetHasRect = false;

        EnsureWardrobeCollections();
        RefreshWardrobeContext();
        ProcessPendingWeaponPreview();
        bool isCustomTagCategory = !string.IsNullOrEmpty(_wardrobeCategory) && _wardrobeCategory[0] == '#';
        if (!isCustomTagCategory && !WardrobeMainCategories.Contains(_wardrobeCategory)) _wardrobeCategory = "我的搭配";
        if (_wardrobeCategory != "发型") _wardrobeRaceFilter = string.Empty;
        if (_wardrobeCategory != "武器") _wardrobeJobFilter = 0;

        ApplyWardrobeDockingOnce();

        DrawWardrobeToolbar();
        DrawWardrobeQuickTools();
        ImGui.Dummy(new Vector2(1f, 2f));
        DrawWardrobeCategoryBar();
        ImGui.Dummy(new Vector2(1f, 2f));

        if (_wardrobeCategory == "发型" || _wardrobeCategory == "武器") DrawWardrobeSubFilterBar();
        else if (IsBodyFilterCategory(_wardrobeCategory)) DrawWardrobeBodyFilterBar();
        if (_autoCapture.IsRunning) DrawWardrobeCaptureBanner();
        DrawWardrobeStatusBar();
        if (!_config.WardrobeInfoViewMode || _wardrobeCategory == "角色卡" || _wardrobeCategory == "我的搭配")
        {
            DrawWardrobeCardSizeBar();
        }
        ImGui.Dummy(new Vector2(1f, 2f));

        switch (_wardrobeCategory)
        {
            case "角色卡": DrawCharacterCardGallery(); break;
            case "我的搭配": DrawPresetGallery(); break;
            default: DrawModGallery(_wardrobeCategory); break;
        }
    }

    /// <summary>
    /// 只处理「竖版/宽屏」配置在外部发生变化时的尺寸同步；绝不在这里重新停靠窗口。
    /// 首次几何恢复/默认停靠由 MainWindow.InitializeWindowGeometryOnce() 一次性完成，切分类/切工作区不会调用本方法挪窗。
    /// </summary>
    private void ApplyWardrobeDockingOnce()
    {
        int state = _config.WardrobeCompactSidebar ? 1 : 0;
        if (_wardrobeLastSidebarState == state) return;
        _wardrobeLastSidebarState = state;
        ApplyWardrobeWindowGeometry(_config.WardrobeCompactSidebar, reposition: false, out _, out _);
    }

    /// <summary>
    /// 应用竖版 440×820 / 宽屏 1080×740 的预设尺寸（小于屏幕时夹到工作区内）。
    /// reposition=true 仅用于首次启动、恢复默认：默认靠右停靠；
    /// reposition=false 用于切换竖版/宽屏：保留当前位置，仅当新尺寸越过工作区右/下边缘时做最小限度回拉。
    /// </summary>
    private bool ApplyWardrobeWindowGeometry(bool compact, bool reposition, out Vector2 appliedPos, out Vector2 appliedSize)
    {
        appliedPos = Vector2.Zero;
        appliedSize = Vector2.Zero;
        if (!TryGetWindowWorkArea(out Vector2 vpPos, out Vector2 vpSize)) return false;
        float w = compact ? 440f : 1080f;
        float h = compact ? 820f : 740f;
        // 主窗口最小尺寸为 420×340；小屏时给工作区留 16px 边距，优先保证整窗不超出屏幕。
        float maxW = MathF.Max(420f, vpSize.X - 16f);
        float maxH = MathF.Max(340f, vpSize.Y - 16f);
        w = Math.Clamp(w, 420f, maxW);
        h = Math.Clamp(h, 340f, maxH);

        float x, y;
        if (reposition)
        {
            x = vpPos.X + MathF.Max(0f, vpSize.X - w - (compact ? 14f : 20f));
            y = vpPos.Y + MathF.Max(0f, (vpSize.Y - h) * 0.5f);
            ImGui.SetWindowPos(new Vector2(x, y));
        }
        else
        {
            Vector2 curPos = ImGui.GetWindowPos();
            x = curPos.X;
            y = curPos.Y;
            if (!float.IsFinite(x) || !float.IsFinite(y))
            {
                x = vpPos.X + MathF.Max(0f, vpSize.X - w - (compact ? 14f : 20f));
                y = vpPos.Y + MathF.Max(0f, (vpSize.Y - h) * 0.5f);
            }
            float newX = x, newY = y;
            float right = vpPos.X + vpSize.X;
            float bottom = vpPos.Y + vpSize.Y;
            // 仅当新尺寸超出当前屏幕右/下边缘时才回拉，回拉量刚好够贴边，不重置用户拖好的位置。
            if (x + w > right) newX = MathF.Max(vpPos.X, right - w);
            if (y + h > bottom) newY = MathF.Max(vpPos.Y, bottom - h);
            if (MathF.Abs(newX - x) > 0.01f || MathF.Abs(newY - y) > 0.01f)
            {
                x = newX;
                y = newY;
                ImGui.SetWindowPos(new Vector2(x, y));
            }
        }
        ImGui.SetWindowSize(new Vector2(w, h));
        appliedPos = new Vector2(x, y);
        appliedSize = new Vector2(w, h);
        return true;
    }

    private void SetWardrobeCompact(bool compact)
    {
        if (_config.WardrobeCompactSidebar == compact) return;
        _config.WardrobeCompactSidebar = compact;
        _wardrobeLastSidebarState = compact ? 1 : 0;
        // 切换竖版 / 宽屏时只调整预设宽高并保留当前位置（仅右/下越界时最小回拉），不再重置 SetWindowPos 到默认停靠点。
        bool applied = ApplyWardrobeWindowGeometry(compact, reposition: false, out Vector2 appliedPos, out Vector2 appliedSize);
        if (applied)
        {
            _config.MainWindowPosX = appliedPos.X;
            _config.MainWindowPosY = appliedPos.Y;
            _config.MainWindowWidth = appliedSize.X;
            _config.MainWindowHeight = appliedSize.Y;
            _windowGeometryLastPos = appliedPos;
            _windowGeometryLastSize = appliedSize;
        }
        else
        {
            _config.MainWindowWidth = compact ? 440f : 1080f;
            _config.MainWindowHeight = compact ? 820f : 740f;
        }
        _windowGeometrySavePending = false;
        _saveConfig();
        SetToast(compact ? "已切换为竖版侧边模式（保留当前位置）" : "已切换为宽屏大墙模式（保留当前位置）");
    }

}
