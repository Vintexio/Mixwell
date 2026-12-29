using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;
using ModAtlas.Services;

namespace ModAtlas.UI;

/// <summary>
/// Mixwell 3.0 极简中文衣橱主窗口（调度层）：
/// 融合 POV+ Enhanced / AeroFlight 的一体化无红条顶栏、侧栏高亮竖条与分组弹窗卡片，
/// 底层视觉常量与 ImDrawList 精绘完全解耦在 Theme.cs 与 ModCardWidget.cs。
/// </summary>
public sealed class MinimalWardrobeWindow : Window
{
    private static readonly (string Key, string Label, WardrobeApplyScope Scope, FontAwesomeIcon Icon)[] PrimarySlots =
    {
        ("all", "全部", WardrobeApplyScope.OutfitSet, FontAwesomeIcon.ThLarge),
        ("set", "套装", WardrobeApplyScope.OutfitSet, FontAwesomeIcon.LayerGroup),
        ("body", "上衣", WardrobeApplyScope.Body, FontAwesomeIcon.Tshirt),
        ("legs", "下装", WardrobeApplyScope.Legs, FontAwesomeIcon.User),
        ("feet", "鞋子", WardrobeApplyScope.Feet, FontAwesomeIcon.ShoePrints),
        ("head", "头部", WardrobeApplyScope.Head, FontAwesomeIcon.HatWizard),
        ("hands", "手部", WardrobeApplyScope.Hands, FontAwesomeIcon.HandPaper),
        ("acc", "饰品", WardrobeApplyScope.Accessories, FontAwesomeIcon.Gem),
        ("hair", "发型", WardrobeApplyScope.Hair, FontAwesomeIcon.Cut),
    };

    private static readonly Dictionary<string, (string Name, string[] Keywords)[]> BuiltInSubCategories = new()
    {
        ["body"] = new[]
        {
            ("连衣裙", new[] { "dress", "gown", "裙", "连衣裙", "洛丽塔", "lolita", "maid", "女仆" }),
            ("衬衫/T恤", new[] { "shirt", "tee", "t-shirt", "blouse", "衬衫", "衬衣", "T恤" }),
            ("外套", new[] { "coat", "jacket", "hoodie", "cloak", "cape", "外套", "大衣", "斗篷", "披风" }),
            ("毛衣", new[] { "sweater", "knit", "cardigan", "毛衣", "针织" }),
            ("内衣/泳装", new[] { "bikini", "swim", "lingerie", "bra", "内衣", "泳装", "比基尼" }),
            ("其他", Array.Empty<string>()),
        },
        ["legs"] = new[]
        {
            ("长裤", new[] { "pants", "jeans", "trouser", "长裤", "牛仔裤" }),
            ("短裤", new[] { "shorts", "hotpants", "短裤", "hotpants" }),
            ("短裙", new[] { "miniskirt", "short skirt", "短裙", "百褶裙" }),
            ("长裙", new[] { "long skirt", "maxi", "长裙" }),
            ("袜子/丝袜", new[] { "stocking", "socks", "tights", "legging", "丝袜", "长袜", "袜" }),
            ("其他", Array.Empty<string>()),
        },
        ["feet"] = new[]
        {
            ("高跟鞋", new[] { "heel", "stiletto", "pump", "高跟" }),
            ("长靴", new[] { "thigh", "knee", "long boot", "长靴", "过膝靴" }),
            ("短靴", new[] { "boot", "ankle", "厚底靴", "短靴", "马丁靴" }),
            ("运动鞋", new[] { "sneaker", "trainer", "运动鞋", "板鞋" }),
            ("凉鞋", new[] { "sandal", "slipper", "凉鞋", "拖鞋" }),
            ("其他", Array.Empty<string>()),
        },
        ["head"] = new[]
        {
            ("帽子", new[] { "hat", "cap", "beret", "帽", "贝雷帽" }),
            ("发饰", new[] { "ribbon", "bow", "hairpin", "tiara", "crown", "发饰", "蝴蝶结", "发卡", "皇冠" }),
            ("眼镜/面罩", new[] { "glasses", "mask", "visor", "眼镜", "面罩", "眼罩" }),
            ("兽耳", new[] { "ears", "耳", "猫耳", "兔耳" }),
            ("其他", Array.Empty<string>()),
        },
        ["acc"] = new[]
        {
            ("耳饰", new[] { "earring", "耳环", "耳饰" }),
            ("项链", new[] { "necklace", "choker", "collar", "项链", "颈饰" }),
            ("手饰/戒指", new[] { "bracelet", "ring", "wrist", "手链", "手镯", "戒指" }),
            ("背饰/翅膀", new[] { "wing", "tail", "bag", "backpack", "翅膀", "背饰", "尾巴", "包" }),
            ("其他", Array.Empty<string>()),
        },
    };

    private readonly Configuration _config;
    private readonly ModIndexService _index;
    private readonly PreviewCacheService _previewCache;
    private readonly ModCoverCache _coverCache;
    private readonly WardrobeSlotService _wardrobe;
    private readonly AutoCaptureService _autoCapture;
    private readonly PresetService _presetService;
    private readonly IAppearanceAdapter _appearance;
    private readonly IObjectTable _objectTable;
    private readonly WardrobeV3Service _v3;
    private readonly Action _saveConfig;
    private readonly Action _openLegacyWindow;
    private readonly PenumbraAdapter? _penumbra;
    private readonly string _penumbraConfigDir;

    private const string DragPayloadModCard = "MIXWELL_MOD_CARD";

    private string _activePrimary = "all";
    private string _activeGallery = "衣橱";
    private string? _activeCustomCategoryId;
    private string _activeSubCategory = "全部";
    private string _search = string.Empty;
    private bool _favoritesOnly;
    private int _sortMode; // 0 = 最新导入, 1 = 名称, 2 = 自定义排序
    private int _gridColumns = 3; // 横版默认 3 列；竖版自动 2 列
    private bool _pendingResizeForMode;
    private bool _raceCompatibleOnly = true;
    private bool _hatVisible = true;
    private bool _batchMode;
    private readonly HashSet<string> _batchSelected = new(StringComparer.OrdinalIgnoreCase);

    // 抓拍完成后自动失效封面缓存
    private bool _wasCapturing;
    private string? _lastCaptureModDir;

    // 弹窗状态
    private bool _openImportModal;
    private bool _openSettingsModal;
    private bool _openPresetsModal;
    private bool _openRecycleModal;
    private bool _openNewCatModal;
    private bool _openNewSubCatModal;
    private bool _openSavePresetModal;
    private bool _openSaveCardModal;
    private bool _openMergeModal;
    private bool _openRenameCatModal;
    private bool _openExternalRestoreConfirm;

    private string _importSearch = string.Empty;
    private bool _importWearableOnly = true;
    private bool _importShowSkipped;
    private string _importSlotFilter = "all";
    private string _importSelectedFolder = "__ALL__";
    private IReadOnlyDictionary<string, string> _importPenumbraFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _importChecked = new(StringComparer.OrdinalIgnoreCase);

    private string _newCatName = string.Empty;
    private string _renameCatId = string.Empty;
    private string _renameCatName = string.Empty;
    private string _newSubCatName = string.Empty;
    private string _savePresetName = string.Empty;
    private bool _savePresetIncludeHair;
    private string _saveCardName = string.Empty;
    private string _saveCardModFilter = string.Empty;
    private readonly HashSet<string> _saveCardBoundMods = new(StringComparer.OrdinalIgnoreCase);
    private string _mergeName = string.Empty;
    private bool _mergeHideOriginals = true;

    private string? _optionsModDir;
    private string _toastText = string.Empty;
    private bool _toastShowUndo;
    private DateTime _toastUntilUtc = DateTime.MinValue;

    public MinimalWardrobeWindow(
        Configuration config,
        ModIndexService index,
        PreviewCacheService previewCache,
        ModCoverCache coverCache,
        WardrobeSlotService wardrobe,
        AutoCaptureService autoCapture,
        PresetService presetService,
        IAppearanceAdapter appearance,
        IObjectTable objectTable,
        WardrobeV3Service v3,
        Action saveConfig,
        Action openLegacyWindow,
        PenumbraAdapter? penumbra = null,
        string? penumbraConfigDir = null)
        : base("Mixwell##MinimalWardrobeV3", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        _config = config;
        _index = index;
        _previewCache = previewCache;
        _coverCache = coverCache;
        _wardrobe = wardrobe;
        _autoCapture = autoCapture;
        _presetService = presetService;
        _appearance = appearance;
        _objectTable = objectTable;
        _v3 = v3;
        _saveConfig = saveConfig;
        _openLegacyWindow = openLegacyWindow;
        _penumbra = penumbra;
        _penumbraConfigDir = penumbraConfigDir ?? string.Empty;

        Size = _v3.State.PortraitMode ? new Vector2(460, 820) : new Vector2(1020, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(360, 500),
            MaximumSize = new Vector2(1920, 1440),
        };
    }

    private void ShowToast(string text, bool showUndo = false, int seconds = 5)
    {
        _toastText = text;
        _toastShowUndo = showUndo;
        _toastUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
    }

    private string? GetCurrentRaceCode()
    {
        try { return RaceCatalog.GetCurrentRaceCode(_appearance, _objectTable); }
        catch { return null; }
    }

    public override void PreDraw()
    {
        Theme.PushWindowTheme();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
    }

    public override void PostDraw()
    {
        ImGui.PopStyleVar(1);
        Theme.PopWindowTheme();
    }

    private void TogglePortraitMode(bool portrait)
    {
        if (_v3.State.PortraitMode == portrait) return;
        _v3.Mutate(s => s.PortraitMode = portrait);
        _gridColumns = portrait ? 2 : 3;
        _pendingResizeForMode = true;
        ShowToast(portrait ? "已切换到竖版贴边模式" : "已切换到横版宽窗模式", false, 3);
    }

    public override void Draw()
    {
        if (_autoCapture.HideUiForCapture) return;

        if (_pendingResizeForMode)
        {
            _pendingResizeForMode = false;
            var targetSize = _v3.State.PortraitMode ? Theme.Scale(460f, 820f) : Theme.Scale(1020f, 720f);
            ImGui.SetWindowSize(targetSize, ImGuiCond.Always);
        }

        _coverCache.BeginFrame();
        CheckCaptureCompletionAndInvalidate();
        HandleShortcuts();

        var allEntries = _index.GetAllEntriesSnapshot();
        int newModCount = _v3.GetNewPenumbraDirs(allEntries.Select(e => e.DirectoryName)).Count();

        bool isCompactWidth = _v3.State.PortraitMode || ImGui.GetWindowWidth() < Theme.Scale(640f);
        float headerH = DrawUnifiedHeader(newModCount, isCompactWidth);

        // 内容区统一留白，把最大面积留给衣服封面
        float pad = Theme.Scale(isCompactWidth ? 10f : Theme.Space16);
        ImGui.SetCursorPos(new Vector2(pad, headerH + Theme.Scale(8f)));
        ImGui.BeginGroup();

        float contentW = ImGui.GetWindowWidth() - pad * 2f;

        bool showToast = DateTime.UtcNow < _toastUntilUtc;
        float footerHeight = (_wardrobe.HasTemporaryOutfit ? Theme.Scale(isCompactWidth ? 68f : 46f) : 0f)
            + (_batchMode ? Theme.Scale(42f) : 0f)
            + (showToast ? Theme.Scale(36f) : 0f);
        float mainHeight = Math.Max(Theme.Scale(220f), ImGui.GetWindowHeight() - ImGui.GetCursorPosY() - footerHeight - pad);

        DrawMainArea(allEntries, contentW, mainHeight, isCompactWidth);

        if (_batchMode) DrawBatchBar(contentW);
        if (showToast && ModCardWidget.DrawToast(_toastText, _toastShowUndo, contentW))
        {
            if (_v3.Undo()) ShowToast("已撤回上一步操作", false, 2);
        }
        if (_wardrobe.HasTemporaryOutfit) DrawTryOnFooter(contentW, isCompactWidth);

        ImGui.EndGroup();
        DrawModals();
    }

    private void CheckCaptureCompletionAndInvalidate()
    {
        bool capturing = _autoCapture.IsRunning;
        if (_wasCapturing && !capturing && !string.IsNullOrWhiteSpace(_lastCaptureModDir))
        {
            foreach (var p in _previewCache.GetPreviewPaths(_lastCaptureModDir))
                _coverCache.Invalidate(p);
            _lastCaptureModDir = null;
        }
        _wasCapturing = capturing;
    }

    private void HandleShortcuts()
    {
        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)
            && ImGui.IsKeyDown(ImGuiKey.ModCtrl)
            && ImGui.IsKeyPressed(ImGuiKey.Z, false))
        {
            if (_v3.Undo()) ShowToast("已撤回上一步操作", false, 3);
            else ShowToast("没有可撤回的操作", false, 2);
        }
    }

    /// <summary>
    /// 高定试衣间浮空顶栏：横版单行极简，竖版/窄窗自动切为紧凑两行（上排角色+操作、下排通栏搜索），整条空白处可拖拽。
    /// </summary>
    private float DrawUnifiedHeader(int newModCount, bool isCompactWidth)
    {
        float headerH = Theme.Scale(isCompactWidth ? 84f : Theme.HeaderHeight);
        var winPos = ImGui.GetWindowPos();
        float winW = ImGui.GetWindowWidth();
        var dl = ImGui.GetWindowDrawList();

        var hMin = Theme.Snap(winPos);
        var hMax = Theme.Snap(new Vector2(winPos.X + winW, winPos.Y + headerH));
        float winH = ImGui.GetWindowHeight();
        float winR = Theme.Scale(Theme.WindowRounding);
        dl.AddRectFilled(hMin, hMax, Theme.HexToU32(Theme.HexHeaderBg, 0xCC), winR, ImDrawFlags.RoundCornersTop);
        // 顶部高定试衣间暖香槟金环境射灯氛围光（极克制 7% 透明度向下柔和融散）
        float glowH = Theme.Scale(88f);
        uint glowTop = Theme.HexToU32(Theme.HexGold, 0x13);
        uint glowBot = Theme.HexToU32(Theme.HexGold, 0x00);
        dl.AddRectFilledMultiColor(
            new Vector2(hMin.X, hMin.Y),
            new Vector2(hMax.X, Math.Min(hMin.Y + glowH, winPos.Y + winH)),
            glowTop, glowTop, glowBot, glowBot);
        dl.AddLine(new Vector2(hMin.X + Theme.Scale(14f), hMax.Y), new Vector2(hMax.X - Theme.Scale(14f), hMax.Y), Theme.HexToU32(Theme.HexBorderSubtle, 0x99), 1f);
        // 磨砂玻璃内折边高光（顶部略亮、四周极淡暖白折射边）
        dl.AddRect(
            hMin + Vector2.One,
            Theme.Snap(new Vector2(winPos.X + winW - 1f, winPos.Y + winH - 1f)),
            Theme.HexToU32(0xFFFFFF, 0x16),
            Math.Max(1f, winR - 1f),
            ImDrawFlags.RoundCornersAll,
            1f);
        dl.AddLine(
            new Vector2(hMin.X + winR, hMin.Y + 1f),
            new Vector2(hMax.X - winR, hMin.Y + 1f),
            Theme.HexToU32(0xFFFFFF, 0x26),
            1f);

        // 整条顶栏背景可拖拽窗口
        ImGui.SetCursorScreenPos(hMin);
        ImGui.InvisibleButton("##HeaderDragBg", new Vector2(winW, headerH));
        ImGui.SetItemAllowOverlap();
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            ImGui.SetWindowPos(winPos + ImGui.GetIO().MouseDelta);

        float padX = Theme.Scale(isCompactWidth ? 12f : 16f);
        float row1CenterY = winPos.Y + Theme.Scale(isCompactWidth ? 23f : Theme.HeaderHeight * 0.5f);
        float ctrlY = Theme.Snap(row1CenterY - Theme.Scale(15f));
        float curX = winPos.X + padX;

        // 左侧品牌标题
        ImGui.SetCursorScreenPos(new Vector2(curX, Theme.Snap(row1CenterY - ImGui.GetTextLineHeight() * 0.5f)));
        ImGui.TextColored(Theme.ColGold, "Mixwell");
        curX += ImGui.CalcTextSize("Mixwell").X + Theme.Scale(isCompactWidth ? 10f : 18f);

        // 中间三大平级画廊页签：衣橱 | 搭配 | 角色
        float tabW = Theme.Scale(isCompactWidth ? 40f : 48f);
        float tabH = Theme.Scale(28f);
        float tabGap = Theme.Scale(4f);
        foreach (var gallery in new[] { "衣橱", "搭配", "角色" })
        {
            bool selected = string.Equals(_activeGallery, gallery, StringComparison.Ordinal);
            ImGui.SetCursorScreenPos(new Vector2(curX, ctrlY + Theme.Scale(1f)));
            ImGui.PushStyleColor(ImGuiCol.Text, selected ? Theme.ColText : Theme.ColMuted);
            ImGui.PushStyleColor(ImGuiCol.Header, new Vector4(0, 0, 0, 0));
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Theme.ColCardHover);
            ImGui.PushStyleColor(ImGuiCol.HeaderActive, Theme.ColCardHover);
            if (ImGui.Selectable($"{gallery}##gallery_{gallery}", selected, ImGuiSelectableFlags.None, new Vector2(tabW, tabH)))
                _activeGallery = gallery;
            ImGui.PopStyleColor(4);

            if (selected)
            {
                var min = ImGui.GetItemRectMin();
                var max = ImGui.GetItemRectMax();
                dl.AddLine(
                    new Vector2(min.X + Theme.Scale(6f), max.Y - Theme.Scale(2f)),
                    new Vector2(max.X - Theme.Scale(6f), max.Y - Theme.Scale(2f)),
                    Theme.HexToU32(Theme.HexGold),
                    Theme.Scale(2f));
            }
            curX += tabW + tabGap;
        }
        curX += Theme.Scale(8f);

        float btnGap = Theme.Scale(isCompactWidth ? 4f : 6f);
        float rightGroupW = Theme.Scale(isCompactWidth ? 186f : 236f);
        float rightStartX = Math.Max(curX + Theme.Scale(8f), winPos.X + winW - rightGroupW - padX);

        // 搜索框：横版放中间（仅衣橱页），竖版独立占满第二行
        if (!isCompactWidth)
        {
            float searchW = rightStartX - curX - Theme.Scale(12f);
            if (_activeGallery == "衣橱" && searchW >= Theme.Scale(100f))
            {
                ImGui.SetCursorScreenPos(new Vector2(curX, ctrlY + Theme.Scale(1f)));
                ImGui.SetNextItemWidth(searchW);
                ImGui.InputTextWithHint("##SearchMod", "搜索衣橱...", ref _search, 128);
                bool searchHot = ImGui.IsItemHovered() || ImGui.IsItemActive();
                dl.AddRect(
                    ImGui.GetItemRectMin(),
                    ImGui.GetItemRectMax(),
                    Theme.HexToU32(searchHot ? Theme.HexGold : 0xFFFFFF, searchHot ? (byte)0x66 : (byte)0x18),
                    Theme.Scale(Theme.ControlRounding),
                    ImDrawFlags.RoundCornersAll,
                    1f);
            }
        }
        else if (_activeGallery == "衣橱")
        {
            float row2Y = Theme.Snap(winPos.Y + Theme.Scale(46f));
            ImGui.SetCursorScreenPos(new Vector2(winPos.X + padX, row2Y));
            ImGui.SetNextItemWidth(Math.Max(Theme.Scale(120f), winW - padX * 2f));
            ImGui.InputTextWithHint("##SearchMod", "搜索衣橱...", ref _search, 128);
            bool searchHot = ImGui.IsItemHovered() || ImGui.IsItemActive();
            dl.AddRect(
                ImGui.GetItemRectMin(),
                ImGui.GetItemRectMax(),
                Theme.HexToU32(searchHot ? Theme.HexGold : 0xFFFFFF, searchHot ? (byte)0x66 : (byte)0x18),
                Theme.Scale(Theme.ControlRounding),
                ImDrawFlags.RoundCornersAll,
                1f);
        }

        // 右侧纯工具区：收藏 + 收录 + 竖/横版切换 + 设置/更多 + 关闭
        ImGui.SetCursorScreenPos(new Vector2(rightStartX, ctrlY));
        if (ModCardWidget.DrawHeaderPillButton("fav", FontAwesomeIcon.Star, string.Empty, active: _favoritesOnly, ghost: true))
            _favoritesOnly = !_favoritesOnly;
        if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.TextUnformatted(_favoritesOnly ? "显示全部衣服" : "仅看收藏"); ImGui.EndTooltip(); }

        ImGui.SameLine(0, btnGap);
        if (ModCardWidget.DrawHeaderPillButton("import", FontAwesomeIcon.Plus, isCompactWidth ? string.Empty : "收录", accentCyan: true, showNotifyDot: newModCount > 0))
            _openImportModal = true;
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(newModCount > 0 ? $"从 Penumbra 收录（发现 {newModCount} 个新安装 Mod）" : "从 Penumbra 挑选衣服加入衣橱");
            ImGui.EndTooltip();
        }

        ImGui.SameLine(0, btnGap);
        bool isPortrait = _v3.State.PortraitMode;
        if (ModCardWidget.DrawHeaderPillButton("portrait", isPortrait ? FontAwesomeIcon.Expand : FontAwesomeIcon.Columns, string.Empty, active: isPortrait, ghost: true))
            TogglePortraitMode(!isPortrait);
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(isPortrait ? "切换为横版宽窗模式" : "切换为竖版贴边模式");
            ImGui.EndTooltip();
        }

        ImGui.SameLine(0, btnGap);
        if (ModCardWidget.DrawHeaderPillButton("more", FontAwesomeIcon.EllipsisH, string.Empty, active: _batchMode, ghost: true))
            ImGui.OpenPopup("##HeaderMoreMenu");

        if (ImGui.BeginPopup("##HeaderMoreMenu"))
        {
            if (ImGui.MenuItem(isPortrait ? "切换到横版宽窗" : "切换到竖版贴边模式"))
                TogglePortraitMode(!isPortrait);
            if (isCompactWidth && ImGui.MenuItem("我的搭配"))
                _openPresetsModal = true;
            ImGui.Separator();
            if (ImGui.BeginMenu("排序方式"))
            {
                if (ImGui.MenuItem("最新导入", string.Empty, _sortMode == 0)) _sortMode = 0;
                if (ImGui.MenuItem("名称 A-Z", string.Empty, _sortMode == 1)) _sortMode = 1;
                if (ImGui.MenuItem("自定义排序", string.Empty, _sortMode == 2)) _sortMode = 2;
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("画廊尺寸"))
            {
                if (ImGui.MenuItem("单列超大海报（1 列）", string.Empty, _gridColumns == 1)) _gridColumns = 1;
                if (ImGui.MenuItem("大图（每行 2 件）", string.Empty, _gridColumns == 2)) _gridColumns = 2;
                if (ImGui.MenuItem("标准（每行 3 件）", string.Empty, _gridColumns == 3)) _gridColumns = 3;
                if (ImGui.MenuItem("紧凑（每行 4 件）", string.Empty, _gridColumns == 4)) _gridColumns = 4;
                ImGui.EndMenu();
            }
            ImGui.Separator();
            if (ImGui.MenuItem(_batchMode ? "退出多选整理" : "多选整理"))
            {
                _batchMode = !_batchMode;
                if (!_batchMode) _batchSelected.Clear();
            }
            if (ImGui.MenuItem("衣橱设置")) _openSettingsModal = true;
            if (ImGui.MenuItem("已隐藏回收站")) _openRecycleModal = true;
            ImGui.EndPopup();
        }

        ImGui.SameLine(0, btnGap);
        if (ModCardWidget.DrawHeaderPillButton("close", FontAwesomeIcon.Times, string.Empty, ghost: true))
            IsOpen = false;

        return headerH;
    }

    private void DrawMainArea(IReadOnlyList<ModEntry> allEntries, float contentW, float height, bool isCompactWidth)
    {
        if (_activeGallery != "衣橱")
        {
            DrawSavedGallery(contentW, height);
            return;
        }
        bool showSubCol = _activeCustomCategoryId == null && BuiltInSubCategories.ContainsKey(_activePrimary);
        float primaryW = Theme.Scale(isCompactWidth ? 86f : 134f);
        float subW = showSubCol ? Theme.Scale(isCompactWidth ? 72f : 102f) : 0f;
        float gap = Theme.Scale(6f);
        float spacing = showSubCol ? gap * 2f : gap;
        float gridW = Math.Max(Theme.Scale(170f), contentW - primaryW - subW - spacing);
        var dl = ImGui.GetWindowDrawList();
        uint divCol = Theme.HexToU32(Theme.HexBorderSubtle, 0xCC);
        float topY = ImGui.GetCursorScreenPos().Y;

        if (_v3.State.SidebarOnRight)
        {
            DrawCardGridPane(allEntries, gridW, height, isCompactWidth);
            if (showSubCol)
            {
                ImGui.SameLine(0, gap);
                float divX = Theme.Snap(ImGui.GetCursorScreenPos().X - gap * 0.5f);
                dl.AddLine(new Vector2(divX, topY), new Vector2(divX, topY + height), divCol, 1f);
                DrawSubCategoryPane(subW, height);
            }
            ImGui.SameLine(0, gap);
            float divX2 = Theme.Snap(ImGui.GetCursorScreenPos().X - gap * 0.5f);
            dl.AddLine(new Vector2(divX2, topY), new Vector2(divX2, topY + height), divCol, 1f);
            DrawPrimarySidebarPane(allEntries, primaryW, height);
        }
        else
        {
            DrawPrimarySidebarPane(allEntries, primaryW, height);
            if (showSubCol)
            {
                ImGui.SameLine(0, gap);
                float divX = Theme.Snap(ImGui.GetCursorScreenPos().X - gap * 0.5f);
                dl.AddLine(new Vector2(divX, topY), new Vector2(divX, topY + height), divCol, 1f);
                DrawSubCategoryPane(subW, height);
            }
            ImGui.SameLine(0, gap);
            float divX2 = Theme.Snap(ImGui.GetCursorScreenPos().X - gap * 0.5f);
            dl.AddLine(new Vector2(divX2, topY), new Vector2(divX2, topY + height), divCol, 1f);
            DrawCardGridPane(allEntries, gridW, height, isCompactWidth);
        }
    }

    private void DrawSavedGallery(float width, float height)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.Scale(14f, 12f));
        ImGui.BeginChild("##SavedGallery", new Vector2(width, height), false);
        bool characters = _activeGallery == "角色";
        if (ImGui.Button(characters ? "+ 保存当前角色" : "+ 保存当前搭配"))
        {
            if (characters) { _saveCardName = _objectTable.LocalPlayer?.Name.TextValue ?? "新角色卡"; _openSaveCardModal = true; }
            else { _savePresetName = string.Empty; _openSavePresetModal = true; }
        }
        ImGui.SameLine(0, Theme.Scale(10f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.ColMuted, characters ? "点击角色卡切换 500 层底模并保留身上服装" : "点击搭配卡一键换上整套穿搭");
        ImGui.Spacing();

        float availW = Math.Max(Theme.Scale(200f), ImGui.GetContentRegionAvail().X);
        float gap = Theme.Scale(12f);
        int cols = Math.Max(2, (int)Math.Floor((availW + gap) / (Theme.Scale(184f) + gap)));
        float cardW = Math.Max(Theme.Scale(130f), (availW - gap * (cols - 1)) / cols);
        float cardH = cardW * 4f / 3f;

        if (characters)
        {
            var cards = _config.CharacterCards.ToList();
            if (cards.Count == 0)
            {
                ImGui.Spacing();
                ImGui.TextColored(Theme.ColMuted, "还没有角色卡，点击上方「+ 保存当前角色」创建第一张跨种族角色卡。");
            }
            for (int i = 0; i < cards.Count; i++)
            {
                var card = cards[i];
                if (i % cols != 0) ImGui.SameLine(0, gap);
                ImGui.PushID(card.Id);
                ImGui.BeginGroup();
                var coverTex = !string.IsNullOrWhiteSpace(card.CoverImagePath)
                    ? _coverCache.TryGetTexture(card.CoverImagePath)
                    : null;
                bool isActive = string.Equals(_config.ActiveCharacterCardId, card.Id, StringComparison.OrdinalIgnoreCase);
                var interaction = ModCardWidget.DrawModCard(new ModCardViewModel
                {
                    Id = card.Id,
                    Title = card.Name,
                    CoverTexture = coverTex,
                    IsWorn = isActive,
                    PlaceholderSubtext = string.IsNullOrWhiteSpace(card.Note)
                        ? card.RaceDisplayName
                        : $"{card.RaceDisplayName} · {card.Note}",
                }, cardW, cardH);
                if (interaction.CardClicked)
                {
                    _config.ActiveCharacterCardId = card.Id;
                    _saveConfig();
                    if (!string.IsNullOrWhiteSpace(card.CustomizeJson))
                        _appearance.ApplyCustomizeJson(card.CustomizeJson, card.IncludeHair);
                    _wardrobe.ApplyCharacterCardBaseLayer(card.BoundModDirs, null, out var feedback);
                    ShowToast(feedback, false, 4);
                }
                if (ImGui.BeginPopupContextItem($"##char_ctx_{card.Id}"))
                {
                    if (ImGui.MenuItem("删除角色卡"))
                    {
                        _config.CharacterCards.RemoveAll(c => c.Id == card.Id);
                        if (string.Equals(_config.ActiveCharacterCardId, card.Id, StringComparison.OrdinalIgnoreCase))
                            _config.ActiveCharacterCardId = string.Empty;
                        _saveConfig();
                        ShowToast($"已删除角色卡「{card.Name}」");
                    }
                    ImGui.EndPopup();
                }
                ImGui.EndGroup();
                ImGui.PopID();
            }
        }
        else
        {
            var presets = _config.Presets.ToList();
            if (presets.Count == 0)
            {
                ImGui.Spacing();
                ImGui.TextColored(Theme.ColMuted, "还没有已保存的搭配，在衣橱试穿满意后点击「保存当前搭配」。");
            }
            for (int i = 0; i < presets.Count; i++)
            {
                var preset = presets[i];
                if (i % cols != 0) ImGui.SameLine(0, gap);
                ImGui.PushID(preset.Id);
                ImGui.BeginGroup();
                string? coverPath = null;
                var firstModDir = preset.EnabledMods.FirstOrDefault()?.ModDir;
                if (!string.IsNullOrWhiteSpace(firstModDir))
                {
                    var paths = _previewCache.GetPreviewPaths(firstModDir);
                    if (paths.Count > 0) coverPath = paths[0];
                }
                var coverTex = !string.IsNullOrWhiteSpace(coverPath) ? _coverCache.TryGetTexture(coverPath) : null;
                var interaction = ModCardWidget.DrawModCard(new ModCardViewModel
                {
                    Id = preset.Id,
                    Title = preset.Name,
                    CoverTexture = coverTex,
                    PlaceholderSubtext = string.IsNullOrWhiteSpace(preset.Note)
                        ? $"{preset.EnabledMods.Count} 件单品"
                        : preset.Note,
                }, cardW, cardH);
                if (interaction.CardClicked)
                {
                    _presetService.ApplyPreset(preset, out var feedback);
                    ShowToast(feedback);
                }
                if (ImGui.BeginPopupContextItem($"##preset_ctx_{preset.Id}"))
                {
                    if (ImGui.MenuItem("删除搭配"))
                    {
                        _config.Presets.RemoveAll(p => p.Id == preset.Id);
                        _saveConfig();
                        ShowToast($"已删除搭配「{preset.Name}」");
                    }
                    ImGui.EndPopup();
                }
                ImGui.EndGroup();
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    private void DrawPrimarySidebarPane(IReadOnlyList<ModEntry> allEntries, float width, float height)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSidebarBg);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Theme.Scale(4f, 4f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.Scale(6f, 6f));
        ImGui.BeginChild("##PrimarySidebar", new Vector2(width, height), false);

        var included = _v3.State.WardrobeIncludedDirs;
        var hidden = _v3.State.HiddenModDirs;
        var archived = _v3.State.ArchivedModDirs;
        var activeMods = allEntries.Where(m => included.Contains(m.DirectoryName) && !hidden.Contains(m.DirectoryName) && !archived.Contains(m.DirectoryName)).ToList();

        float itemW = Math.Max(Theme.Scale(60f), ImGui.GetContentRegionAvail().X);
        bool onRight = _v3.State.SidebarOnRight;

        foreach (var (key, label, _, _) in PrimarySlots)
        {
            bool active = _activeCustomCategoryId == null && _activePrimary == key;
            int count = key == "all" ? activeMods.Count : activeMods.Count(m => MatchesPrimarySlot(m, key));
            if (key != "all" && count == 0) continue;
            if (ModCardWidget.DrawCategoryTab($"p_{key}", label, active, itemW, isSecondary: false, icon: null, badgeCount: 0, accentOnRight: onRight))
            {
                _activePrimary = key;
                _activeCustomCategoryId = null;
                _activeSubCategory = "全部";
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var customCats = _v3.State.CustomCategories.Where(c => !c.IsDeleted).ToList();
        foreach (var cat in customCats)
        {
            bool active = _activeCustomCategoryId == cat.Id;
            if (ModCardWidget.DrawCategoryTab($"c_{cat.Id}", cat.Name, active, itemW, isSecondary: false, icon: null, badgeCount: 0, accentOnRight: onRight))
            {
                _activeCustomCategoryId = cat.Id;
                _activeSubCategory = "全部";
            }
            if (ModCardWidget.TryAcceptDropOnLastItem(DragPayloadModCard, out var droppedModDir)
                && !string.IsNullOrWhiteSpace(droppedModDir))
            {
                _v3.SetModInCustomCategory(cat.Id, droppedModDir, true);
                ShowToast($"已加入分类「{cat.Name}」", true);
            }
            if (ImGui.BeginPopupContextItem($"##cat_ctx_{cat.Id}"))
            {
                if (ImGui.MenuItem("重命名")) { _renameCatId = cat.Id; _renameCatName = cat.Name; _openRenameCatModal = true; }
                if (ImGui.MenuItem("上移")) _v3.MoveCategory(cat.Id, -1);
                if (ImGui.MenuItem("下移")) _v3.MoveCategory(cat.Id, 1);
                if (ImGui.MenuItem("删除分类"))
                {
                    _v3.DeleteCategory(cat.Id);
                    if (_activeCustomCategoryId == cat.Id) _activeCustomCategoryId = null;
                    ShowToast($"已删除分类「{cat.Name}」（Mod 保留）", true);
                }
                ImGui.EndPopup();
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        bool archiveActive = string.Equals(_activePrimary, "archive", StringComparison.OrdinalIgnoreCase);
        if (ModCardWidget.DrawCategoryTab("p_archive", "收纳", archiveActive, itemW, isSecondary: false, icon: null, accentOnRight: onRight))
        {
            _activePrimary = "archive";
            _activeCustomCategoryId = null;
            _activeSubCategory = "全部";
        }

        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColCyan);
        if (ImGui.Selectable("+ 新建分类", false, ImGuiSelectableFlags.None, new Vector2(itemW, Theme.Scale(24f))))
        {
            _newCatName = string.Empty;
            _openNewCatModal = true;
        }
        ImGui.PopStyleColor();

        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(1);
    }

    private void DrawSubCategoryPane(float width, float height)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSubSidebarBg);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Theme.Scale(4f, 4f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.Scale(6f, 6f));
        ImGui.BeginChild("##SubSidebar", new Vector2(width, height), false);

        float itemW = Math.Max(Theme.Scale(52f), ImGui.GetContentRegionAvail().X);
        bool onRight = _v3.State.SidebarOnRight;

        var list = new List<string> { "全部" };
        if (BuiltInSubCategories.TryGetValue(_activePrimary, out var builtIns))
            list.AddRange(builtIns.Select(b => b.Name));

        foreach (var customSub in _v3.State.SubcategoryOverrides.Values
            .Where(v => !string.IsNullOrWhiteSpace(v) && !list.Contains(v))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            list.Add(customSub);
        }

        foreach (var sub in list)
        {
            bool active = string.Equals(_activeSubCategory, sub, StringComparison.OrdinalIgnoreCase);
            if (ModCardWidget.DrawCategoryTab($"s_{sub}", sub, active, itemW, isSecondary: true, accentOnRight: onRight))
                _activeSubCategory = sub;
        }

        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColMuted);
        if (ImGui.Selectable("+ 添加", false, ImGuiSelectableFlags.None, new Vector2(itemW, Theme.Scale(22f))))
        {
            _newSubCatName = string.Empty;
            _openNewSubCatModal = true;
        }
        ImGui.PopStyleColor();

        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(1);
    }

    private void DrawCardGridPane(IReadOnlyList<ModEntry> allEntries, float width, float height, bool isCompactWidth)
    {
        ImGui.BeginChild("##CardGrid", new Vector2(width, height), false);

        if (_v3.State.WardrobeIncludedDirs.Count == 0 && _v3.State.Bundles.Count == 0)
        {
            var avail = ImGui.GetContentRegionAvail();
            ImGui.SetCursorPosY(avail.Y * 0.34f);
            CenterText("衣橱目前是空的", Theme.ColText);
            ImGui.Spacing();
            CenterText(isCompactWidth ? "点下方按钮从 Penumbra 挑选衣服" : "你可以点击下方按钮或顶栏「+ 收录」，从 Penumbra 挑选想穿的衣服", Theme.ColMuted);
            ImGui.Spacing();
            ImGui.Spacing();
            float btnW = Math.Min(avail.X - Theme.Scale(20f), Theme.Scale(204f));
            ImGui.SetCursorPosX((avail.X - btnW) * 0.5f);
            ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColCyan);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.ColCyan);
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColDarkText);
            if (ImGui.Button("+ 从 Penumbra 收录", new Vector2(btnW, Theme.Scale(38f)))) _openImportModal = true;
            ImGui.PopStyleColor(3);
            ImGui.EndChild();
            return;
        }

        var currentRace = GetCurrentRaceCode();
        bool isHeadOrHair = _activeCustomCategoryId == null && (_activePrimary == "head" || _activePrimary == "hair");
        if (isHeadOrHair)
        {
            var raceLabel = string.IsNullOrWhiteSpace(currentRace)
                ? "仅看当前种族可用"
                : $"仅看当前种族可用（{RaceCatalog.GetRaceDisplayName(currentRace)}）";
            ImGui.Checkbox(raceLabel, ref _raceCompatibleOnly);
            ImGui.Spacing();
        }

        var scope = PrimarySlots.FirstOrDefault(p => p.Key == _activePrimary).Scope;
        var cards = BuildVisibleEntries(allEntries, scope, currentRace, isHeadOrHair);

        if (cards.Count == 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(Theme.ColMuted, "当前筛选条件下没有衣服。");
            ImGui.EndChild();
            return;
        }

        int cols = isCompactWidth ? Math.Clamp(_gridColumns, 1, 2) : Math.Clamp(_gridColumns, 1, 4);
        float gap = Theme.Scale(isCompactWidth ? 10f : Theme.CardGap);
        float cardW = Theme.Snap(Math.Max(Theme.Scale(96f), (ImGui.GetContentRegionAvail().X - gap * (cols - 1) - Theme.Scale(6f)) / cols));
        float cardH = Theme.Snap(cardW * Theme.CardAspectRatio);

        int rows = (cards.Count + cols - 1) / cols;
        IReadOnlyList<string>? visibleOrder = _sortMode == 2 ? cards.Select(c => c.DirectoryName).ToList() : null;
        var clipper = new ImGuiListClipper();
        clipper.Begin(rows, cardH + gap);
        while (clipper.Step())
        {
            for (int r = (int)clipper.DisplayStart; r < clipper.DisplayEnd; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    int idx = r * cols + c;
                    if (idx >= cards.Count) break;
                    if (c > 0) ImGui.SameLine(0, gap);
                    DrawModCardItem(cards[idx], scope, currentRace, isHeadOrHair, cardW, cardH, visibleOrder);
                }
            }
        }
        clipper.End();

        DrawOptionsPopoverIfOpen(currentRace);
        ImGui.EndChild();
    }

    private void DrawModCardItem(ModEntry mod, WardrobeApplyScope scope, string? currentRace, bool isHeadOrHair, float cardW, float cardH, IReadOnlyList<string>? visibleOrder)
    {
        bool isWorn = _wardrobe.ActiveTemporaryMods.Values.Contains(mod.DirectoryName, StringComparer.OrdinalIgnoreCase);
        bool isPicked = _batchSelected.Contains(mod.DirectoryName);
        bool raceIncompatible = isHeadOrHair && !string.IsNullOrWhiteSpace(currentRace) && !_wardrobe.IsModCompatibleWithRace(mod, scope, currentRace);
        bool isMultiSlot = mod.VanillaItems != null && mod.VanillaItems.Select(i => i.EquipSlotCategory).Distinct().Count() >= 2;
        bool hasOptions = mod.OptionGroups != null && mod.OptionGroups.Count > 0;

        var previewPaths = _previewCache.GetPreviewPaths(mod.DirectoryName);
        if (previewPaths.Count == 0 && mod.DiscoveredEmbeddedImages.Count > 0)
            _previewCache.EnsureEmbeddedThumbnailsAsync(mod.DirectoryName, mod.DiscoveredEmbeddedImages);

        var coverTex = previewPaths.Count > 0 ? _coverCache.TryGetTexture(previewPaths[0]) : null;

        ImGui.PushID(mod.DirectoryName);
        ImGui.BeginGroup();
        var interaction = ModCardWidget.DrawModCard(new ModCardViewModel
        {
            Id = mod.DirectoryName,
            Title = mod.DisplayName,
            PlaceholderSubtext = mod.Author,
            CoverTexture = coverTex,
            IsWorn = isWorn,
            IsFavorite = _config.FavoriteModDirs.Contains(mod.DirectoryName),
            IsSelected = isPicked,
            IsMultiSlotSet = isMultiSlot,
            HasOptions = hasOptions,
            IsOptionsOpen = string.Equals(_optionsModDir, mod.DirectoryName, StringComparison.OrdinalIgnoreCase),
            IsRaceIncompatible = raceIncompatible,
            DragPayloadType = DragPayloadModCard,
            DragPayloadData = mod.DirectoryName,
            EnableDropTarget = _sortMode == 2,
        }, cardW, cardH);

        if (!string.IsNullOrWhiteSpace(interaction.DroppedPayloadData) && _sortMode == 2 && visibleOrder != null)
        {
            if (_v3.ReorderCustomSortOrder(interaction.DroppedPayloadData, mod.DirectoryName, visibleOrder))
                ShowToast("已调整自定义排序", true);
        }

        if (interaction.GearClicked)
        {
            _optionsModDir = mod.DirectoryName;
            ImGui.OpenPopup("##OptionsPopover");
        }
        else if (interaction.CardClicked)
        {
            if (_batchMode || ImGui.IsKeyDown(ImGuiKey.ModCtrl))
            {
                _batchMode = true;
                if (!_batchSelected.Add(mod.DirectoryName)) _batchSelected.Remove(mod.DirectoryName);
            }
            else if (raceIncompatible)
            {
                ShowToast("当前种族不适配该物品，已拦截穿戴");
            }
            else
            {
                var applyScope = _activeCustomCategoryId != null ? WardrobeApplyScope.OutfitSet : scope;
                if (_wardrobe.ApplyModInScope(mod, applyScope, currentRace, out var fb, out var warn))
                    ShowToast(string.IsNullOrWhiteSpace(warn) ? fb : $"{fb}（{warn}）", false, 4);
                else
                    ShowToast(fb, false, 4);
            }
        }

        ImGui.EndGroup();
        ImGui.OpenPopupOnItemClick("##CardCtx", ImGuiPopupFlags.MouseButtonRight);
        if (ImGui.BeginPopup("##CardCtx"))
        {
            if (ImGui.MenuItem("一键抓拍当前画面为封面"))
            {
                foreach (var p in previewPaths) _coverCache.Invalidate(p);
                _lastCaptureModDir = mod.DirectoryName;
                bool ok = _autoCapture.StartSingleCapture(mod, out var fb, scope, alreadyWearing: isWorn);
                ShowToast(ok ? "已启动单拍封面" : fb);
            }
            bool isFav = _config.FavoriteModDirs.Contains(mod.DirectoryName);
            if (ImGui.MenuItem(isFav ? "取消收藏" : "加入收藏"))
            {
                if (isFav) _config.FavoriteModDirs.Remove(mod.DirectoryName);
                else _config.FavoriteModDirs.Add(mod.DirectoryName);
                _saveConfig();
            }
            bool isPin = _config.PinnedModDirs.Contains(mod.DirectoryName, StringComparer.OrdinalIgnoreCase);
            if (ImGui.MenuItem(isPin ? "取消置顶" : "置顶显示"))
            {
                if (isPin) _config.PinnedModDirs.RemoveAll(d => string.Equals(d, mod.DirectoryName, StringComparison.OrdinalIgnoreCase));
                else _config.PinnedModDirs.Insert(0, mod.DirectoryName);
                _saveConfig();
            }
            if (_v3.State.CustomCategories.Any(c => !c.IsDeleted) && ImGui.BeginMenu("自定义分类"))
            {
                foreach (var cat in _v3.State.CustomCategories.Where(c => !c.IsDeleted))
                {
                    bool inCat = cat.ModDirs.Contains(mod.DirectoryName);
                    if (ImGui.MenuItem(cat.Name, string.Empty, inCat))
                        _v3.SetModInCustomCategory(cat.Id, mod.DirectoryName, !inCat);
                }
                ImGui.EndMenu();
            }
            if (BuiltInSubCategories.TryGetValue(_activePrimary, out var subDefs) && ImGui.BeginMenu("修改二级分类"))
            {
                foreach (var (subName, _) in subDefs)
                {
                    if (ImGui.MenuItem(subName))
                    {
                        _v3.SetSubcategory(mod.DirectoryName, subName);
                        ShowToast($"已归入「{subName}」", true);
                    }
                }
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("管理显示部位"))
            {
                foreach (var (sKey, sLabel, _, _) in PrimarySlots.Skip(1))
                {
                    bool visible = MatchesPrimarySlot(mod, sKey);
                    if (ImGui.MenuItem(sLabel, string.Empty, visible))
                        _v3.SetSlotVisibility(mod.DirectoryName, sKey, !visible);
                }
                ImGui.EndMenu();
            }
            ImGui.Separator();
            if (ImGui.MenuItem("移出衣橱（不删文件）"))
            {
                _v3.SetIncluded(mod.DirectoryName, false);
                ShowToast($"已将「{mod.DisplayName}」移出衣橱", true);
            }
            if (_v3.IsArchived(mod.DirectoryName))
            {
                if (ImGui.MenuItem("移回衣橱")) { _v3.SetArchived(mod.DirectoryName, false); ShowToast($"已将「{mod.DisplayName}」移回衣橱", true); }
            }
            else if (ImGui.MenuItem("移入收纳"))
            {
                _v3.SetArchived(mod.DirectoryName, true);
                ShowToast($"已将「{mod.DisplayName}」移入收纳", true);
            }
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private List<ModEntry> BuildVisibleEntries(IReadOnlyList<ModEntry> all, WardrobeApplyScope scope, string? currentRace, bool isHeadOrHair)
    {
        var included = _v3.State.WardrobeIncludedDirs;
        var hidden = _v3.State.HiddenModDirs;
        var archived = _v3.State.ArchivedModDirs;

        var customCat = _activeCustomCategoryId != null
            ? _v3.State.CustomCategories.FirstOrDefault(c => c.Id == _activeCustomCategoryId && !c.IsDeleted)
            : null;

        IEnumerable<ModEntry> q = all.Where(m => included.Contains(m.DirectoryName) && !hidden.Contains(m.DirectoryName)
            && (string.Equals(_activePrimary, "archive", StringComparison.OrdinalIgnoreCase) ? archived.Contains(m.DirectoryName) : !archived.Contains(m.DirectoryName)));

        if (customCat != null)
        {
            q = q.Where(m => customCat.ModDirs.Contains(m.DirectoryName));
        }
        else if (_activePrimary != "all" && _activePrimary != "archive")
        {
            q = q.Where(m => MatchesPrimarySlot(m, _activePrimary));
            if (_activeSubCategory != "全部")
                q = q.Where(m => string.Equals(ResolveModSubCategory(m, _activePrimary), _activeSubCategory, StringComparison.OrdinalIgnoreCase));
        }

        if (_favoritesOnly)
            q = q.Where(m => _config.FavoriteModDirs.Contains(m.DirectoryName));

        if (!string.IsNullOrWhiteSpace(_search))
        {
            var term = _search.Trim();
            q = q.Where(m => m.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || m.Author.Contains(term, StringComparison.OrdinalIgnoreCase)
                || m.DirectoryName.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        if (isHeadOrHair && _raceCompatibleOnly && !string.IsNullOrWhiteSpace(currentRace))
            q = q.Where(m => _wardrobe.IsModCompatibleWithRace(m, scope, currentRace));

        var pinned = _config.PinnedModDirs;
        var customOrder = _v3.State.CustomSortOrder;

        return _sortMode switch
        {
            1 => q.OrderBy(m => pinned.Contains(m.DirectoryName, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
                  .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            2 => q.OrderBy(m => pinned.Contains(m.DirectoryName, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
                  .ThenBy(m =>
                  {
                      int i = customOrder.FindIndex(d => string.Equals(d, m.DirectoryName, StringComparison.OrdinalIgnoreCase));
                      return i < 0 ? int.MaxValue : i;
                  })
                  .ThenByDescending(m => m.LastWriteTimeUtc).ToList(),
            _ => q.OrderBy(m => pinned.Contains(m.DirectoryName, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
                  .ThenByDescending(m => m.LastWriteTimeUtc).ToList(),
        };
    }

    private bool MatchesPrimarySlot(ModEntry mod, string primaryKey)
    {
        return ModIndexService.IsVisibleInSlot(mod, primaryKey, _v3.State.SlotVisibilityOverrides);
    }

    private string ResolveModSubCategory(ModEntry mod, string primaryKey)
    {
        if (_v3.State.SubcategoryOverrides.TryGetValue(mod.DirectoryName, out var ov) && !string.IsNullOrWhiteSpace(ov))
            return ov;
        if (!BuiltInSubCategories.TryGetValue(primaryKey, out var rules)) return "其他";
        var text = $"{mod.DisplayName} {mod.DirectoryName} {mod.Description}";
        foreach (var (name, keywords) in rules)
        {
            if (keywords.Length > 0 && keywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase)))
                return name;
        }
        return "其他";
    }

    private void DrawOptionsPopoverIfOpen(string? currentRace)
    {
        if (string.IsNullOrWhiteSpace(_optionsModDir)) return;
        ImGui.SetNextWindowSizeConstraints(Theme.Scale(280f, 120f), Theme.Scale(420f, 480f));
        if (!ImGui.BeginPopup("##OptionsPopover"))
        {
            _optionsModDir = null;
            return;
        }

        var mod = _index.GetAllEntriesSnapshot().FirstOrDefault(m => string.Equals(m.DirectoryName, _optionsModDir, StringComparison.OrdinalIgnoreCase));
        if (mod == null) { ImGui.CloseCurrentPopup(); ImGui.EndPopup(); _optionsModDir = null; return; }

        ImGui.TextColored(Theme.ColText, mod.DisplayName);
        ImGui.SameLine(0, Theme.Scale(Theme.Space16));
        if (ImGui.SmallButton("恢复默认"))
        {
            _v3.Mutate(s => s.ModSavedOptions.Remove(mod.DirectoryName));
            ShowToast("已恢复该 Mod 记忆选项为默认", true);
        }
        ImGui.Separator();

        foreach (var grp in mod.OptionGroups)
        {
            if (grp.Options == null || grp.Options.Count == 0) continue;
            string currentVal = grp.Options[0];
            if (_v3.State.ModSavedOptions.TryGetValue(mod.DirectoryName, out var savedMap)
                && savedMap.TryGetValue(grp.GroupName, out var savedOpts)
                && savedOpts.Count > 0)
            {
                currentVal = savedOpts[0];
            }

            ImGui.SetNextItemWidth(Theme.Scale(210f));
            if (ImGui.BeginCombo($"{grp.GroupName}##opt_{grp.GroupName}", currentVal))
            {
                foreach (var opt in grp.Options)
                {
                    if (ImGui.Selectable(opt, string.Equals(opt, currentVal, StringComparison.OrdinalIgnoreCase)))
                    {
                        _v3.Mutate(s =>
                        {
                            if (!s.ModSavedOptions.TryGetValue(mod.DirectoryName, out var map))
                                s.ModSavedOptions[mod.DirectoryName] = map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                            map[grp.GroupName] = new List<string> { opt };
                        });
                        _wardrobe.UpdateActiveTemporarySubOption(mod, grp.GroupName, opt, currentRace, out var fb);
                        ShowToast(fb, false, 3);
                    }
                }
                ImGui.EndCombo();
            }
        }
        ImGui.EndPopup();
    }

    private void DrawBatchBar(float contentW)
    {
        ImGui.Separator();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.ColCyan, $"已选 {_batchSelected.Count} 件");
        ImGui.SameLine();
        if (ImGui.Button("合并为套装") && _batchSelected.Count >= 2)
        {
            _mergeName = "自定义套装";
            _openMergeModal = true;
        }
        ImGui.SameLine();
        if (ImGui.Button("批量收藏") && _batchSelected.Count > 0)
        {
            foreach (var d in _batchSelected) _config.FavoriteModDirs.Add(d);
            _saveConfig();
            ShowToast($"已收藏 {_batchSelected.Count} 件");
        }
        ImGui.SameLine();
        if (ImGui.Button("批量移出衣橱") && _batchSelected.Count > 0)
        {
            var dirs = _batchSelected.ToList();
            _v3.Mutate(s => { foreach (var d in dirs) s.WardrobeIncludedDirs.Remove(d); });
            _batchSelected.Clear();
            ShowToast($"已移出 {dirs.Count} 件", true);
        }
        ImGui.SameLine();
        if (ImGui.Button("退出多选")) { _batchMode = false; _batchSelected.Clear(); }
    }

    private void DrawTryOnFooter(float contentW, bool isCompactWidth)
    {
        float barH = Theme.Scale(isCompactWidth ? 64f : 40f);
        float rounding = Theme.Scale(Theme.Rounding);
        var barMin = Theme.Snap(ImGui.GetCursorScreenPos());
        var barMax = Theme.Snap(new Vector2(barMin.X + contentW, barMin.Y + barH));
        var dl = ImGui.GetWindowDrawList();

        // 悬浮玻璃穿搭浮岛底板 + 顶部折光 + 暖金微边
        dl.AddRectFilled(barMin, barMax, Theme.HexToU32(Theme.HexHeaderBg, 0xE6), rounding, ImDrawFlags.RoundCornersAll);
        dl.AddRect(barMin, barMax, Theme.HexToU32(Theme.HexGold, 0x38), rounding, ImDrawFlags.RoundCornersAll, 1f);
        dl.AddLine(new Vector2(barMin.X + rounding, barMin.Y + 1f), new Vector2(barMax.X - rounding, barMin.Y + 1f), Theme.HexToU32(0xFFFFFF, 0x1E), 1f);

        var active = _wardrobe.ActiveTemporaryMods.ToList();
        if (!isCompactWidth)
        {
            float innerY = Theme.Snap(barMin.Y + (barH - Theme.Scale(26f)) * 0.5f);
            ImGui.SetCursorScreenPos(new Vector2(barMin.X + Theme.Scale(12f), innerY));
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.ColGold, $"试穿 {active.Count}");

            foreach (var (scope, dir) in active.Take(3))
            {
                ImGui.SameLine(0, Theme.Scale(6f));
                var name = _index.GetAllEntriesSnapshot().FirstOrDefault(m => string.Equals(m.DirectoryName, dir, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? dir;
                if (ModCardWidget.DrawEquippedPill(scope.ToString(), WardrobeSlotService.GetScopeDisplayName(scope), name))
                {
                    _wardrobe.RemoveTemporarySlot(scope, out var fb);
                    ShowToast(fb, false, 3);
                }
            }

            float rightW = Theme.Scale(254f);
            ImGui.SetCursorScreenPos(new Vector2(Math.Max(ImGui.GetCursorScreenPos().X + Theme.Scale(8f), barMax.X - rightW - Theme.Scale(10f)), innerY));
            DrawTryOnActionButtons();
        }
        else
        {
            // 竖版紧凑双行浮岛：上行显示已试穿件数 + 最新一件可卸胶囊；下行三枚操作按钮不溢出
            float row1Y = Theme.Snap(barMin.Y + Theme.Scale(6f));
            ImGui.SetCursorScreenPos(new Vector2(barMin.X + Theme.Scale(10f), row1Y));
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.ColGold, $"试穿 {active.Count}");
            if (active.Count > 0)
            {
                var (scope, dir) = active[0];
                ImGui.SameLine(0, Theme.Scale(6f));
                var name = _index.GetAllEntriesSnapshot().FirstOrDefault(m => string.Equals(m.DirectoryName, dir, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? dir;
                if (ModCardWidget.DrawEquippedPill(scope.ToString(), WardrobeSlotService.GetScopeDisplayName(scope), name))
                {
                    _wardrobe.RemoveTemporarySlot(scope, out var fb);
                    ShowToast(fb, false, 3);
                }
            }

            float row2Y = Theme.Snap(barMin.Y + Theme.Scale(34f));
            ImGui.SetCursorScreenPos(new Vector2(barMin.X + Theme.Scale(10f), row2Y));
            DrawTryOnActionButtons();
        }
    }

    private void DrawTryOnActionButtons()
    {
        if (ImGui.Button(_hatVisible ? "头饰: 显示" : "头饰: 隐藏", new Vector2(Theme.Scale(86f), Theme.Scale(26f))))
        {
            _hatVisible = !_hatVisible;
            (_appearance as GlamourerAdapter)?.TrySetMetaState("Hat", _hatVisible);
        }
        ImGui.SameLine(0, Theme.Scale(6f));
        if (ImGui.Button("还原", new Vector2(Theme.Scale(58f), Theme.Scale(26f))))
        {
            if (!_wardrobe.RestoreBeforeWardrobe(out var fb))
            {
                if (fb.Contains("手动修改")) _openExternalRestoreConfirm = true;
                ShowToast(fb, false, 6);
            }
            else ShowToast(fb, false, 3);
        }
        ImGui.SameLine(0, Theme.Scale(6f));
        ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColGold);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.ColCyan);
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColDarkText);
        if (ImGui.Button("存为搭配", new Vector2(Theme.Scale(88f), Theme.Scale(26f))))
        {
            _savePresetName = $"搭配 {DateTime.Now:MM-dd HH:mm}";
            _openSavePresetModal = true;
        }
        ImGui.PopStyleColor(3);
    }

    private void DrawModals()
    {
        DrawImportModal();
        DrawSettingsModal();
        DrawSimplePopups();
    }

    private static string ExtractPenumbraParentFolder(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return string.Empty;
        var norm = rawPath.Replace('\\', '/').Trim('/');
        int lastSlash = norm.LastIndexOf('/');
        return lastSlash > 0 ? norm[..lastSlash] : string.Empty;
    }

    private void DrawImportModal()
    {
        if (_openImportModal)
        {
            ImGui.OpenPopup("从 Penumbra 收录##ImportModal");
            _openImportModal = false;
            _importPenumbraFolders = PenumbraSortOrderReader.ReadFromConfigDirectory(_penumbraConfigDir);
        }
        ImGui.SetNextWindowSize(Theme.Scale(880f, 600f), ImGuiCond.Appearing);
        bool open = true;
        if (!ImGui.BeginPopupModal("从 Penumbra 收录##ImportModal", ref open)) return;

        var all = _index.GetAllEntriesSnapshot();
        var notIncluded = all.Where(m => !_v3.State.WardrobeIncludedDirs.Contains(m.DirectoryName)).ToList();
        var wearable = notIncluded.Where(m => ModIndexService.IsGlamourerWearable(m) && !ModIndexService.IsPureWeaponMod(m)).ToList();
        int skippedCount = notIncluded.Count - wearable.Count;

        ImGui.TextColored(Theme.ColMuted, $"未收录 {notIncluded.Count} 个  ·  可试穿 {wearable.Count} 个  ·  自动跳过非穿搭/武器 {skippedCount} 个");
        ImGui.Spacing();

        // 顶部搜索与过滤行
        ImGui.SetNextItemWidth(Theme.Scale(260f));
        ImGui.InputTextWithHint("##ImportSearch", "搜索 Penumbra Mod 名称...", ref _importSearch, 128);
        ImGui.SameLine();
        ImGui.Checkbox("仅显示可试穿服装", ref _importWearableOnly);
        ImGui.SameLine();
        if (ImGui.Button(_importShowSkipped ? "收起说明" : "跳过说明")) _importShowSkipped = !_importShowSkipped;

        if (_importShowSkipped)
            ImGui.TextColored(Theme.ColMuted, $"自动跳过动作/音频/UI/特效/纯底模/纯武器共 {skippedCount} 个，取消勾选「仅显示可试穿服装」可手动强收。");

        // 部位筛选胶囊（不含武器）
        ImGui.Spacing();
        foreach (var (sKey, sLabel, _, _) in PrimarySlots)
        {
            bool activeSlot = _importSlotFilter == sKey;
            ImGui.PushStyleColor(ImGuiCol.Button, activeSlot ? Theme.ColCyanSoft : Theme.ColSectionBg);
            ImGui.PushStyleColor(ImGuiCol.Text, activeSlot ? Theme.ColGold : Theme.ColMuted);
            if (ImGui.SmallButton($"{sLabel}##imp_slot_{sKey}"))
                _importSlotFilter = sKey;
            ImGui.PopStyleColor(2);
            ImGui.SameLine(0, Theme.Scale(4f));
        }
        ImGui.NewLine();
        ImGui.Spacing();

        var basePool = (_importWearableOnly ? wearable : notIncluded).ToList();
        var folderByMod = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var folderCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int uncategorizedCount = 0;
        foreach (var m in basePool)
        {
            string folder = _importPenumbraFolders.TryGetValue(m.DirectoryName, out var raw)
                ? ExtractPenumbraParentFolder(raw)
                : string.Empty;
            folderByMod[m.DirectoryName] = folder;
            if (string.IsNullOrEmpty(folder))
            {
                uncategorizedCount++;
            }
            else
            {
                var parts = folder.Split('/', StringSplitOptions.RemoveEmptyEntries);
                string acc = string.Empty;
                for (int p = 0; p < parts.Length; p++)
                {
                    acc = p == 0 ? parts[p] : $"{acc}/{parts[p]}";
                    folderCounts[acc] = folderCounts.TryGetValue(acc, out var cnt) ? cnt + 1 : 1;
                }
            }
        }

        var candidates = basePool
            .Where(m =>
            {
                if (_importSelectedFolder == "__UNCAT__")
                    return string.IsNullOrEmpty(folderByMod[m.DirectoryName]);
                if (_importSelectedFolder != "__ALL__")
                {
                    var f = folderByMod[m.DirectoryName];
                    if (!(f.Equals(_importSelectedFolder, StringComparison.OrdinalIgnoreCase)
                          || f.StartsWith(_importSelectedFolder + "/", StringComparison.OrdinalIgnoreCase)))
                        return false;
                }
                return true;
            })
            .Where(m => _importSlotFilter == "all" || ModIndexService.IsVisibleInSlot(m, _importSlotFilter))
            .Where(m => string.IsNullOrWhiteSpace(_importSearch)
                || m.DisplayName.Contains(_importSearch, StringComparison.OrdinalIgnoreCase)
                || m.DirectoryName.Contains(_importSearch, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.LastWriteTimeUtc)
            .ToList();

        float bodyH = Math.Max(Theme.Scale(200f), ImGui.GetContentRegionAvail().Y - Theme.Scale(46f));
        float treeW = Theme.Scale(220f);

        // 左侧：Penumbra 真实虚拟文件夹树
        ImGui.BeginChild("##ImportFolderTree", new Vector2(treeW, bodyH), true);
        if (ImGui.Selectable($"全部文件夹##imp_all", _importSelectedFolder == "__ALL__"))
            _importSelectedFolder = "__ALL__";
        if (uncategorizedCount > 0 || !_importWearableOnly)
        {
            if (ImGui.Selectable($"未分类##imp_uncat", _importSelectedFolder == "__UNCAT__"))
                _importSelectedFolder = "__UNCAT__";
        }
        var sortedFolders = folderCounts.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var folderPath in sortedFolders)
        {
            if (_importWearableOnly && (!folderCounts.TryGetValue(folderPath, out var fc) || fc == 0))
                continue;
            int depth = folderPath.Count(c => c == '/');
            string leaf = depth > 0 ? folderPath[(folderPath.LastIndexOf('/') + 1)..] : folderPath;
            string indent = depth > 0 ? new string(' ', depth * 2) + "└ " : string.Empty;
            bool isSel = string.Equals(_importSelectedFolder, folderPath, StringComparison.OrdinalIgnoreCase);
            if (ImGui.Selectable($"{indent}{leaf}##imp_f_{folderPath}", isSel))
                _importSelectedFolder = folderPath;
        }
        ImGui.EndChild();

        ImGui.SameLine(0, Theme.Scale(8f));

        // 右侧：高对比勾选框 + 缩略图 + [Pen] 定位按钮
        ImGui.BeginChild("##ImportList", new Vector2(0, bodyH), true);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.18f, 0.18f, 0.21f, 1f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(0.26f, 0.25f, 0.29f, 1f));
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.ColGold);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Theme.ColGold);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);

        float rowH = Theme.Scale(44f);
        float thumbW = Theme.Scale(28f);
        float thumbH = Theme.Scale(36f);
        var clipper = new ImGuiListClipper();
        clipper.Begin(candidates.Count, rowH);
        while (clipper.Step())
        {
            for (int i = (int)clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                var mod = candidates[i];
                ImGui.PushID(mod.DirectoryName);
                float rowStartY = ImGui.GetCursorPosY();
                bool chk = _importChecked.Contains(mod.DirectoryName);
                ImGui.SetCursorPosY(rowStartY + Theme.Scale(8f));
                if (ImGui.Checkbox("##chk", ref chk))
                {
                    if (chk) _importChecked.Add(mod.DirectoryName);
                    else _importChecked.Remove(mod.DirectoryName);
                }

                // 缩略图
                ImGui.SameLine(0, Theme.Scale(6f));
                ImGui.SetCursorPosY(rowStartY + Theme.Scale(4f));
                var pPaths = _previewCache.GetPreviewPaths(mod.DirectoryName);
                if (pPaths.Count == 0 && mod.DiscoveredEmbeddedImages.Count > 0)
                    _previewCache.EnsureEmbeddedThumbnailsAsync(mod.DirectoryName, mod.DiscoveredEmbeddedImages);
                var tex = pPaths.Count > 0 ? _coverCache.TryGetTexture(pPaths[0]) : null;
                var imgMin = ImGui.GetCursorScreenPos();
                var imgMax = imgMin + new Vector2(thumbW, thumbH);
                var rowDl = ImGui.GetWindowDrawList();
                if (tex != null)
                {
                    rowDl.AddImageRounded(tex.Handle, imgMin, imgMax, Vector2.Zero, Vector2.One, 0xFFFFFFFFu, Theme.Scale(4f));
                }
                else
                {
                    rowDl.AddRectFilled(imgMin, imgMax, Theme.HexToU32(0x232227, 0xFF), Theme.Scale(4f));
                    rowDl.AddRect(imgMin, imgMax, Theme.HexToU32(0xFFFFFF, 0x18), Theme.Scale(4f));
                }
                ImGui.Dummy(new Vector2(thumbW, thumbH));

                // 名称 + 日期
                ImGui.SameLine(0, Theme.Scale(8f));
                ImGui.SetCursorPosY(rowStartY + Theme.Scale(11f));
                float penBtnW = Theme.Scale(46f);
                float nameMaxW = Math.Max(Theme.Scale(80f), ImGui.GetContentRegionAvail().X - penBtnW - Theme.Scale(10f));
                ImGui.TextUnformatted(ModCardWidget.TruncateWithEllipsis($"{mod.DisplayName}  ({mod.LastWriteTimeUtc.ToLocalTime():MM-dd})", nameMaxW));

                // [Pen] 一键定位到 Penumbra
                if (_penumbra != null)
                {
                    ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - penBtnW);
                    ImGui.SetCursorPosY(rowStartY + Theme.Scale(9f));
                    if (ImGui.SmallButton("Pen##openpen"))
                        _penumbra.TryOpenModInPenumbra(mod.DirectoryName, mod.DisplayName);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        ImGui.TextUnformatted("在 Penumbra 中定位并查看此 Mod");
                        ImGui.EndTooltip();
                    }
                }

                ImGui.SetCursorPosY(rowStartY + rowH);
                ImGui.PopID();
            }
        }
        clipper.End();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(4);
        ImGui.EndChild();

        ImGui.Spacing();
        if (ImGui.Button("全选当前筛选", new Vector2(Theme.Scale(116f), 0)))
        {
            foreach (var c in candidates) _importChecked.Add(c.DirectoryName);
        }
        ImGui.SameLine();
        if (ImGui.Button("清空勾选", new Vector2(Theme.Scale(88f), 0))) _importChecked.Clear();
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColCyan);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.ColCyan);
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColDarkText);
        if (ImGui.Button($"确认收录 ({_importChecked.Count})", new Vector2(Theme.Scale(140f), 0)) && _importChecked.Count > 0)
        {
            var toAdd = _importChecked.ToList();
            _v3.Mutate(s =>
            {
                foreach (var d in toAdd)
                {
                    s.WardrobeIncludedDirs.Add(d);
                    s.HiddenModDirs.Remove(d);
                }
            });
            _v3.AcknowledgePenumbraDirs(all.Select(m => m.DirectoryName));
            _importChecked.Clear();
            ShowToast($"已收录 {toAdd.Count} 件衣服到衣橱", true);
            ImGui.CloseCurrentPopup();
        }
        ImGui.PopStyleColor(3);
        ImGui.SameLine();
        if (ImGui.Button("取消", new Vector2(Theme.Scale(72f), 0))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    /// <summary>
    /// AeroFlight / POV+ 风格分组卡片式设置弹窗，所有常用选项一目了然。
    /// </summary>
    private void DrawSettingsModal()
    {
        if (_openSettingsModal) { ImGui.OpenPopup("Mixwell 设置##SettingsModal"); _openSettingsModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(460f, 400f), ImGuiCond.Appearing);
        bool open = true;
        if (!ImGui.BeginPopupModal("Mixwell 设置##SettingsModal", ref open)) return;

        // 区块 1：界面与布局
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSectionBg);
        ImGui.BeginChild("##SetLayout", new Vector2(0, Theme.Scale(142f)), true);
        ImGui.TextColored(Theme.ColCyan, "界面与布局");
        ImGui.Spacing();
        bool portrait = _v3.State.PortraitMode;
        if (ImGui.Checkbox("竖版贴边模式（纤细长条，适合摆在屏幕右侧）", ref portrait))
            TogglePortraitMode(portrait);
        bool onRight = _v3.State.SidebarOnRight;
        if (ImGui.Checkbox("分类栏放在右侧（取消则放左侧）", ref onRight))
        {
            _v3.Mutate(s => s.SidebarOnRight = onRight);
            ShowToast(onRight ? "已切换到右侧分类栏" : "已切换到左侧分类栏", true);
        }
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.ColMuted, "每行卡片数量");
        ImGui.SameLine();
        if (ImGui.RadioButton("2 列大图", _gridColumns == 2)) _gridColumns = 2;
        ImGui.SameLine();
        if (ImGui.RadioButton("3 列标准", _gridColumns == 3)) _gridColumns = 3;
        ImGui.SameLine();
        if (ImGui.RadioButton("4 列紧凑", _gridColumns == 4)) _gridColumns = 4;
        ImGui.EndChild();
        ImGui.PopStyleColor();

        ImGui.Spacing();

        // 区块 2：数据与索引
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSectionBg);
        ImGui.BeginChild("##SetData", new Vector2(0, Theme.Scale(102f)), true);
        ImGui.TextColored(Theme.ColCyan, "数据与索引");
        ImGui.Spacing();
        if (ImGui.Button("刷新 Penumbra 后台索引", new Vector2(Theme.Scale(180f), 0)))
        {
            _index.StartBackgroundScan(forceFullRescan: false);
            ShowToast("已开始后台增量刷新 Penumbra 索引");
        }
        ImGui.SameLine();
        if (ImGui.Button("打开已隐藏回收站", new Vector2(Theme.Scale(150f), 0)))
        {
            ImGui.CloseCurrentPopup();
            _openRecycleModal = true;
        }
        ImGui.TextColored(Theme.ColDim, "移出衣橱不会删除 Penumbra 原文件，随时可 Ctrl+Z 撤回。");
        ImGui.EndChild();
        ImGui.PopStyleColor();

        ImGui.Spacing();

        // 区块 3：兼容入口
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSectionBg);
        ImGui.BeginChild("##SetCompat", new Vector2(0, Theme.Scale(82f)), true);
        ImGui.TextColored(Theme.ColMuted, "兼容与回退");
        ImGui.Spacing();
        if (ImGui.Button("打开旧版主界面（v0.2.9.3 回退入口）", new Vector2(Theme.Scale(260f), 0)))
        {
            _openLegacyWindow();
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();

        ImGui.Spacing();
        if (ImGui.Button("完成", new Vector2(Theme.Scale(88f), 0))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawSimplePopups()
    {
        if (_openNewCatModal) { ImGui.OpenPopup("新建自定义分类##NewCat"); _openNewCatModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(340f, 130f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("新建自定义分类##NewCat", ImGuiWindowFlags.NoResize))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##NewCatInput", "输入分类名称，例如：古风 / 拍照...", ref _newCatName, 32);
            ImGui.Spacing();
            if (ImGui.Button("确定", new Vector2(Theme.Scale(88f), 0)) && !string.IsNullOrWhiteSpace(_newCatName))
            {
                _v3.AddCategory(_newCatName.Trim());
                ShowToast($"已新建分类「{_newCatName.Trim()}」", true);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openRenameCatModal) { ImGui.OpenPopup("重命名分类##RenameCat"); _openRenameCatModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(340f, 130f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("重命名分类##RenameCat", ImGuiWindowFlags.NoResize))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##RenameCatInput", ref _renameCatName, 32);
            ImGui.Spacing();
            if (ImGui.Button("保存", new Vector2(Theme.Scale(88f), 0)) && !string.IsNullOrWhiteSpace(_renameCatName))
            {
                _v3.RenameCategory(_renameCatId, _renameCatName.Trim());
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openNewSubCatModal) { ImGui.OpenPopup("添加二级分类##NewSubCat"); _openNewSubCatModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(340f, 130f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("添加二级分类##NewSubCat", ImGuiWindowFlags.NoResize))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##NewSubCatInput", "输入细分款式名...", ref _newSubCatName, 24);
            ImGui.Spacing();
            if (ImGui.Button("确定", new Vector2(Theme.Scale(88f), 0)) && !string.IsNullOrWhiteSpace(_newSubCatName))
            {
                _activeSubCategory = _newSubCatName.Trim();
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openSavePresetModal) { ImGui.OpenPopup("保存为我的搭配##SavePreset"); _openSavePresetModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(380f, 160f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("保存为我的搭配##SavePreset", ImGuiWindowFlags.NoResize))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##SavePresetInput", ref _savePresetName, 64);
            ImGui.Checkbox("同时保存当前发型", ref _savePresetIncludeHair);
            ImGui.Spacing();
            if (ImGui.Button("保存", new Vector2(Theme.Scale(88f), 0)) && !string.IsNullOrWhiteSpace(_savePresetName))
            {
                _presetService.SaveCurrentOutfit(_savePresetName.Trim(), _savePresetIncludeHair, out var fb);
                ShowToast(fb);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openSaveCardModal)
        {
            _saveCardBoundMods.Clear();
            _saveCardModFilter = string.Empty;
            ImGui.OpenPopup("保存当前角色卡##SaveCard");
            _openSaveCardModal = false;
        }
        ImGui.SetNextWindowSize(Theme.Scale(420f, 360f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("保存当前角色卡##SaveCard", ImGuiWindowFlags.NoResize))
        {
            ImGui.TextUnformatted("角色卡名称");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##SaveCardInput", ref _saveCardName, 48);
            ImGui.Spacing();

            ImGui.TextColored(Theme.ColMuted, $"绑定 500 层底模/面雕（已选 {_saveCardBoundMods.Count} 项，可选）");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##SaveCardModFilter", "搜索 Penumbra 全库 Mod（面雕/耳尾/底模）...", ref _saveCardModFilter, 64);

            ImGui.BeginChild("##SaveCardModList", new Vector2(-1, Theme.Scale(175f)), true);
            var term = _saveCardModFilter.Trim();
            foreach (var entry in _index.GetAllEntriesSnapshot())
            {
                if (!string.IsNullOrEmpty(term)
                    && !entry.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                    && !entry.DirectoryName.Contains(term, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool isBound = _saveCardBoundMods.Contains(entry.DirectoryName);
                if (ImGui.Checkbox($"{entry.DisplayName}##scb_{entry.DirectoryName}", ref isBound))
                {
                    if (isBound) _saveCardBoundMods.Add(entry.DirectoryName);
                    else _saveCardBoundMods.Remove(entry.DirectoryName);
                }
            }
            ImGui.EndChild();

            ImGui.Spacing();
            if (ImGui.Button("保存", new Vector2(Theme.Scale(88f), 0)) && !string.IsNullOrWhiteSpace(_saveCardName))
            {
                var raceCode = GetCurrentRaceCode() ?? string.Empty;
                var card = new CharacterCard
                {
                    Name = _saveCardName.Trim(),
                    RaceCode = raceCode,
                    RaceDisplayName = string.IsNullOrWhiteSpace(raceCode) ? string.Empty : RaceCatalog.GetRaceDisplayName(raceCode),
                    CustomizeJson = _appearance.CaptureCustomizeJson() ?? string.Empty,
                    IncludeHair = true,
                    BoundModDirs = _saveCardBoundMods.ToList(),
                };
                _config.CharacterCards.Add(card);
                _config.ActiveCharacterCardId = card.Id;
                _saveConfig();
                ShowToast($"已保存角色卡「{card.Name}」");
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openMergeModal) { ImGui.OpenPopup("合并为套装##MergeBundle"); _openMergeModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(380f, 160f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("合并为套装##MergeBundle", ImGuiWindowFlags.NoResize))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##MergeNameInput", ref _mergeName, 64);
            ImGui.Checkbox("合并后隐藏原单卡（不删文件）", ref _mergeHideOriginals);
            ImGui.Spacing();
            if (ImGui.Button("确认合并", new Vector2(Theme.Scale(100f), 0)) && !string.IsNullOrWhiteSpace(_mergeName))
            {
                _v3.MergeBundle(_mergeName.Trim(), _batchSelected, _mergeHideOriginals);
                _batchSelected.Clear();
                _batchMode = false;
                ShowToast($"已合并套装「{_mergeName.Trim()}」", true);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消", new Vector2(Theme.Scale(76f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openExternalRestoreConfirm) { ImGui.OpenPopup("检测到 Glamourer 外部修改##ExtRestore"); _openExternalRestoreConfirm = false; }
        ImGui.SetNextWindowSize(Theme.Scale(420f, 165f), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("检测到 Glamourer 外部修改##ExtRestore", ImGuiWindowFlags.NoResize))
        {
            ImGui.TextWrapped("你在试穿期间于 Glamourer 手动修改过外观。为防止覆盖你的新捏脸/修改，已暂停自动还原。");
            ImGui.Spacing();
            if (ImGui.Button("仍然强行还原", new Vector2(Theme.Scale(120f), 0)))
            {
                _wardrobe.RestoreBeforeWardrobe(out var fb, forceOverwriteExternal: true);
                ShowToast(fb);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("保留当前修改", new Vector2(Theme.Scale(120f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openRecycleModal) { ImGui.OpenPopup("已隐藏回收站##Recycle"); _openRecycleModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(480f, 380f), ImGuiCond.Appearing);
        bool recOpen = true;
        if (ImGui.BeginPopupModal("已隐藏回收站##Recycle", ref recOpen))
        {
            var hidden = _v3.State.HiddenModDirs.ToList();
            ImGui.BeginChild("##RecycleList", new Vector2(0, -Theme.Scale(40f)), true);
            if (hidden.Count == 0) ImGui.TextColored(Theme.ColMuted, "回收站为空。");
            foreach (var dir in hidden)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(dir);
                ImGui.SameLine(Math.Max(ImGui.GetCursorPosX() + Theme.Scale(12f), ImGui.GetContentRegionAvail().X - Theme.Scale(64f)));
                if (ImGui.Button($"恢复##rec_{dir}", new Vector2(Theme.Scale(60f), 0))) _v3.SetHidden(dir, false);
            }
            ImGui.EndChild();
            ImGui.Spacing();
            if (ImGui.Button("关闭", new Vector2(Theme.Scale(80f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openPresetsModal) { ImGui.OpenPopup("我的搭配##Presets"); _openPresetsModal = false; }
        ImGui.SetNextWindowSize(Theme.Scale(520f, 420f), ImGuiCond.Appearing);
        bool preOpen = true;
        if (ImGui.BeginPopupModal("我的搭配##Presets", ref preOpen))
        {
            ImGui.BeginChild("##PresetList", new Vector2(0, -Theme.Scale(40f)), true);
            if (_config.Presets.Count == 0) ImGui.TextColored(Theme.ColMuted, "还没有保存过搭配。试穿满意后可点底部「存为搭配」。");
            foreach (var preset in _config.Presets)
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ColSectionBg);
                ImGui.BeginChild($"##pcard_{preset.Id}", new Vector2(0, Theme.Scale(44f)), true, ImGuiWindowFlags.NoScrollbar);
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Theme.ColText, preset.Name);
                ImGui.SameLine(Math.Max(ImGui.GetCursorPosX() + Theme.Scale(12f), ImGui.GetWindowWidth() - Theme.Scale(96f)));
                ImGui.PushStyleColor(ImGuiCol.Button, Theme.ColCyanSoft);
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.ColCyan);
                if (ImGui.Button($"穿戴##p_{preset.Id}", new Vector2(Theme.Scale(76f), 0)))
                {
                    _presetService.ApplyPreset(preset, out var fb);
                    ShowToast(fb);
                }
                ImGui.PopStyleColor(2);
                ImGui.EndChild();
                ImGui.PopStyleColor();
            }
            ImGui.EndChild();
            ImGui.Spacing();
            if (ImGui.Button("关闭", new Vector2(Theme.Scale(80f), 0))) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

    private static void CenterText(string text, Vector4 color)
    {
        float w = ImGui.CalcTextSize(text).X;
        ImGui.SetCursorPosX(Math.Max(0f, (ImGui.GetContentRegionAvail().X - w) * 0.5f));
        ImGui.TextColored(color, text);
    }
}








