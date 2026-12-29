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
public sealed partial class MinimalWardrobeWindow : Window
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
    private readonly Action? _openGlamourerWindow;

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
    private string _hairRaceFilter = "__CURRENT__";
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
    private bool _openGlaImportModal;
    private bool _openGlaOutfitImportModal;
    private bool _glaOutfitImportModalWasOpen;
    private string _glaOutfitSearch = string.Empty;
    private bool _glaOutfitShowAll;
    private Guid _glaOutfitSelectedDesignId;
    private GlamourerOutfitDesignInspectResult? _glaOutfitSelectedInspect;
    private Dictionary<Guid, GlamourerOutfitDesignInspectResult> _glaOutfitDesignCache = new();
    private Dictionary<string, string?> _glaOutfitSlotSelections = new(StringComparer.OrdinalIgnoreCase);
    private string _glaOutfitName = string.Empty;
    private List<string> _glaOutfitMissingMods = new();
    private bool _defaultCardChecked;
    private Guid _glaSelectedDesignId;
    private GlamourerDesignInspectResult? _glaSelectedInspect;
    private bool _glaIncludeHair = true;
    private bool _glaImportAliveMods = true;
    private bool _openMergeModal;
    private bool _openRenameCatModal;
    private bool _openExternalRestoreConfirm;

    private string _importSearch = string.Empty;
    private bool _importWearableOnly = true;
    private bool _importShowSkipped;
    private string _importSelectedFolder = "__RECENT__";
    private IReadOnlyDictionary<string, string> _importPenumbraFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _importExpandedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _importChecked = new(StringComparer.OrdinalIgnoreCase);
    private string? _importPreviewModDir;
    private bool _importDidPreview;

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
    private bool _outfitsBoundOnly;
    private string? _openBindPopoverPresetId;
    private string? _openTweakPopoverPresetId;

    private string? _optionsModDir;
    private string? _highResPreviewPath;
    private List<string> _highResPreviewPaths = new();
    private int _highResPreviewIndex;
    private string? _highResPreviewModDir;
    private bool _highResPreviewOpen;
    private string _toastText = string.Empty;
    private bool _toastShowUndo;
    private DateTime _toastUntilUtc = DateTime.MinValue;
    private EquipSlot _drawerSlot = EquipSlot.Feet;
    private string? _pendingSlotDrawerPopupKey;
    private bool _drawerVariantsOpen;
    private string _drawerSearch = string.Empty;
    private string? _favoriteContextId;

    private void OpenHighResPreview(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        OpenHighResPreview(new[] { path }, null);
    }

    private void OpenHighResPreview(IReadOnlyList<string>? paths, string? modDir)
    {
        if (paths == null || paths.Count == 0) return;
        _highResPreviewPaths = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (_highResPreviewPaths.Count == 0) return;
        _highResPreviewIndex = 0;
        _highResPreviewPath = _highResPreviewPaths[0];
        _highResPreviewModDir = modDir;
        _highResPreviewOpen = true;
    }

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
        string? penumbraConfigDir = null,
        Action? openGlamourerWindow = null)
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
        _openGlamourerWindow = openGlamourerWindow;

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
        bool showSlotBar = _wardrobe.HasTemporaryOutfit || _wardrobe.LockedSlots.Count > 0
            || _v3.State.FavoriteSlotPieces.Count > 0 || _wardrobe.CanUndoTryOn || _wardrobe.CanRedoTryOn;
        float footerHeight = (_wardrobe.HasTemporaryOutfit ? Theme.Scale(isCompactWidth ? 104f : 78f) : showSlotBar ? Theme.Scale(36f) : 0f)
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
        else if (showSlotBar) DrawCompactSlotFooter(contentW);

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
            if (!string.IsNullOrWhiteSpace(_favoriteContextId))
            {
                var cover = _previewCache.GetPreviewPaths(_lastCaptureModDir).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(cover)) _v3.UpdateFavoritePieceCover(_favoriteContextId, cover);
                _favoriteContextId = null;
            }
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
        {
            var nextPos = winPos + ImGui.GetIO().MouseDelta;
            ImGui.SetWindowPos(new Vector2(nextPos.X, Math.Max(0f, nextPos.Y)));
        }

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
        float barH = Theme.Scale(isCompactWidth ? 100f : 74f);
        float rounding = Theme.Scale(Theme.Rounding);
        var barMin = Theme.Snap(ImGui.GetCursorScreenPos());
        var barMax = Theme.Snap(new Vector2(barMin.X + contentW, barMin.Y + barH));
        var dl = ImGui.GetWindowDrawList();

        // 悬浮玻璃穿搭浮岛底板 + 顶部折光 + 暖金微边
        dl.AddRectFilled(barMin, barMax, Theme.HexToU32(Theme.HexHeaderBg, 0xE6), rounding, ImDrawFlags.RoundCornersAll);
        dl.AddRect(barMin, barMax, Theme.HexToU32(Theme.HexGold, 0x38), rounding, ImDrawFlags.RoundCornersAll, 1f);
        dl.AddLine(new Vector2(barMin.X + rounding, barMin.Y + 1f), new Vector2(barMax.X - rounding, barMin.Y + 1f), Theme.HexToU32(0xFFFFFF, 0x1E), 1f);

        var active = _wardrobe.ActiveTemporaryMods.ToList();
        float slotY = Theme.Snap(barMin.Y + Theme.Scale(7f));
        ImGui.SetCursorScreenPos(new Vector2(barMin.X + Theme.Scale(10f), slotY));
        DrawSlotPills();
        if (!isCompactWidth)
        {
            float innerY = Theme.Snap(barMin.Y + Theme.Scale(40f));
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
            float row1Y = Theme.Snap(barMin.Y + Theme.Scale(38f));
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

            float row2Y = Theme.Snap(barMin.Y + Theme.Scale(68f));
            ImGui.SetCursorScreenPos(new Vector2(barMin.X + Theme.Scale(10f), row2Y));
            DrawTryOnActionButtons();
        }
    }

    private void DrawTryOnActionButtons()
    {
        bool canUndo = _wardrobe.CanUndoTryOn;
        bool canRedo = _wardrobe.CanRedoTryOn;
        ImGui.BeginDisabled(!canUndo);
        if (ImGui.SmallButton("←##tryon_undo")) { if (_wardrobe.UndoTryOnStep()) ShowToast("已撤销上一步试穿", false, 2); }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.TextUnformatted("撤销上一步试穿 (A/B 对比)"); ImGui.EndTooltip(); }
        ImGui.SameLine(0, Theme.Scale(3f));
        ImGui.BeginDisabled(!canRedo);
        if (ImGui.SmallButton("→##tryon_redo")) { if (_wardrobe.RedoTryOnStep()) ShowToast("已重做试穿", false, 2); }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.TextUnformatted("重做试穿 (A/B 对比)"); ImGui.EndTooltip(); }
        ImGui.SameLine(0, Theme.Scale(6f));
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

    private void DrawCompactSlotFooter(float contentW)
    {
        float barH = Theme.Scale(36f);
        var min = Theme.Snap(ImGui.GetCursorScreenPos());
        var max = Theme.Snap(new Vector2(min.X + contentW, min.Y + barH));
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, max, Theme.HexToU32(Theme.HexHeaderBg, 0xE6), Theme.Scale(Theme.Rounding), ImDrawFlags.RoundCornersAll);
        dl.AddRect(min, max, Theme.HexToU32(Theme.HexGold, 0x38), Theme.Scale(Theme.Rounding), ImDrawFlags.RoundCornersAll, 1f);
        ImGui.SetCursorScreenPos(new Vector2(min.X + Theme.Scale(10f), min.Y + Theme.Scale(5f)));
        DrawSlotPills();
        if (!_wardrobe.HasTemporaryOutfit && (_wardrobe.CanUndoTryOn || _wardrobe.CanRedoTryOn))
        {
            ImGui.SameLine(0, Theme.Scale(6f));
            bool canUndo = _wardrobe.CanUndoTryOn;
            ImGui.BeginDisabled(!canUndo);
            if (ImGui.SmallButton("←##compact_undo"))
            {
                if (_wardrobe.UndoTryOnStep()) ShowToast("已撤销上一步试穿", false, 2);
            }
            ImGui.EndDisabled();
            ImGui.SameLine(0, Theme.Scale(3f));
            bool canRedo = _wardrobe.CanRedoTryOn;
            ImGui.BeginDisabled(!canRedo);
            if (ImGui.SmallButton("→##compact_redo"))
            {
                if (_wardrobe.RedoTryOnStep()) ShowToast("已重做试穿", false, 2);
            }
            ImGui.EndDisabled();
        }
    }

    private void DrawSlotPills()
    {
        var slots = new[] { (EquipSlot.Head, "头", "Head"), (EquipSlot.Body, "身", "Body"), (EquipSlot.Hands, "手", "Hands"), (EquipSlot.Legs, "腿", "Legs"), (EquipSlot.Feet, "脚", "Feet") };
        foreach (var (slot, label, key) in slots)
        {
            DrawSlotPill(slot, label, key);
            ImGui.SameLine(0, Theme.Scale(4f));
        }
        bool accLocked = new[] { EquipSlot.Ears, EquipSlot.Neck, EquipSlot.Wrists, EquipSlot.RFinger, EquipSlot.LFinger }.Any(_wardrobe.IsSlotLocked);
        var accActive = _wardrobe.GetActiveModForSlot(EquipSlot.Ears) ?? _wardrobe.GetActiveModForSlot(EquipSlot.Neck) ?? _wardrobe.GetActiveModForSlot(EquipSlot.Wrists);
        DrawSlotPill(EquipSlot.Ears, "饰", "Accessories", accLocked, accActive);
    }

    private void DrawSlotPill(EquipSlot slot, string label, string key, bool? lockedOverride = null, ModEntry? activeOverride = null)
    {
        bool locked = lockedOverride ?? _wardrobe.IsSlotLocked(slot);
        var active = activeOverride ?? _wardrobe.GetActiveModForSlot(slot);
        bool highlighted = active != null && !locked;
        ImGui.PushStyleColor(ImGuiCol.Button, locked ? Theme.ColGold : highlighted ? Theme.ColCyanSoft : Theme.ColSectionBg);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.Text, locked ? Theme.ColDarkText : highlighted ? Theme.ColCyan : Theme.ColMuted);
        string text = locked ? $"{label}[锁]" : label;
        if (ImGui.SmallButton($"{text}##slot_{key}")) { _drawerSlot = slot; _drawerVariantsOpen = false; _drawerSearch = string.Empty; _pendingSlotDrawerPopupKey = key; }
        bool right = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        ImGui.PopStyleColor(3);
        if (right && key != "Accessories")
        {
            bool nowLocked = _wardrobe.ToggleSlotLock(slot);
            ShowToast(nowLocked ? $"已锁定 {label}" : $"已解锁 {label}", false, 2);
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(active == null ? "当前无试穿单品" : active.DisplayName);
            ImGui.TextUnformatted(locked ? "已锁定" : "未锁定");
            ImGui.TextUnformatted("左键打开单品抽屉 / 右键快速锁定");
            ImGui.EndTooltip();
        }
    }

    private static void CenterText(string text, Vector4 color)
    {
        float w = ImGui.CalcTextSize(text).X;
        ImGui.SetCursorPosX(Math.Max(0f, (ImGui.GetContentRegionAvail().X - w) * 0.5f));
        ImGui.TextColored(color, text);
    }
}








