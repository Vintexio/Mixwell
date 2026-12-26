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

    // 手动抓拍延迟隐藏 UI 队列：先隐藏 Mixwell 窗口（及按配置隐藏游戏 HUD）约 180ms 等画面刷干净后再抓屏，绝不把 UI/右键菜单截进封面。
    private bool _manualCapturePending;
    private DateTime _manualCaptureAtUtc;
    private string _manualCaptureKey = string.Empty;
    private string _manualCaptureSlotTag = string.Empty;
    private string _manualCaptureCategory = string.Empty;
    private bool _manualCaptureHidHud;
    private bool _manualCaptureNativeWaiting;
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
        _manualCaptureExistingFiles.Clear();
        if (_config.AutoHideGameHudOnCapture)
        {
            try { _manualCaptureHidHud = _gearsetSwitcher.EnsureHudHidden(); } catch { _manualCaptureHidHud = false; }
        }
        _manualCaptureAtUtc = DateTime.UtcNow.AddMilliseconds(160);
        _manualCapturePending = true;
    }

    private void ProcessPendingManualCapture()
    {
        if (!_manualCapturePending) return;

        // 阶段 1：等游戏隐藏 HUD 渲染完成，触发 FF14 原生截图（不含任何 ImGui 插件窗口）
        if (!_manualCaptureNativeWaiting)
        {
            if (DateTime.UtcNow < _manualCaptureAtUtc) return;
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
            bool sent = PreviewCacheService.TriggerNativeFfxivScreenshot();
            if (sent && Directory.Exists(_manualCaptureScreenshotDir))
            {
                _manualCaptureNativeWaiting = true;
                _manualCaptureNativeDeadlineUtc = DateTime.UtcNow.AddMilliseconds(1400);
                return;
            }
        }
        else
        {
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
        }

        // 兜底：原生截图未在时限内产出（例如玩家改过截图热键）时回退窗口区域截屏
        bool ok = _previewCache.TryCaptureGameWindowCenter(
            _manualCaptureKey,
            out var savedFallback,
            string.IsNullOrEmpty(_manualCaptureSlotTag) ? null : _manualCaptureSlotTag);
        FinishManualCapture(ok, savedFallback, isNative: false);
    }

    private void FinishManualCapture(bool ok, string? savedPath, bool isNative)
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
            SetToast(ok ? prefix : "抓拍失败：未能获取到游戏画面", !ok);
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

    private static WardrobeApplyScope? ScopeForCategory(string category) => category switch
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
        if (!WardrobeMainCategories.Contains(_wardrobeCategory)) _wardrobeCategory = "我的搭配";
        if (_wardrobeCategory != "发型") _wardrobeRaceFilter = string.Empty;
        if (_wardrobeCategory != "武器") _wardrobeJobFilter = 0;

        ApplyWardrobeDockingOnce();

        DrawWardrobeToolbar();
        DrawWardrobeQuickTools();
        ImGui.Dummy(new Vector2(1f, 2f));
        DrawWardrobeCategoryBar();
        ImGui.Dummy(new Vector2(1f, 2f));

        if (_wardrobeCategory == "发型" || _wardrobeCategory == "武器") DrawWardrobeSubFilterBar();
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

    // ===================== 极简单行顶栏（搜索 + 排版 + 保存 + 设置） =====================
    private void DrawWardrobeToolbar()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        bool compact = _config.WardrobeCompactSidebar;
        const float btnH = 26f;
        const float gap = 5f;

        // 新手引导第 2 步（我的搭配）高亮的是「＋ 保存穿搭」真实按钮：竖版下也临时显示完整文案，方便用户对上号。
        bool fullSaveLabel = !compact || (_guideTourActive && _guideStep == 1);
        string saveLabel = fullSaveLabel ? "＋ 保存穿搭" : "＋保存";
        bool infoView = _config.WardrobeInfoViewMode;
        float wView = 40f;
        float wVert = 40f;
        float wWide = 40f;
        float wSave = _wardrobeCategory != "角色卡" ? ImGui.CalcTextSize(saveLabel).X + 16f : 0f;
        float wSettings = ImGui.CalcTextSize("设置").X + 16f;
        float wClear = _wardrobeSearch.Length > 0 ? 26f : 0f;

        float rightTotal = wView + gap + wVert + 2f + wWide + (wSave > 0f ? gap + wSave : 0f) + gap + wSettings;
        float searchW = MathF.Max(80f, availW - rightTotal - gap - (wClear > 0f ? wClear + 3f : 0f));

        string hint = _wardrobeCategory == "我的搭配" ? "搜索搭配 / 备注 / 职业..."
            : _wardrobeCategory == "角色卡" ? "搜索角色卡 / 备注 / 种族..."
            : "搜索 Mod / 备注 / 职业...";

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f, 4f));
        ImGui.SetNextItemWidth(searchW);
        ImGui.InputTextWithHint("##WardrobeSearch", hint, ref _wardrobeSearch, 80);

        if (wClear > 0f)
        {
            ImGui.SameLine(0f, 3f);
            using (UiTheme.PushPillButton(ButtonKind.Chip))
            {
                if (ImGui.Button("✕##WardrobeSearchClear", new Vector2(wClear, btnH))) _wardrobeSearch = string.Empty;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("清除搜索关键词");
        }

        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(infoView ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button((infoView ? "信息" : "画报") + "##WardrobeViewToggle", new Vector2(wView, btnH)))
            {
                _config.WardrobeInfoViewMode = !infoView;
                _saveConfig();
                SetToast(_config.WardrobeInfoViewMode ? "已切换为「基础信息」视图" : "已切换为「画报图片」视图");
            }
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(infoView
                ? "当前：基础信息视图（清晰显示完整名称、作者与部位）\n点击切换回「画报图片」视图"
                : "当前：画报图片视图（3:4 封面墙）\n点击切换为「基础信息」视图（适合未拍图的 Mod）");

        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(compact ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button("竖版##WardrobeVert", new Vector2(wVert, btnH))) SetWardrobeCompact(true);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("竖版侧边模式（2 列 3:4 竖卡，保留当前窗口位置）");

        ImGui.SameLine(0f, 2f);
        using (UiTheme.PushPillButton(!compact ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button("宽屏##WardrobeWide", new Vector2(wWide, btnH))) SetWardrobeCompact(false);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("宽屏大墙模式（多列竖卡，保留当前窗口位置）");

        if (wSave > 0f)
        {
            ImGui.SameLine(0f, gap);
            using (UiTheme.PushPillButton(ButtonKind.Primary))
            {
                if (ImGui.Button(saveLabel + "##WardrobeSaveOutfitBtn", new Vector2(wSave, btnH))) OpenSaveOutfitModal();
                RememberGuideTarget(1);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("把当前穿在身上的外观保存为「我的搭配」，可顺手绑定当前职业");
        }

        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("设置##WardrobeSettingsBtn", new Vector2(wSettings, btnH))) _openSettings();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("打开 Mixwell 设置：外观皮肤 / 自动换装 / Penumbra 集合 / 自动提权");
        ImGui.PopStyleVar();
    }

    // ===================== 常用快捷工具行 =====================
    // 真实可点的入口：兼容当前体型 / ✦ 精调 / 👠 高跟 / 外观 / 新手引导。
    // 同时它们也是聚光灯引导需要高亮的真实控件；目标矩形在各自控件绘制之后立刻记录。
    private void DrawWardrobeQuickTools()
    {
        const float btnH = 26f;
        const float gap = 6f;
        bool isModGallery = _wardrobeCategory != "我的搭配" && _wardrobeCategory != "角色卡";
        if (isModGallery)
        {
            ImGui.Checkbox("兼容当前体型##WardrobeBodyCompat", ref _wardrobeBodyCompatOnly);
            RememberGuideTarget(0);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("只显示兼容当前角色体型系的 Mod，避开跨系接缝裂缝。");
            ImGui.Dummy(new Vector2(1f, 1f));
        }

        using (UiTheme.PushPillButton(ButtonKind.Chip))
        {
            if (ImGui.Button("精调##WardrobeQuickFineTune", new Vector2(ImGui.CalcTextSize("精调").X + 24f, btnH)))
                _openFineTunePopup = true;
            RememberGuideTarget(2);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("精调：隐藏部位、7.0 双通道染色、眼镜与发色挑染、目标持久绑定");
        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(ButtonKind.Chip))
        {
            if (ImGui.Button("高跟##WardrobeQuickHeels", new Vector2(ImGui.CalcTextSize("高跟").X + 24f, btnH)))
                _openHeelPopup = true;
            RememberGuideTarget(3);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("SimpleHeels：三级自动调高跟与手动滑条，按鞋子记忆并随搭配保存");
        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(ButtonKind.Chip))
        {
            if (ImGui.Button("外观##WardrobeQuickAppearance", new Vector2(ImGui.CalcTextSize("外观").X + 24f, btnH)))
                _openAppearancePopup = true;
            RememberGuideTarget(6);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("外观：3 套皮肤 / 窗口透明度 / 卡片大小");
        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(_guideTourActive ? ButtonKind.ChipActive : ButtonKind.Secondary))
        {
            if (ImGui.Button("新手引导##WardrobeGuideBtn", new Vector2(ImGui.CalcTextSize("新手引导").X + 24f, btnH)))
                ToggleGuideTour();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(_guideTourActive ? "再点一次关闭新手引导" : "7 步交互式新手引导：跟着聚光灯认识真实按钮");
    }

    private void ComputeGalleryLayout(float availW, float gap, out int cols, out float cardW, out float cardH)
    {
        float targetW = Math.Clamp(_config.WardrobeCardWidth, 120f, 360f);
        float usableW = MathF.Max(120f, availW - 14f);
        cols = Math.Max(1, (int)MathF.Floor((usableW + gap) / (targetW + gap)));
        cardW = MathF.Max(110f, MathF.Floor((usableW - gap * (cols - 1)) / cols));
        cardH = MathF.Floor(cardW * 4f / 3f);
    }

    private void DrawWardrobeCardSizeBar()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        ComputeGalleryLayout(availW, 14f, out int cols, out _, out _);
        float cw = Math.Clamp(_config.WardrobeCardWidth, 120f, 360f);
        bool showReset = MathF.Abs(cw - 224f) > 1f;
        float resetW = showReset ? 42f : 0f;
        string colHint = $"{cols} 列";
        float hintW = ImGui.CalcTextSize(colHint).X + 6f;
        float labelW = ImGui.CalcTextSize("卡片大小").X + 8f;
        float sliderW = Math.Clamp(availW - labelW - hintW - resetW - 16f, 96f, 220f);

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6f, 2f));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.TextDim, "卡片大小");
        ImGui.SameLine(0f, 6f);
        ImGui.SetNextItemWidth(sliderW);
        if (ImGui.SliderFloat("##WardrobeCardSizeInline", ref cw, 120f, 360f, "%.0f px"))
        {
            _config.WardrobeCardWidth = Math.Clamp(cw, 120f, 360f);
            _saveConfig();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("拖动调节竖版与宽屏的画报卡片大小与每行列数（120 ~ 360 px）");
        ImGui.SameLine(0f, 6f);
        ImGui.TextDisabled(colHint);
        if (showReset)
        {
            ImGui.SameLine(0f, 6f);
            using (UiTheme.PushButton(ButtonKind.Chip))
            {
                if (ImGui.SmallButton("默认##ResetCardWInline"))
                {
                    _config.WardrobeCardWidth = 224f;
                    _saveConfig();
                }
            }
        }
        ImGui.PopStyleVar(2);
    }

    private void DrawWardrobeCaptureBanner()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.WithAlpha(UiTheme.SelectionBg, 0.72f));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 5f));
        ImGui.BeginChild("##WardrobeCapBanner", new Vector2(availW, 34f), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(UiTheme.Primary, "● 正在后台批量抓拍封面…");
        ImGui.SameLine(MathF.Max(160f, ImGui.GetContentRegionAvail().X - 76f));
        using (UiTheme.PushPillButton(ButtonKind.Danger))
        {
            if (ImGui.Button("暂停拍图##WardrobeStopCap", new Vector2(76f, 24f)))
            {
                _autoCapture.RequestPause();
                SetToast("正在暂停连拍并还原外观…");
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(1);
    }

    private void DrawWardrobeQuickRow()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        const float gap = 6f;
        const float btnH = 24f;

        if (_wardrobeCollectionCacheUtc == DateTime.MinValue || (DateTime.UtcNow - _wardrobeCollectionCacheUtc).TotalSeconds >= WardrobeCollectionCacheSeconds)
            RefreshWardrobeCollectionCache();

        string roleText = $"{_wardrobeCurrentJobName} · {_wardrobeCurrentRaceName}";
        float wRole = ImGui.CalcTextSize(roleText).X + 16f;
        float wFine = ImGui.CalcTextSize("✦ 精调").X + 18f;
        float wGuide = ImGui.CalcTextSize("新手引导").X + 18f;

        string currentName = string.IsNullOrWhiteSpace(_wardrobeCurrentCollectionName)
            ? (_modSource.IsAvailable ? "未选择" : "Penumbra 未连接")
            : _wardrobeCurrentCollectionName.Trim();
        const string prefix = "集合 ";
        const string suffix = " ▾";
        float maxButtonW = Math.Clamp(availW - wFine - wGuide - wRole - gap * 3f, 96f, 220f);
        float nameMaxW = MathF.Max(18f, maxButtonW - 20f - ImGui.CalcTextSize(prefix).X - ImGui.CalcTextSize(suffix).X);
        string label = prefix + FitTextToWidth(currentName, nameMaxW) + suffix;
        float wColl = Math.Clamp(ImGui.CalcTextSize(label).X + 18f, 92f, maxButtonW);

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f, 3f));
        bool clicked;
        using (UiTheme.PushPillButton(ButtonKind.Chip))
        {
            clicked = ImGui.Button(label + "##WardrobeCollectionSwitch", new Vector2(wColl, btnH));
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Penumbra 本地角色集合\n当前：" + currentName + "\n点击展开切换");
        if (clicked)
        {
            RefreshWardrobeCollectionCache();
            ImGui.OpenPopup("Penumbra 集合##WardrobeCollectionPopup");
        }
        DrawWardrobeCollectionPopup();

        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(_openFineTunePopup ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button("✦ 精调##WardrobeFineTuneBtn", new Vector2(wFine, btnH))) _openFineTunePopup = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("精调：染色、头盔/面罩/武器开关、7.0 眼镜与发型发色微调");

        ImGui.SameLine(0f, gap);
        using (UiTheme.PushPillButton(ButtonKind.Chip))
        {
            if (ImGui.Button("新手引导##WardrobeGuideBtn", new Vector2(wGuide, btnH))) ToggleGuideTour();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Mixwell 新手引导 · 功能速查");
        ImGui.PopStyleVar();

        // 右对齐柔和角色胶囊（职业 · 种族）
        float remainW = availW - wColl - wFine - wGuide - gap * 3f;
        if (remainW >= 64f)
        {
            string fittedRole = FitTextToWidth(roleText, remainW - 14f);
            Vector2 rsz = ImGui.CalcTextSize(fittedRole);
            float pillW = rsz.X + 14f;
            ImGui.SameLine();
            Vector2 sp = ImGui.GetCursorScreenPos();
            float rightX = sp.X + MathF.Max(0f, ImGui.GetContentRegionAvail().X - pillW);
            Vector2 p0 = new(rightX, sp.Y);
            Vector2 p1 = new(rightX + pillW, sp.Y + btnH);
            ImDrawListPtr dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p0, p1, UiTheme.U32(UiTheme.WithAlpha(UiTheme.PanelBg, 0.80f)), btnH * 0.5f);
            dl.AddRect(p0, p1, UiTheme.U32(UiTheme.WithAlpha(UiTheme.BorderSoft, 0.55f)), btnH * 0.5f, ImDrawFlags.RoundCornersAll, 1f);
            dl.AddText(new Vector2(p0.X + 7f, p0.Y + (btnH - rsz.Y) * 0.5f), UiTheme.U32(UiTheme.TextMuted), fittedRole);
            ImGui.Dummy(new Vector2(1f, btnH));
        }
    }

    /// <summary>按可用像素宽度截断文本并补省略号（按文本元素截取，不拆代理对）。</summary>
    private static string FitTextToWidth(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (ImGui.CalcTextSize(text).X <= maxWidth) return text;
        const string ellipsis = "…";
        if (ImGui.CalcTextSize(ellipsis).X > maxWidth) return string.Empty;
        var info = new StringInfo(text);
        for (int take = info.LengthInTextElements - 1; take >= 1; take--)
        {
            var candidate = info.SubstringByTextElements(0, take) + ellipsis;
            if (ImGui.CalcTextSize(candidate).X <= maxWidth) return candidate;
        }
        return ellipsis;
    }

    /// <summary>刷新集合列表与当前集合的轻量缓存（仅在缓存过期、打开下拉或手动刷新时调用，绝不每帧 IPC）。</summary>
    private void RefreshWardrobeCollectionCache()
    {
        _wardrobeCollectionCacheUtc = DateTime.UtcNow;
        try
        {
            _wardrobeCollectionCache = _modSource.IsAvailable
                ? _modSource.GetCollections()
                : Array.Empty<(Guid Id, string Name)>();
        }
        catch
        {
            _wardrobeCollectionCache = Array.Empty<(Guid Id, string Name)>();
        }
        try
        {
            var current = _modSource.IsAvailable ? _modSource.GetCurrentCollection() : null;
            _wardrobeCurrentCollectionId = current.HasValue ? current.Value.Id : Guid.Empty;
            _wardrobeCurrentCollectionName = current.HasValue ? (current.Value.Name ?? string.Empty) : string.Empty;
        }
        catch
        {
            _wardrobeCurrentCollectionId = Guid.Empty;
            _wardrobeCurrentCollectionName = string.Empty;
        }
        try
        {
            _wardrobePassiveIssue = _wardrobe.DiagnoseCurrentEnabledClothingIssues();
        }
        catch { /* 忽略被动诊断异常 */ }
    }

    private void DrawWardrobeCollectionPopup()
    {
        PushWardrobePopupStyle(14f, 12f);
        if (ImGui.BeginPopup("Penumbra 集合##WardrobeCollectionPopup", WardrobePopupFlags))
        {
            ImGui.TextColored(UiTheme.Primary, "✦ Penumbra 集合");
            ImGui.SameLine();
            if (ImGui.SmallButton("刷新##WardrobeCollectionRefresh")) RefreshWardrobeCollectionCache();
            ImGui.Dummy(new Vector2(1f, 2f));

            if (!_modSource.IsAvailable)
            {
                ImGui.TextDisabled("Penumbra 未连接，无法读取集合列表。");
            }
            else
            {
                var collections = _wardrobeCollectionCache;
                if (collections.Count == 0)
                {
                    ImGui.TextDisabled("没有可用的 Penumbra 集合。");
                }
                else
                {
                    const float listWidth = 250f;
                    float listHeight = MathF.Min(collections.Count, 11) * 24f + 8f;
                    Guid? pendingId = null;
                    string pendingName = string.Empty;
                    ImGui.BeginChild("##WardrobeCollectionList", new Vector2(listWidth, listHeight), false, ImGuiWindowFlags.NoSavedSettings);
                    foreach (var (id, rawName) in collections)
                    {
                        var name = string.IsNullOrWhiteSpace(rawName) ? "（未命名集合）" : rawName.Trim();
                        bool isCurrent = _wardrobeCurrentCollectionId != Guid.Empty && _wardrobeCurrentCollectionId == id;
                        ImGui.PushID(id.ToString("N"));
                        if (ImGui.Selectable((isCurrent ? "● " : "    ") + FitTextToWidth(name, listWidth - 44f), isCurrent))
                        {
                            pendingId = id;
                            pendingName = name;
                        }
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(isCurrent ? name + "\n（当前集合）" : name);
                        ImGui.PopID();
                    }
                    ImGui.EndChild();

                    if (pendingId.HasValue)
                    {
                        if (_modSource.TrySetLocalPlayerCollection(pendingId.Value))
                        {
                            _wardrobeCurrentCollectionId = pendingId.Value;
                            _wardrobeCurrentCollectionName = pendingName;
                            _wardrobeCollectionCacheUtc = DateTime.UtcNow;
                            _indexService.RefreshLivePenumbraStatesAndConflicts();
                            SetToast($"已切换 Penumbra 集合为「{pendingName}」");
                            ImGui.CloseCurrentPopup();
                        }
                        else
                        {
                            SetToast($"切换 Penumbra 集合「{pendingName}」失败，请查看日志", true);
                        }
                    }
                }
            }
            ImGui.EndPopup();
        }
        PopWardrobePopupStyle();
    }

    // ===================== 主分类胶囊栏 =====================
    private List<string> GetOrderedCategories()
    {
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (_config.WardrobeCategoryOrder != null)
        {
            foreach (var cat in _config.WardrobeCategoryOrder)
            {
                if (string.IsNullOrEmpty(cat) || !WardrobeMainCategories.Contains(cat) || !seen.Add(cat)) continue;
                ordered.Add(cat);
            }
        }
        foreach (var cat in WardrobeMainCategories)
        {
            if (seen.Add(cat)) ordered.Add(cat);
        }
        return ordered;
    }

    private void MoveWardrobeCategory(int fromIndex, int toIndex)
    {
        var ordered = GetOrderedCategories();
        if (fromIndex < 0 || fromIndex >= ordered.Count) return;
        toIndex = Math.Clamp(toIndex, 0, ordered.Count - 1);
        if (fromIndex == toIndex) return;
        string moved = ordered[fromIndex];
        ordered.RemoveAt(fromIndex);
        ordered.Insert(toIndex, moved);
        _config.WardrobeCategoryOrder = ordered;
        _saveConfig();
    }

    private void DrawWardrobeCategoryBar()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        float x = 0f, y = 0f;
        float rowH = 26f, gap = 5f;
        Vector2 start = ImGui.GetCursorScreenPos();
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        var orderedCategories = GetOrderedCategories();

        for (int idx = 0; idx < orderedCategories.Count; idx++)
        {
            string cat = orderedCategories[idx];
            string label = cat == "⭐ 收藏" ? "收藏" : cat;
            bool active = _wardrobeCategory == cat;
            string drawLabel = cat == "⭐ 收藏" ? (active ? "★ 收藏" : "☆ 收藏") : label;
            float tw = ImGui.CalcTextSize(drawLabel).X;
            float w = tw + 22f;
            if (x > 0f && x + w > availW) { x = 0f; y += rowH + gap; }
            Vector2 p = new(start.X + x, start.Y + y);
            Vector2 sz = new(w, rowH);
            ImGui.SetCursorScreenPos(p);
            ImGui.PushID("wcat_" + cat);
            ImGui.InvisibleButton("##hit", sz);
            if (_guideTourActive && _guideStep == 4 && cat == "角色卡")
            {
                // 第 5 步（角色卡 & 身材联动）高亮角色卡分类胶囊这个真实控件。
                _guideTargetMin = ImGui.GetItemRectMin();
                _guideTargetMax = ImGui.GetItemRectMax();
                _guideTargetHasRect = true;
            }
            bool hovered = ImGui.IsItemHovered();
            bool clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

            // 拖拽换位：payload 标记类型，源索引记在 _dragCategoryIndex（下一帧按新顺序重绘）。
            if (ImGui.BeginDragDropSource(ImGuiDragDropFlags.SourceAllowNullId))
            {
                _dragCategoryIndex = idx;
                ImGui.SetDragDropPayload("MIXWELL_CAT", new byte[] { 1 }, 0); // 非空标记：ImGui 的 IsDataType 要求 DataSize > 0
                ImGui.TextUnformatted(drawLabel);
                ImGui.EndDragDropSource();
            }
            if (ImGui.BeginDragDropTarget())
            {
                var acceptedPayload = ImGui.AcceptDragDropPayload("MIXWELL_CAT");
                if (!acceptedPayload.IsNull)
                {
                    int fromIndex = _dragCategoryIndex;
                    if (fromIndex >= 0 && fromIndex < orderedCategories.Count && fromIndex != idx)
                        MoveWardrobeCategory(fromIndex, idx);
                }
                ImGui.EndDragDropTarget();
            }

            // 右键调整菜单：每个胶囊使用带分类名后缀的唯一弹窗 ID，并与 EndPopup 严格成对。
            if (ImGui.BeginPopupContextItem("##catOrder_" + cat))
            {
                if (ImGui.MenuItem("⏮ 移到最前##catMoveFirst", string.Empty, false, idx > 0)) MoveWardrobeCategory(idx, 0);
                if (ImGui.MenuItem("← 左移一格##catMoveLeft", string.Empty, false, idx > 0)) MoveWardrobeCategory(idx, idx - 1);
                if (ImGui.MenuItem("→ 右移一格##catMoveRight", string.Empty, false, idx < orderedCategories.Count - 1)) MoveWardrobeCategory(idx, idx + 1);
                if (ImGui.MenuItem("恢复默认顺序##catOrderReset"))
                {
                    _config.WardrobeCategoryOrder ??= new List<string>();
                    _config.WardrobeCategoryOrder.Clear();
                    _saveConfig();
                }
                ImGui.EndPopup();
            }

            float radius = rowH * 0.5f;
            if (active)
            {
                dl.AddRectFilled(p - new Vector2(1.5f, 1.5f), p + sz + new Vector2(1.5f, 1.5f), UiTheme.U32(UiTheme.WithAlpha(UiTheme.Primary, 0.16f)), radius + 1.5f);
                dl.AddRectFilled(p, p + sz, UiTheme.U32(UiTheme.Primary), radius);
            }
            else
            {
                uint bg = hovered ? UiTheme.U32(UiTheme.ChipHover) : UiTheme.U32(UiTheme.WithAlpha(UiTheme.ChipBg, 0.72f));
                dl.AddRectFilled(p, p + sz, bg, radius);
                dl.AddRect(p + new Vector2(0.5f, 0.5f), p + sz - new Vector2(0.5f, 0.5f), UiTheme.U32(UiTheme.WithAlpha(hovered ? UiTheme.Primary : UiTheme.BorderSoft, hovered ? 0.55f : 0.45f)), radius, ImDrawFlags.RoundCornersAll, 1f);
            }
            uint fg = active ? UiTheme.U32(UiTheme.OnAccent) : UiTheme.U32(hovered ? UiTheme.Text : UiTheme.TextMuted);
            Vector2 ts = ImGui.CalcTextSize(drawLabel);
            dl.AddText(new Vector2(p.X + (w - ts.X) * 0.5f, p.Y + (rowH - ts.Y) * 0.5f), fg, drawLabel);
            if (hovered && clicked)
            {
                if (_wardrobeCategory != cat)
                {
                    _wardrobeCategory = cat;
                    // 切换其他分类页时自动收起旧 Mod 的子选项浮窗，避免残留。
                    _subOptionOpen = false;
                }
            }
            ImGui.PopID();
            x += w + gap;
        }
        float totalH = y + rowH;
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(1f, totalH));
    }

    // ===================== 分类 / 搜索筛选 =====================
    private List<ModEntry> GetModsInCategory(string category, bool applySearch)
    {
        var result = new List<ModEntry>();
        var mods = _indexService.GetSnapshot();
        if (mods == null) return result;
        foreach (var mod in mods)
        {
            if (mod == null || string.IsNullOrWhiteSpace(mod.DirectoryName)) continue;
            if (!ModMatchesCategory(mod, category)) continue;
            if (applySearch && !ModMatchesSearch(mod)) continue;
            result.Add(mod);
        }
        return result;
    }

    private static bool ModMatchesCategory(ModEntry mod, string category)
    {
        if (category == "⭐ 收藏") return true;
        return mod.Categories != null && mod.Categories.Contains(category);
    }

    private List<ModEntry> GetFilteredMods(string category)
    {
        var list = GetModsInCategory(category, true);
        if (category == "⭐ 收藏")
        {
            var fav = _config.FavoriteModDirs;
            list = list.Where(m => fav.Contains(m.DirectoryName)).ToList();
        }
        if (category == "发型" && _wardrobeRaceFilter.Length > 0)
        {
            string wanted = RaceCatalog.NormalizeRaceCode(_wardrobeRaceFilter);
            list = list.Where(m => HairSupportsRace(m, wanted)).ToList();
        }
        if (category == "武器" && _wardrobeJobFilter != 0)
        {
            uint job = _wardrobeJobFilter;
            list = list.Where(m => WeaponSupportsJob(m, job)).ToList();
        }
        if (_wardrobeBodyCompatOnly)
        {
            string activeFamily = _wardrobe.GetCurrentActiveBodyFamily();
            if (!string.Equals(activeFamily, "Unknown", StringComparison.OrdinalIgnoreCase))
                list = list.Where(m => _wardrobe.IsModCompatibleWithBodyFamily(m, activeFamily)).ToList();
        }

        // 统一排序：置顶永远最前（按 PinnedModDirs 的索引升序），其余按排序模式排列。
        var pinnedDirs = _config.PinnedModDirs;
        int PinnedRank(ModEntry mod)
        {
            int pinnedIndex = GetPinnedIndex(pinnedDirs, mod.DirectoryName);
            return pinnedIndex >= 0 ? pinnedIndex : int.MaxValue;
        }
        switch (_config.WardrobeSortMode)
        {
            case 1:
                return list.OrderBy(PinnedRank).ThenByDescending(m => m.LastWriteTimeUtc).ToList();
            case 2:
                return list.OrderBy(PinnedRank).ThenBy(m => (m.DisplayName ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase).ToList();
            default:
                var favorites = _config.FavoriteModDirs;
                return list.OrderBy(PinnedRank)
                    .ThenBy(m => favorites != null && favorites.Contains(m.DirectoryName) ? 0 : 1)
                    .ToList();
        }
    }

    private static int GetPinnedIndex(IReadOnlyList<string>? pinned, string? key)
    {
        if (pinned == null || string.IsNullOrWhiteSpace(key)) return -1;
        for (int i = 0; i < pinned.Count; i++)
        {
            string? item = pinned[i];
            if (!string.IsNullOrWhiteSpace(item) && string.Equals(item, key, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    private bool IsModPinned(ModEntry mod)
        => mod != null && GetPinnedIndex(_config.PinnedModDirs, mod.DirectoryName) >= 0;

    private bool IsModWornInCategory(ModEntry mod, string category)
    {
        if (mod == null) return false;
        var scope = ScopeForCategory(category);
        if (scope.HasValue)
        {
            return _wardrobe.ActiveTemporaryMods.TryGetValue(scope.Value, out var activeDir)
                && string.Equals(activeDir, mod.DirectoryName, StringComparison.OrdinalIgnoreCase);
        }
        foreach (var kv in _wardrobe.ActiveTemporaryMods)
        {
            if (string.Equals(kv.Value, mod.DirectoryName, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool HairSupportsRace(ModEntry mod, string normalizedRace)
    {
        if (mod.HairIdsByRace == null || mod.HairIdsByRace.Count == 0) return true;
        foreach (var kv in mod.HairIdsByRace)
        {
            if (kv.Value == null || kv.Value.Count == 0) continue;
            if (string.Equals(RaceCatalog.NormalizeRaceCode(kv.Key), normalizedRace, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool WeaponSupportsJob(ModEntry mod, uint jobId)
    {
        if (mod.WeaponJobIds == null || mod.WeaponJobIds.Count == 0) return true;
        return mod.WeaponJobIds.Contains(jobId);
    }

    private static string GetModNote(Configuration config, ModEntry mod)
        => config.ModNotes != null && config.ModNotes.TryGetValue(mod.DirectoryName, out var n) ? (n ?? string.Empty) : string.Empty;

    private List<uint> GetBoundJobsOfMod(ModEntry mod)
    {
        var list = new List<uint>();
        if (_config.JobWeaponBindings == null) return list;
        foreach (var kv in _config.JobWeaponBindings)
            if (string.Equals(kv.Value, mod.DirectoryName, StringComparison.OrdinalIgnoreCase)) list.Add(kv.Key);
        return list;
    }

    private void DrawWardrobeSubFilterBar()
    {
        var jobs = _indexService.Jobs;
        if (_wardrobeCategory == "发型")
        {
            var allHair = GetModsInCategory("发型", false);
            var raceCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in allHair)
            {
                if (m.HairIdsByRace == null) continue;
                foreach (var kv in m.HairIdsByRace)
                {
                    if (kv.Value == null || kv.Value.Count == 0) continue;
                    var rc = RaceCatalog.NormalizeRaceCode(kv.Key);
                    raceCounts[rc] = raceCounts.TryGetValue(rc, out var c) ? c + 1 : 1;
                }
            }
            string cur = RaceCatalog.NormalizeRaceCode(_wardrobeCurrentRaceCode);
            var defaultOrdered = new List<(string Code, string Name, int Count)>();
            if (raceCounts.Count > 0)
            {
                if (cur.Length > 0 && raceCounts.TryGetValue(cur, out var curCount))
                    defaultOrdered.Add((cur, RaceCatalog.GetRaceDisplayName(cur), curCount));
                foreach (var kv in raceCounts.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal))
                {
                    if (string.Equals(kv.Key, cur, StringComparison.OrdinalIgnoreCase)) continue;
                    defaultOrdered.Add((kv.Key, RaceCatalog.GetRaceDisplayName(kv.Key), kv.Value));
                }
            }
            var ordered = ApplyCustomSubFilterOrder(
                defaultOrdered,
                _config.HairRaceFilterOrder,
                x => x.Code,
                StringComparer.OrdinalIgnoreCase);

            float barH = ImGui.GetFrameHeight() + 14f;
            if (ImGui.BeginChild("##SubFilterHScroll_Hair", new Vector2(ImGui.GetContentRegionAvail().X, barH), false, ImGuiWindowFlags.HorizontalScrollbar))
            {
                ScrollSubFilterHorizontallyOnWheel();
                DrawFilterCapsule("全部 (" + allHair.Count + ")", _wardrobeRaceFilter.Length == 0, () => _wardrobeRaceFilter = string.Empty, "显示全部种族可用的发型（滚轮可左右滑动）", "all");
                for (int i = 0; i < ordered.Count; i++)
                {
                    var item = ordered[i];
                    bool isCur = cur.Length > 0 && string.Equals(item.Code, cur, StringComparison.OrdinalIgnoreCase);
                    string label = isCur ? "★ " + item.Name + " (" + item.Count + ")" : item.Name + " (" + item.Count + ")";
                    string code = item.Code;
                    DrawSortableFilterCapsule(
                        i,
                        ordered.Count,
                        label,
                        string.Equals(_wardrobeRaceFilter, code, StringComparison.OrdinalIgnoreCase),
                        () => _wardrobeRaceFilter = code,
                        (isCur ? "当前角色的种族：" + item.Name + "（" + code + "）" : "只看适配 " + item.Name + " 的发型") + "\n可拖拽或右键调整排序，滚轮可左右滑动",
                        "race_" + code,
                        "MIXWELL_RACE",
                        (fromIdx, toIdx) =>
                        {
                            _config.HairRaceFilterOrder = ReorderSubFilterKeys(ordered.Select(x => x.Code).ToList(), fromIdx, toIdx);
                            _saveConfig();
                        },
                        () =>
                        {
                            _config.HairRaceFilterOrder ??= new List<string>();
                            _config.HairRaceFilterOrder.Clear();
                            _saveConfig();
                        });
                }
            }
            ImGui.EndChild();
            if (raceCounts.Count == 0) ImGui.TextDisabled("库中暂无带种族信息的发型 Mod。");
            ImGui.Dummy(new Vector2(1f, 1f));
        }
        else if (_wardrobeCategory == "武器")
        {
            var allWeapons = GetModsInCategory("武器", false);
            var jobCounts = new Dictionary<uint, int>();
            foreach (var m in allWeapons)
            {
                if (m.WeaponJobIds == null) continue;
                foreach (var j in m.WeaponJobIds)
                {
                    if (j == 0) continue;
                    jobCounts[j] = jobCounts.TryGetValue(j, out var c) ? c + 1 : 1;
                }
            }
            uint curJob = _wardrobeCurrentJobId;
            var defaultOrdered = new List<(uint Job, string Name, int Count)>();
            if (curJob != 0 && jobCounts.TryGetValue(curJob, out var curCount))
                defaultOrdered.Add((curJob, _wardrobeCurrentJobName, curCount));
            foreach (var kv in jobCounts.OrderByDescending(k => k.Value).ThenBy(k => k.Key))
            {
                if (kv.Key == curJob) continue;
                defaultOrdered.Add((kv.Key, jobs != null ? jobs.GetJobName(kv.Key) : kv.Key.ToString(), kv.Value));
            }
            var ordered = ApplyCustomSubFilterOrder(
                defaultOrdered,
                _config.WeaponJobFilterOrder,
                x => x.Job,
                EqualityComparer<uint>.Default);

            float barH = ImGui.GetFrameHeight() + 14f;
            if (ImGui.BeginChild("##SubFilterHScroll_Weapon", new Vector2(ImGui.GetContentRegionAvail().X, barH), false, ImGuiWindowFlags.HorizontalScrollbar))
            {
                ScrollSubFilterHorizontallyOnWheel();
                DrawFilterCapsule("全部 (" + allWeapons.Count + ")", _wardrobeJobFilter == 0, () => _wardrobeJobFilter = 0, "显示全部职业的武器（滚轮可左右滑动）", "all");
                for (int i = 0; i < ordered.Count; i++)
                {
                    var item = ordered[i];
                    bool isCur = curJob != 0 && item.Job == curJob;
                    string label = isCur ? "★ " + item.Name + " (" + item.Count + ")" : item.Name + " (" + item.Count + ")";
                    uint job = item.Job;
                    DrawSortableFilterCapsule(
                        i,
                        ordered.Count,
                        label,
                        _wardrobeJobFilter == job,
                        () => _wardrobeJobFilter = job,
                        (isCur ? "当前角色的职业：" + item.Name : "只看 " + item.Name + " 的武器") + "\n可拖拽或右键调整排序，滚轮可左右滑动",
                        "job_" + job,
                        "MIXWELL_JOB",
                        (fromIdx, toIdx) =>
                        {
                            _config.WeaponJobFilterOrder = ReorderSubFilterKeys(ordered.Select(x => x.Job).ToList(), fromIdx, toIdx);
                            _saveConfig();
                        },
                        () =>
                        {
                            _config.WeaponJobFilterOrder ??= new List<uint>();
                            _config.WeaponJobFilterOrder.Clear();
                            _saveConfig();
                        });
                }
            }
            ImGui.EndChild();
            if (ordered.Count == 0) ImGui.TextDisabled("库中暂无带职业信息的武器 Mod。");
            ImGui.Dummy(new Vector2(1f, 0f));

            if (curJob != 0 && _wardrobe.ActiveTemporaryMods.TryGetValue(WardrobeApplyScope.Weapon, out var activeWeaponDir) && !string.IsNullOrWhiteSpace(activeWeaponDir))
            {
                var activeWeapon = _indexService.GetSnapshot()?.FirstOrDefault(m => string.Equals(m.DirectoryName, activeWeaponDir, StringComparison.OrdinalIgnoreCase));
                bool boundToCur = _config.JobWeaponBindings.TryGetValue(curJob, out var boundDir) && string.Equals(boundDir, activeWeaponDir, StringComparison.OrdinalIgnoreCase);
                if (boundToCur)
                {
                    ImGui.TextColored(UiTheme.Emerald, "✓ 手上这把「" + (activeWeapon?.DisplayName ?? activeWeaponDir) + "」已绑定给 " + _wardrobeCurrentJobName);
                }
                else
                {
                    using (UiTheme.PushButton(ButtonKind.Primary))
                    {
                        if (ImGui.Button("绑定当前职业##BindCurWeapon_" + curJob, new Vector2(0f, 0f)))
                        {
                            bool ok = _wardrobe.BindWeaponToJob(curJob, activeWeaponDir, out var fb);
                            SetToast(fb, !ok);
                        }
                    }
                    ImGui.SameLine();
                    ImGui.TextDisabled("把这把武器固定为「" + _wardrobeCurrentJobName + "」的默认武器");
                }
            }
        }
    }

    private static List<TItem> ApplyCustomSubFilterOrder<TItem, TKey>(
        List<TItem> defaultOrdered,
        List<TKey>? customOrder,
        Func<TItem, TKey> keySelector,
        IEqualityComparer<TKey> comparer) where TKey : notnull
    {
        if (customOrder == null || customOrder.Count == 0 || defaultOrdered.Count <= 1)
            return defaultOrdered;

        var byKey = new Dictionary<TKey, TItem>(comparer);
        foreach (var item in defaultOrdered)
            byKey.TryAdd(keySelector(item), item);

        var result = new List<TItem>(defaultOrdered.Count);
        var added = new HashSet<TKey>(comparer);
        foreach (var k in customOrder)
        {
            if (byKey.TryGetValue(k, out var item) && added.Add(k))
                result.Add(item);
        }
        foreach (var item in defaultOrdered)
        {
            if (added.Add(keySelector(item)))
                result.Add(item);
        }
        return result;
    }

    private static List<TKey> ReorderSubFilterKeys<TKey>(List<TKey> keys, int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= keys.Count) return keys;
        toIndex = Math.Clamp(toIndex, 0, keys.Count - 1);
        if (fromIndex == toIndex) return keys;
        var moved = keys[fromIndex];
        keys.RemoveAt(fromIndex);
        keys.Insert(toIndex, moved);
        return keys;
    }

    private static void ScrollSubFilterHorizontallyOnWheel()
    {
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && MathF.Abs(ImGui.GetIO().MouseWheel) > 0.01f)
        {
            float nextX = Math.Clamp(ImGui.GetScrollX() - ImGui.GetIO().MouseWheel * 48f, 0f, ImGui.GetScrollMaxX());
            ImGui.SetScrollX(nextX);
        }
    }

    private void DrawFilterCapsule(string label, bool active, Action onClick, string tooltip, string idSuffix = "")
    {
        using (UiTheme.PushPillButton(active ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button(label + "##wfilter_" + idSuffix, new Vector2(0f, 0f))) onClick();
        }
        if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(tooltip)) ImGui.SetTooltip(tooltip);
        ImGui.SameLine(0f, 5f);
    }

    private void DrawSortableFilterCapsule(
        int index,
        int totalCount,
        string label,
        bool active,
        Action onClick,
        string tooltip,
        string idSuffix,
        string dragType,
        Action<int, int> onMove,
        Action onReset)
    {
        using (UiTheme.PushPillButton(active ? ButtonKind.ChipActive : ButtonKind.Chip))
        {
            if (ImGui.Button(label + "##wfilter_" + idSuffix, new Vector2(0f, 0f))) onClick();
        }
        if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(tooltip)) ImGui.SetTooltip(tooltip);

        if (ImGui.BeginDragDropSource(ImGuiDragDropFlags.SourceAllowNullId))
        {
            _dragSubFilterIndex = index;
            ImGui.SetDragDropPayload(dragType, new byte[] { 1 }, 0);
            ImGui.TextUnformatted(label);
            ImGui.EndDragDropSource();
        }
        if (ImGui.BeginDragDropTarget())
        {
            var payload = ImGui.AcceptDragDropPayload(dragType);
            if (!payload.IsNull && _dragSubFilterIndex >= 0 && _dragSubFilterIndex < totalCount && _dragSubFilterIndex != index)
                onMove(_dragSubFilterIndex, index);
            ImGui.EndDragDropTarget();
        }

        if (ImGui.BeginPopupContextItem("##subFilterOrder_" + idSuffix))
        {
            if (ImGui.MenuItem("⏮ 移到最前##subFirst_" + idSuffix, string.Empty, false, index > 0)) onMove(index, 0);
            if (ImGui.MenuItem("← 左移一格##subLeft_" + idSuffix, string.Empty, false, index > 0)) onMove(index, index - 1);
            if (ImGui.MenuItem("→ 右移一格##subRight_" + idSuffix, string.Empty, false, index < totalCount - 1)) onMove(index, index + 1);
            if (ImGui.MenuItem("恢复默认顺序##subReset_" + idSuffix)) onReset();
            ImGui.EndPopup();
        }

        ImGui.SameLine(0f, 5f);
    }

    // ===================== 搜索框 =====================
    private string GetWardrobeSortLabel() => _config.WardrobeSortMode switch
    {
        1 => "排序：最新 ▾",
        2 => "排序：名称 ▾",
        _ => "排序：默认 ▾",
    };

    private void DrawWardrobeSearchRow()
    {
        float availW = ImGui.GetContentRegionAvail().X;
        bool isModGallery = _wardrobeCategory != "我的搭配" && _wardrobeCategory != "角色卡";
        bool showSort = _wardrobeCategory != "角色卡";
        const string compatLabel = "兼容当前体型##WardrobeBodyCompat";
        float itemSpacing = ImGui.GetStyle().ItemSpacing.X;
        float framePadX = ImGui.GetStyle().FramePadding.X;
        float framePadY = ImGui.GetStyle().FramePadding.Y;
        string sortLabel = GetWardrobeSortLabel();
        float sortPadX = _config.WardrobeCompactSidebar ? 5f : framePadX;
        float sortBtnW = ImGui.CalcTextSize(sortLabel).X + sortPadX * 2f;
        float clearBtnW = _wardrobeSearch.Length > 0 ? ImGui.CalcTextSize("清除").X + framePadX * 2f : 0f;
        float compatW = isModGallery ? ImGui.CalcTextSize("兼容当前体型").X + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X : 0f;
        // 同一行里跟在别的控件后面的按钮，需要额外占一个 ItemSpacing。
        float clearReserveW = clearBtnW > 0f ? clearBtnW + itemSpacing : 0f;
        float sortReserveW = showSort ? sortBtnW + itemSpacing : 0f;
        float compatReserveW = compatW > 0f ? compatW + itemSpacing : 0f;

        // 搜索框与排序开关始终留在第一行；竖版空间不够时优先把「兼容当前体型」折行，
        // 仍不够再让清除依次折到下一行并紧凑并排，避免按钮挤出侧栏。
        float minSearchW = MathF.Min(70f, MathF.Max(1f, availW - sortReserveW));
        float rowReservedW = sortReserveW;
        bool wrapClear = clearReserveW > 0f && availW < minSearchW + rowReservedW + clearReserveW;
        if (clearReserveW > 0f && !wrapClear) rowReservedW += clearReserveW;
        bool wrapCompat = compatReserveW > 0f && availW < minSearchW + rowReservedW + compatReserveW;
        if (compatReserveW > 0f && !wrapCompat) rowReservedW += compatReserveW;

        float desiredSearchW = MathF.Min(availW, _config.WardrobeCompactSidebar ? availW : 340f);
        float searchW = MathF.Min(desiredSearchW, MathF.Max(minSearchW, availW - rowReservedW));

        void DrawSearchClear()
        {
            using (UiTheme.PushPillButton(ButtonKind.Chip))
            {
                if (ImGui.Button("清除##WardrobeSearchClear")) _wardrobeSearch = string.Empty;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("清除搜索关键词");
        }

        void DrawCompatCheckbox()
        {
            ImGui.Checkbox(compatLabel, ref _wardrobeBodyCompatOnly);
            if (ImGui.IsItemHovered())
            {
                string tip = "自动检测你当前启用的底模，只显示同底座兼容或通用/多体型的 Mod（比如 Bibo+/YAB/Lavabod/Eve 同系放行），避免混搭出现接缝裂缝。";
                if (_wardrobeBodyCompatOnly)
                {
                    string activeFamily = _wardrobe.GetCurrentActiveBodyFamily();
                    tip += string.Equals(activeFamily, "Unknown", StringComparison.OrdinalIgnoreCase)
                        ? "\n当前未检测到特定底模，暂不过滤。"
                        : "\n当前底模家族：" + activeFamily;
                }
                ImGui.SetTooltip(tip);
            }
        }

        ImGui.SetNextItemWidth(searchW);
        string hint = _wardrobeCategory == "我的搭配" ? "搜索套装名称 / 备注 / 绑定职业..."
            : _wardrobeCategory == "角色卡" ? "搜索角色卡名称 / 备注 / 种族..."
            : "搜索 Mod 名称 / 文件夹 / 备注 / 职业...";
        ImGui.InputTextWithHint("##WardrobeSearch", hint, ref _wardrobeSearch, 80);
        if (_wardrobeSearch.Length > 0 && !wrapClear)
        {
            ImGui.SameLine();
            DrawSearchClear();
        }
        if (showSort)
        {
            ImGui.SameLine();
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(sortPadX, framePadY));
            using (UiTheme.PushPillButton(ButtonKind.Chip))
            {
                if (ImGui.Button(sortLabel + "##WardrobeSortBtn", new Vector2(sortBtnW, 0f))) ImGui.OpenPopup("WardrobeSortPopup");
            }
            ImGui.PopStyleVar();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("卡片排序：置顶始终最前；其余可按默认（收藏优先）、最近更新或名称排序。");
            if (ImGui.BeginPopup("WardrobeSortPopup"))
            {
                if (ImGui.MenuItem("默认（置顶 / 收藏优先）##WardrobeSortDefault", string.Empty, _config.WardrobeSortMode == 0))
                {
                    _config.WardrobeSortMode = 0;
                    _saveConfig();
                    ImGui.CloseCurrentPopup();
                }
                if (ImGui.MenuItem("最近更新（新→旧）##WardrobeSortRecent", string.Empty, _config.WardrobeSortMode == 1))
                {
                    _config.WardrobeSortMode = 1;
                    _saveConfig();
                    ImGui.CloseCurrentPopup();
                }
                if (ImGui.MenuItem("名称 A-Z##WardrobeSortName", string.Empty, _config.WardrobeSortMode == 2))
                {
                    _config.WardrobeSortMode = 2;
                    _saveConfig();
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
        }
        if (isModGallery && !wrapCompat)
        {
            ImGui.SameLine();
            DrawCompatCheckbox();
        }

        if (wrapClear || wrapCompat)
        {
            ImGui.NewLine();
            float usedW = 0f;
            void PlaceWrapped(float controlW)
            {
                if (usedW <= 0f)
                {
                    usedW = controlW;
                }
                else if (usedW + itemSpacing + controlW <= availW + 0.5f)
                {
                    ImGui.SameLine();
                    usedW += itemSpacing + controlW;
                }
                else
                {
                    ImGui.NewLine();
                    usedW = controlW;
                }
            }
            if (wrapClear)
            {
                PlaceWrapped(clearBtnW);
                DrawSearchClear();
            }
            if (isModGallery && wrapCompat)
            {
                PlaceWrapped(compatW);
                DrawCompatCheckbox();
            }
        }
    }

    private bool ModMatchesSearch(ModEntry mod)
    {
        var q = (_wardrobeSearch ?? string.Empty).Trim();
        if (q.Length == 0) return true;
        if (ContainsIgnore(mod.DisplayName, q)) return true;
        if (ContainsIgnore(mod.DirectoryName, q)) return true;
        if (ContainsIgnore(GetModNote(_config, mod), q)) return true;
        if (_indexService.Jobs != null)
        {
            foreach (var j in mod.WeaponJobIds ?? new List<uint>())
            {
                if (ContainsIgnore(_indexService.Jobs.GetJobName(j), q) || ContainsIgnore(_indexService.Jobs.GetAbbreviation(j), q) || ContainsIgnore(RoleGroupCn(_indexService.Jobs.GetRoleGroup(j)), q)) return true;
            }
            foreach (var kv in _config.JobWeaponBindings ?? new Dictionary<uint, string>())
            {
                if (!string.Equals(kv.Value, mod.DirectoryName, StringComparison.OrdinalIgnoreCase)) continue;
                if (ContainsIgnore(_indexService.Jobs.GetJobName(kv.Key), q) || ContainsIgnore(_indexService.Jobs.GetAbbreviation(kv.Key), q)) return true;
            }
        }
        foreach (var c in mod.Categories ?? new List<string>()) if (ContainsIgnore(c, q)) return true;
        return false;
    }

    private bool PresetMatchesSearch(ModPreset p)
    {
        var q = (_wardrobeSearch ?? string.Empty).Trim();
        if (q.Length == 0) return true;
        if (ContainsIgnore(p.Name, q) || ContainsIgnore(p.Note, q)) return true;
        if (_indexService.Jobs != null)
        {
            foreach (var g in p.BoundRoleGroups ?? new List<string>())
                if (ContainsIgnore(RoleGroupCn(g), q) || ContainsIgnore(g, q)) return true;
            foreach (var j in p.BoundJobIds ?? new List<uint>())
                if (ContainsIgnore(_indexService.Jobs.GetJobName(j), q) || ContainsIgnore(_indexService.Jobs.GetAbbreviation(j), q)) return true;
        }
        return false;
    }

    private bool CharacterCardMatchesSearch(CharacterCard c)
    {
        var q = (_wardrobeSearch ?? string.Empty).Trim();
        if (q.Length == 0) return true;
        return ContainsIgnore(c.Name, q) || ContainsIgnore(c.Note, q) || ContainsIgnore(c.RaceDisplayName, q) || ContainsIgnore(c.RaceCode, q);
    }

    private static bool ContainsIgnore(string? text, string q)
        => !string.IsNullOrEmpty(text) && text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;

    // ===================== 紧凑状态与快捷操作坞 =====================
    private void DrawWardrobeStatusBar()
    {
        string worn = BuildWornSummary();
        float w = ImGui.GetContentRegionAvail().X;
        if (w < 60f) w = 60f;

        // 真正发生同时穿戴冲突时才显示醒目暖黄提醒
        if (_wardrobeConflictWarning.Length > 0)
        {
            string warn = "[冲突] " + _wardrobeConflictWarning;
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(UiTheme.Amber, warn);
            ImGui.PopTextWrapPos();
            ImGui.Dummy(new Vector2(1f, 0f));
        }

        // 被动排查提醒（缺基础素体 / 未开动态提权导致多素体或 Mod 覆盖冲突）
        if (_wardrobePassiveIssue != null)
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(UiTheme.Amber, "[排查] " + _wardrobePassiveIssue.Message);
            ImGui.PopTextWrapPos();
            bool hasFix = !string.IsNullOrWhiteSpace(_wardrobePassiveIssue.FixLabel);
            if (hasFix)
            {
                using (UiTheme.PushPillButton(ButtonKind.ChipActive))
                {
                    if (ImGui.SmallButton(_wardrobePassiveIssue.FixLabel + "##PassiveFix"))
                    {
                        bool fixedOk = _wardrobe.TryApplyPassiveIssueFix(_wardrobePassiveIssue, out var fixFb);
                        if (fixedOk && _wardrobePassiveIssue.NeedsEnableDynamicPriority) _saveConfig();
                        _wardrobePassiveIssue = fixedOk ? _wardrobe.DiagnoseCurrentEnabledClothingIssues() : _wardrobePassiveIssue;
                        SetToast(fixFb, !fixedOk);
                    }
                }
                ImGui.SameLine(0f, 6f);
            }
            using (UiTheme.PushPillButton(ButtonKind.Chip))
            {
                if (ImGui.SmallButton("忽略##PassiveDismiss"))
                    _wardrobePassiveIssue = null;
            }
            ImGui.Dummy(new Vector2(1f, 2f));
        }

        // 紧凑两行操作坞：Row 1 保留「当前穿戴」摘要 + 右侧「职业·种族」；Row 2 常用高频动作（含✦精调与随机）。
        const float dockH = 66f;
        Vector2 dockP0 = ImGui.GetCursorScreenPos();
        ImDrawListPtr parentDl = ImGui.GetWindowDrawList();

        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.WithAlpha(UiTheme.PanelBg, 0.72f * _config.WindowBgAlpha));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 8f));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f, 4f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(5f, 5f));
        ImGui.BeginChild("##WardrobeStatusBar", new Vector2(w, dockH), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);

        // 第一行：[穿戴] 标签 + 清晰可读的单行截断摘要（悬停看全） + 右侧柔和角色信息
        float innerW = ImGui.GetContentRegionAvail().X;
        string roleText = $"{_wardrobeCurrentJobName} · {_wardrobeCurrentRaceName}";
        Vector2 roleSz = ImGui.CalcTextSize(roleText);
        float roleW = MathF.Min(roleSz.X + 4f, innerW * 0.36f);
        const string tagText = "穿戴";
        Vector2 tagSz = ImGui.CalcTextSize(tagText);
        float tagW = tagSz.X + 12f;
        float tagH = tagSz.Y + 4f;
        Vector2 row1Pos = ImGui.GetCursorScreenPos();
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(row1Pos, row1Pos + new Vector2(tagW, tagH), UiTheme.U32(UiTheme.TagBg), 6f);
        dl.AddText(new Vector2(row1Pos.X + 6f, row1Pos.Y + 2f), UiTheme.U32(UiTheme.TagText), tagText);

        float summaryMaxW = MathF.Max(40f, innerW - tagW - roleW - 14f);
        string summaryFit = FitTextToWidth(worn, summaryMaxW);
        Vector2 sumPos = new(row1Pos.X + tagW + 7f, row1Pos.Y + 2f);
        dl.AddText(sumPos, UiTheme.U32(UiTheme.Text), summaryFit);
        string roleFit = FitTextToWidth(roleText, roleW);
        Vector2 roleFitSz = ImGui.CalcTextSize(roleFit);
        dl.AddText(new Vector2(row1Pos.X + innerW - roleFitSz.X, row1Pos.Y + 2f), UiTheme.U32(UiTheme.TextDim), roleFit);

        ImGui.SetCursorScreenPos(row1Pos);
        ImGui.InvisibleButton("##WornSummaryHit", new Vector2(innerW, tagH));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("当前穿戴：" + worn + "\n当前角色：" + roleText);

        // 第二行：高频动作胶囊一字排开（保留 / 还原 / 上一件 / 生效 / ✦精调 / 随机）
        const float btnH = 24f;
        bool tight = innerW < 410f;
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button((tight ? "保留" : "保留穿搭") + "##WCommit", new Vector2(0f, btnH)))
            {
                bool ok = _wardrobe.CommitTemporaryOutfit(out var fb);
                SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已保留当前穿搭" : "保留穿搭失败") : fb, !ok);
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("把衣橱临时试穿的外观固定保留在身上");
        ImGui.SameLine(0f, 5f);
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("还原##WRestore", new Vector2(0f, btnH)))
            {
                _wardrobe.RestoreBeforeWardrobe(out var fb);
                SetToast(string.IsNullOrWhiteSpace(fb) ? "已还原到进入衣橱前的穿搭" : fb);
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("还原到打开衣橱之前的样子");
        ImGui.SameLine(0f, 5f);
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("上一件##WPrev", new Vector2(0f, btnH)))
            {
                bool ok = _wardrobe.RevertToPrevious(out var fb);
                SetToast(string.IsNullOrWhiteSpace(fb) ? (ok ? "已切回上一件（AB 对比）" : "没有更早的一件可切回") : fb, !ok);
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("AB 对比：切回上一件试穿过的外观");
        ImGui.SameLine(0f, 5f);
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button((tight ? "生效" : "身上生效") + "##WWorn", new Vector2(0f, btnH))) _openWornPreviewPopup = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("查看当前身上已启用的外观 Mod，可调子选项 / 定位 / 改备注");
        ImGui.SameLine(0f, 5f);
        using (UiTheme.PushButton(_openFineTunePopup ? ButtonKind.ChipActive : ButtonKind.Secondary))
        {
            if (ImGui.Button("精调##WFineTune", new Vector2(0f, btnH))) _openFineTunePopup = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("精调：染色 / 开关 / 眼镜与发色 / 高跟 / 目标绑定");
        ImGui.SameLine(0f, 5f);
        using (UiTheme.PushButton(ButtonKind.Secondary))
        {
            if (ImGui.Button("随机##WRandom", new Vector2(0f, btnH))) RollRandomInPool();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("只在当前分类 + 当前筛选 / 收藏池中随机，自动跳过「不参与随机」");

        ImGui.EndChild();
        ImGui.PopStyleVar(5);
        ImGui.PopStyleColor(1);

        // 外框微光细描边 + 左侧主题色点缀条
        parentDl.AddRect(dockP0, dockP0 + new Vector2(w, dockH), UiTheme.U32(UiTheme.WithAlpha(UiTheme.BorderSoft, 0.55f)), 10f, ImDrawFlags.RoundCornersAll, 1f);
        parentDl.AddRectFilled(dockP0 + new Vector2(1f, 9f), dockP0 + new Vector2(3.5f, dockH - 9f), UiTheme.U32(UiTheme.WithAlpha(UiTheme.Primary, 0.80f)), 2f);
    }

    private string BuildWornSummary()
    {
        var parts = new List<string>();
        if (_wardrobe.ActiveTemporaryMods != null)
        {
            foreach (var kv in _wardrobe.ActiveTemporaryMods)
            {
                if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                string name = _indexService.GetSnapshot()?.FirstOrDefault(m => string.Equals(m.DirectoryName, kv.Value, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? kv.Value;
                parts.Add(name);
                if (parts.Count >= 3) break;
            }
        }
        if (parts.Count == 0)
        {
            string? activePreset = _presetService.ActivePresetId;
            var preset = _config.Presets.FirstOrDefault(p => !string.IsNullOrEmpty(activePreset) && p.Id == activePreset);
            if (preset != null) parts.Add("套装「" + preset.Name + "」");
        }
        return parts.Count == 0 ? "原版外观 / 尚未试穿" : string.Join(" · ", parts);
    }

    private void RollRandomInPool()
    {
        List<string> pool = new();
        List<string> excluded = new();
        List<string> poolLabels = new();
        if (_wardrobeCategory == "我的搭配")
        {
            foreach (var p in _config.Presets)
            {
                if (!PresetMatchesSearch(p)) continue;
                pool.Add(p.Id); poolLabels.Add(p.Name);
                if (_config.RandomExcludedMods.Contains("preset_" + p.Id)) excluded.Add(p.Id);
            }
        }
        else if (_wardrobeCategory == "角色卡")
        {
            foreach (var c in _config.CharacterCards)
            {
                if (!CharacterCardMatchesSearch(c)) continue;
                pool.Add(c.Id); poolLabels.Add(c.Name);
                if (_config.RandomExcludedMods.Contains("occard_" + c.Id)) excluded.Add(c.Id);
            }
        }
        else
        {
            foreach (var m in GetFilteredMods(_wardrobeCategory))
            {
                pool.Add(m.DirectoryName); poolLabels.Add(m.DisplayName);
                if (_config.RandomExcludedMods.Contains(m.DirectoryName)) excluded.Add(m.DirectoryName);
            }
        }
        var candidates = new List<int>();
        for (int i = 0; i < pool.Count; i++) if (!excluded.Contains(pool[i])) candidates.Add(i);
        if (candidates.Count == 0)
        {
            SetToast(pool.Count == 0 ? "当前分类 / 筛选池里没有可随机的项目" : "池里的项目都被标为「不参与随机」了", true);
            return;
        }
        int pick = candidates[System.Random.Shared.Next(candidates.Count)];
        string id = pool[pick];
        string label = poolLabels[pick];
        _wardrobeRandomPick = id;
        _wardrobeRandomLabel = label;
        _wardrobePoolKey = string.Empty;
        if (_wardrobeCategory == "我的搭配")
        {
            var p = _config.Presets.FirstOrDefault(x => x.Id == id);
            if (p == null) return;
            bool ok = _presetService.ApplyPreset(p, out var fb);
            _wardrobePassiveIssue = ok ? _wardrobe.DiagnosePassiveIssuesForPreset(p) : null;
            SetToast(ok ? "🎲 随机到套装「" + label + "」" + (string.IsNullOrWhiteSpace(fb) ? string.Empty : "：" + fb) : "随机套用失败：" + fb, !ok);
        }
        else if (_wardrobeCategory == "角色卡")
        {
            var c = _config.CharacterCards.FirstOrDefault(x => x.Id == id);
            if (c == null) return;
            bool ok = ApplyCharacterCardToSelf(c);
            SetToast(ok ? "🎲 随机到角色卡「" + label + "」" : "随机变身失败", !ok);
        }
        else
        {
            var m = _indexService.GetSnapshot()?.FirstOrDefault(x => string.Equals(x.DirectoryName, id, StringComparison.OrdinalIgnoreCase));
            var scope = ScopeForCategory(_wardrobeCategory);
            if (m == null || scope == null) return;
            TryApplyModInCategory(m, scope.Value, true);
        }
    }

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
            string glyph = spec.PlaceholderGlyph;
            Vector2 gs = ImGui.CalcTextSize(glyph);
            Vector4 phc = UiTheme.WithAlpha(UiTheme.PlaceholderIcon, 0.55f);
            dl.AddText(new Vector2(d0.X + (cardW - gs.X) * 0.5f, d0.Y + cardH * 0.36f - gs.Y * 0.5f), UiTheme.U32(phc), glyph);
            string none = "暂无封面";
            Vector2 ns = ImGui.CalcTextSize(none);
            dl.AddText(new Vector2(d0.X + (cardW - ns.X) * 0.5f, d0.Y + cardH * 0.36f + 12f), UiTheme.U32(UiTheme.WithAlpha(UiTheme.PlaceholderIcon, 0.75f)), none);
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
        string title = FitText(dl, spec.Title, cardW - 22f);
        float titleSize = Math.Clamp(cardW * 0.066f, 12.5f, 15.5f);
        uint titleCol = UiTheme.U32(new Vector4(0.98f, 0.97f, 0.95f, spec.Dim ? 0.78f : 1f));
        float titleY = d1.Y - (string.IsNullOrEmpty(spec.Subtitle) ? 26f : 44f);
        dl.AddText(new Vector2(d0.X + 11f, titleY), titleCol, title);
        if (!string.IsNullOrEmpty(spec.Subtitle))
        {
            string sub = FitText(dl, spec.Subtitle, cardW - 22f);
            dl.AddText(new Vector2(d0.X + 11f, d1.Y - 22f), UiTheme.U32(new Vector4(0.93f, 0.91f, 0.88f, spec.Dim ? 0.6f : 0.82f)), sub);
        }
        dl.PopClipRect();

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

        // 左上徽章
        float bx = d0.X + 8f, by = d0.Y + 8f;
        int shown = 0;
        foreach (var b in spec.Badges)
        {
            if (b.Text.Length == 0) continue;
            if (shown >= 3) break;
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
        if (name.Length > 2 && (name.EndsWith("族") || name.EndsWith("裔"))) name = name.Substring(0, name.Length - 1);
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
        ApplyRandomFirst(items, m => m.DirectoryName, m => IsModPinned(m));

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
        Vector2 origin = ImGui.GetCursorScreenPos();
        origin.X += 4f;
        origin.Y += 4f;
        int total = items.Count;

        for (int idx = 0; idx < total; idx++)
        {
            int r = idx / cols, c = idx % cols;
            var mod = items[idx];
            Vector2 p = new(origin.X + c * (cardW + gap), origin.Y + r * (cardH + gap));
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
            if (IsModPinned(mod)) spec.Badges.Add(("置顶", UiTheme.WithAlpha(UiTheme.CardBg, 0.9f), UiTheme.Amber));
            if (worn) spec.Badges.Add(("已穿", UiTheme.Primary, UiTheme.OnAccent));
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
            var ctxMod = items.FirstOrDefault(x => x != null && string.Equals(x.DirectoryName, _ctxModDir, StringComparison.OrdinalIgnoreCase));
            if (ctxMod != null) DrawModContextMenu(ctxMod, scope, category);
            else ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        int rows = (total + cols - 1) / cols;
        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(1f, rows * (cardH + gap) + 6f));
        ImGui.EndChild();
        ImGui.PopStyleVar();

        DrawWeaponCrossJobPopupIfPending();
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
            var ctxMod = items.FirstOrDefault(x => x != null && string.Equals(x.DirectoryName, _ctxModDir, StringComparison.OrdinalIgnoreCase));
            if (ctxMod != null) DrawModContextMenu(ctxMod, scope, category);
            else ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        int rows = (total + cols - 1) / cols;
        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(1f, rows * (rowH + gapY) + 6f));
        ImGui.EndChild();
        ImGui.PopStyleVar();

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
        if (ImGui.BeginPopup("跨职业武器提醒##WardrobeWeaponPrompt", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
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
                ImGui.EndDisabled();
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
            ImGui.EndPopup();
        }
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(3);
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
        ImGui.PopStyleVar();
    }
}
