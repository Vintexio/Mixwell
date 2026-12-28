using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using ModAtlas.Core.Interfaces;
using ModAtlas.Core.Models;
using ModAtlas.Services;

namespace ModAtlas.UI;

/// <summary>
/// Mixwell 3.0 极简中文衣橱主窗口：
/// 深蓝灰 + 青蓝高亮风格，零自定义字体侵入（仅用 Dalamud 默认中文字体），
/// 默认空衣橱按需收录，右侧双竖栏（一级部位/自定义分类 + 竖排二级分类），条件底部试穿栏。
/// </summary>
public sealed class MinimalWardrobeWindow : Window
{
    private static readonly Vector4 ColBg = new(0.078f, 0.114f, 0.149f, 0.96f);       // #141D26
    private static readonly Vector4 ColCard = new(0.106f, 0.153f, 0.200f, 1.00f);     // #1B2733
    private static readonly Vector4 ColCardHover = new(0.137f, 0.196f, 0.255f, 1.00f);
    private static readonly Vector4 ColBorder = new(0.165f, 0.231f, 0.298f, 1.00f);   // #2A3B4C
    private static readonly Vector4 ColCyan = new(0.333f, 0.796f, 0.910f, 1.00f);     // #55CBE8
    private static readonly Vector4 ColCyanSoft = new(0.118f, 0.227f, 0.278f, 1.00f); // #1E3A47
    private static readonly Vector4 ColText = new(0.902f, 0.933f, 0.961f, 1.00f);     // #E6EEF5
    private static readonly Vector4 ColMuted = new(0.561f, 0.639f, 0.722f, 1.00f);    // #8FA3B8
    private static readonly Vector4 ColDarkText = new(0.055f, 0.086f, 0.118f, 1.00f);

    private static readonly (string Key, string Label, WardrobeApplyScope Scope)[] PrimarySlots =
    {
        ("all", "全部", WardrobeApplyScope.OutfitSet),
        ("set", "套装", WardrobeApplyScope.OutfitSet),
        ("body", "上衣", WardrobeApplyScope.Body),
        ("legs", "下装", WardrobeApplyScope.Legs),
        ("feet", "鞋子", WardrobeApplyScope.Feet),
        ("head", "头部", WardrobeApplyScope.Head),
        ("hands", "手部", WardrobeApplyScope.Hands),
        ("acc", "饰品", WardrobeApplyScope.Accessories),
        ("hair", "发型", WardrobeApplyScope.Hair),
        ("weapon", "武器", WardrobeApplyScope.Weapon),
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
            ("短裤", new[] { "shorts", "hotpants", "短裤" }),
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
    private readonly WardrobeSlotService _wardrobe;
    private readonly AutoCaptureService _autoCapture;
    private readonly PresetService _presetService;
    private readonly IAppearanceAdapter _appearance;
    private readonly IObjectTable _objectTable;
    private readonly WardrobeV3Service _v3;
    private readonly Action _saveConfig;
    private readonly Action _openLegacyWindow;

    private string _activePrimary = "all";
    private string? _activeCustomCategoryId;
    private string _activeSubCategory = "全部";
    private string _search = string.Empty;
    private bool _favoritesOnly;
    private int _sortMode; // 0 = 最新导入, 1 = 名称, 2 = 自定义排序
    private bool _raceCompatibleOnly = true;
    private bool _hatVisible = true;
    private bool _batchMode;
    private readonly HashSet<string> _batchSelected = new(StringComparer.OrdinalIgnoreCase);

    // 弹窗状态
    private bool _openImportModal;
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
    private readonly HashSet<string> _importChecked = new(StringComparer.OrdinalIgnoreCase);

    private string _newCatName = string.Empty;
    private string _renameCatId = string.Empty;
    private string _renameCatName = string.Empty;
    private string _newSubCatName = string.Empty;
    private string _savePresetName = string.Empty;
    private bool _savePresetIncludeHair;
    private string _saveCardName = string.Empty;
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
        WardrobeSlotService wardrobe,
        AutoCaptureService autoCapture,
        PresetService presetService,
        IAppearanceAdapter appearance,
        IObjectTable objectTable,
        WardrobeV3Service v3,
        Action saveConfig,
        Action openLegacyWindow)
        : base("Mixwell##MinimalWardrobeV3")
    {
        _config = config;
        _index = index;
        _previewCache = previewCache;
        _wardrobe = wardrobe;
        _autoCapture = autoCapture;
        _presetService = presetService;
        _appearance = appearance;
        _objectTable = objectTable;
        _v3 = v3;
        _saveConfig = saveConfig;
        _openLegacyWindow = openLegacyWindow;

        Size = new Vector2(980, 680);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(740, 500),
            MaximumSize = new Vector2(1800, 1200),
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
        ImGui.PushStyleColor(ImGuiCol.WindowBg, ColBg);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.068f, 0.098f, 0.129f, 0.72f));
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.094f, 0.137f, 0.180f, 0.98f));
        ImGui.PushStyleColor(ImGuiCol.Border, ColBorder);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, ColCard);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, ColCyanSoft);
        ImGui.PushStyleColor(ImGuiCol.Button, ColCard);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, ColCyanSoft);
        ImGui.PushStyleColor(ImGuiCol.Header, ColCyanSoft);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, ColCardHover);
        ImGui.PushStyleColor(ImGuiCol.Text, ColText);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14f, 12f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8f, 7f));
    }

    public override void PostDraw()
    {
        ImGui.PopStyleVar(6);
        ImGui.PopStyleColor(13);
    }

    public override void Draw()
    {
        if (_autoCapture.HideUiForCapture) return;

        HandleShortcuts();
        DrawTopBar();
        DrawSearchRow();

        var footerHeight = (_wardrobe.HasTemporaryOutfit ? 44f : 0f)
            + (_batchMode ? 40f : 0f)
            + (DateTime.UtcNow < _toastUntilUtc ? 32f : 0f);
        var mainHeight = Math.Max(220f, ImGui.GetContentRegionAvail().Y - footerHeight - 6f);

        DrawMainArea(mainHeight);

        if (_batchMode) DrawBatchBar();
        if (DateTime.UtcNow < _toastUntilUtc) DrawToastBar();
        if (_wardrobe.HasTemporaryOutfit) DrawTryOnFooter();

        DrawModals();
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

    private void DrawTopBar()
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(ColText, "Mixwell");
        ImGui.SameLine(0, 12f);

        var activeCard = _config.CharacterCards.FirstOrDefault(c => string.Equals(c.Id, _config.ActiveCharacterCardId, StringComparison.OrdinalIgnoreCase));
        var cardLabel = activeCard != null
            ? $"{activeCard.Name} · {(string.IsNullOrWhiteSpace(activeCard.RaceDisplayName) ? "角色卡" : activeCard.RaceDisplayName)}"
            : "当前角色";

        ImGui.SetNextItemWidth(190f);
        if (ImGui.BeginCombo("##CharCardCombo", cardLabel))
        {
            foreach (var card in _config.CharacterCards)
            {
                bool isSel = activeCard != null && card.Id == activeCard.Id;
                var label = string.IsNullOrWhiteSpace(card.RaceDisplayName) ? card.Name : $"{card.Name} · {card.RaceDisplayName}";
                if (ImGui.Selectable($"{label}##card_{card.Id}", isSel))
                {
                    _config.ActiveCharacterCardId = card.Id;
                    _saveConfig();
                    if (!string.IsNullOrWhiteSpace(card.CustomizeJson))
                        _appearance.ApplyCustomizeJson(card.CustomizeJson, card.IncludeHair);
                    _wardrobe.ApplyCharacterCardBaseLayer(card.BoundModDirs, null, out var fb);
                    ShowToast(fb, false, 4);
                }
            }
            if (_config.CharacterCards.Count > 0) ImGui.Separator();
            if (ImGui.Selectable("+ 保存当前角色为角色卡"))
            {
                _saveCardName = _objectTable.LocalPlayer?.Name.TextValue ?? "新角色卡";
                _openSaveCardModal = true;
            }
            ImGui.EndCombo();
        }

        // 右侧设置按钮
        var settingsText = "设置";
        var btnW = ImGui.CalcTextSize(settingsText).X + 22f;
        ImGui.SameLine(Math.Max(ImGui.GetCursorPosX() + 10f, ImGui.GetWindowWidth() - btnW - 18f));
        if (ImGui.Button(settingsText)) ImGui.OpenPopup("##SettingsPopup");

        if (ImGui.BeginPopup("##SettingsPopup"))
        {
            bool onRight = _v3.State.SidebarOnRight;
            if (ImGui.Checkbox("分类栏放在右侧", ref onRight))
            {
                _v3.Mutate(s => s.SidebarOnRight = onRight);
                ShowToast(onRight ? "已切换到右侧分类栏" : "已切换到左侧分类栏", true);
            }
            if (ImGui.MenuItem("刷新 Penumbra 索引"))
            {
                _index.StartBackgroundScan(forceFullRescan: false);
                ShowToast("已开始后台增量刷新 Penumbra 索引");
            }
            if (ImGui.MenuItem("已隐藏回收站")) _openRecycleModal = true;
            ImGui.Separator();
            if (ImGui.MenuItem("打开旧版主界面（回退入口）")) _openLegacyWindow();
            ImGui.EndPopup();
        }
    }

    private void DrawSearchRow()
    {
        var allEntries = _index.GetAllEntriesSnapshot();
        var newModCount = _v3.GetNewPenumbraDirs(allEntries.Select(e => e.DirectoryName)).Count();

        var rightControlsWidth = 72f + 110f + 46f + 24f;
        var searchWidth = Math.Max(180f, ImGui.GetContentRegionAvail().X - rightControlsWidth);
        ImGui.SetNextItemWidth(searchWidth);
        ImGui.InputTextWithHint("##SearchMod", "搜索衣服、作者或标签...", ref _search, 128);

        ImGui.SameLine();
        if (_favoritesOnly)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, ColCyanSoft);
            ImGui.PushStyleColor(ImGuiCol.Text, ColCyan);
        }
        if (ImGui.Button(_favoritesOnly ? "★ 收藏" : "☆ 收藏", new Vector2(68f, 0)))
            _favoritesOnly = !_favoritesOnly;
        if (_favoritesOnly) ImGui.PopStyleColor(2);

        ImGui.SameLine();
        ImGui.SetNextItemWidth(106f);
        var sortNames = new[] { "最新导入", "名称 A-Z", "自定义排序" };
        ImGui.Combo("##SortCombo", ref _sortMode, sortNames, sortNames.Length);

        ImGui.SameLine();
        var morePos = ImGui.GetCursorScreenPos();
        if (ImGui.Button("···", new Vector2(40f, 0))) ImGui.OpenPopup("##MoreMenu");
        if (newModCount > 0)
        {
            var dl = ImGui.GetWindowDrawList();
            dl.AddCircleFilled(new Vector2(morePos.X + 36f, morePos.Y + 4f), 4.5f, ImGui.GetColorU32(ColCyan));
        }

        if (ImGui.BeginPopup("##MoreMenu"))
        {
            var importLabel = newModCount > 0 ? $"从 Penumbra 收录（发现 {newModCount} 个新 Mod）" : "从 Penumbra 收录";
            if (ImGui.MenuItem(importLabel)) _openImportModal = true;
            if (ImGui.MenuItem(_batchMode ? "退出多选整理" : "多选整理"))
            {
                _batchMode = !_batchMode;
                if (!_batchMode) _batchSelected.Clear();
            }
            if (ImGui.MenuItem("我的搭配")) _openPresetsModal = true;
            if (ImGui.MenuItem("已隐藏回收站")) _openRecycleModal = true;
            ImGui.EndPopup();
        }
    }

    private void DrawMainArea(float height)
    {
        bool showSubCol = _activeCustomCategoryId == null && BuiltInSubCategories.ContainsKey(_activePrimary);
        float primaryW = 116f;
        float subW = showSubCol ? 96f : 0f;
        float spacing = showSubCol ? 16f : 8f;
        float gridW = Math.Max(320f, ImGui.GetContentRegionAvail().X - primaryW - subW - spacing);

        if (_v3.State.SidebarOnRight)
        {
            DrawCardGridPane(gridW, height);
            if (showSubCol) { ImGui.SameLine(); DrawSubCategoryPane(subW, height); }
            ImGui.SameLine();
            DrawPrimarySidebarPane(primaryW, height);
        }
        else
        {
            DrawPrimarySidebarPane(primaryW, height);
            if (showSubCol) { ImGui.SameLine(); DrawSubCategoryPane(subW, height); }
            ImGui.SameLine();
            DrawCardGridPane(gridW, height);
        }
    }

    private void DrawPrimarySidebarPane(float width, float height)
    {
        ImGui.BeginChild("##PrimarySidebar", new Vector2(width, height), true);
        foreach (var (key, label, _) in PrimarySlots)
        {
            bool active = _activeCustomCategoryId == null && _activePrimary == key;
            if (DrawSidebarPill(label, active, width - 16f))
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
        for (int i = 0; i < customCats.Count; i++)
        {
            var cat = customCats[i];
            bool active = _activeCustomCategoryId == cat.Id;
            if (DrawSidebarPill($"{cat.Name}##cat_{cat.Id}", active, width - 16f))
            {
                _activeCustomCategoryId = cat.Id;
                _activeSubCategory = "全部";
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
        ImGui.PushStyleColor(ImGuiCol.Text, ColCyan);
        if (ImGui.Selectable("+ 新建分类", false, ImGuiSelectableFlags.None, new Vector2(width - 16f, 24f)))
        {
            _newCatName = string.Empty;
            _openNewCatModal = true;
        }
        ImGui.PopStyleColor();
        ImGui.EndChild();
    }

    private void DrawSubCategoryPane(float width, float height)
    {
        ImGui.BeginChild("##SubSidebar", new Vector2(width, height), true);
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
            if (active)
            {
                ImGui.PushStyleColor(ImGuiCol.Header, ColCyanSoft);
                ImGui.PushStyleColor(ImGuiCol.Text, ColCyan);
            }
            if (ImGui.Selectable($"{sub}##sub_{sub}", active, ImGuiSelectableFlags.None, new Vector2(width - 16f, 24f)))
                _activeSubCategory = sub;
            if (active) ImGui.PopStyleColor(2);
        }

        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.Text, ColMuted);
        if (ImGui.Selectable("+ 添加", false, ImGuiSelectableFlags.None, new Vector2(width - 16f, 22f)))
        {
            _newSubCatName = string.Empty;
            _openNewSubCatModal = true;
        }
        ImGui.PopStyleColor();
        ImGui.EndChild();
    }

    private bool DrawSidebarPill(string label, bool active, float width)
    {
        if (active)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, ColCyan);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColCyan);
            ImGui.PushStyleColor(ImGuiCol.Text, ColDarkText);
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColCardHover);
            ImGui.PushStyleColor(ImGuiCol.Text, ColText);
        }
        bool clicked = ImGui.Button(label, new Vector2(width, 28f));
        ImGui.PopStyleColor(3);
        return clicked;
    }

    private void DrawCardGridPane(float width, float height)
    {
        ImGui.BeginChild("##CardGrid", new Vector2(width, height), false);

        if (_v3.State.WardrobeIncludedDirs.Count == 0 && _v3.State.Bundles.Count == 0)
        {
            var avail = ImGui.GetContentRegionAvail();
            ImGui.SetCursorPosY(avail.Y * 0.34f);
            CenterText("衣橱目前是空的", ColText);
            ImGui.Spacing();
            CenterText("你可以从 Penumbra 挑选或批量收录想穿的衣服，随时移出不影响原文件", ColMuted);
            ImGui.Spacing();
            ImGui.Spacing();
            var btnW = 190f;
            ImGui.SetCursorPosX((avail.X - btnW) * 0.5f);
            ImGui.PushStyleColor(ImGuiCol.Button, ColCyan);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColCyan);
            ImGui.PushStyleColor(ImGuiCol.Text, ColDarkText);
            if (ImGui.Button("+ 从 Penumbra 收录", new Vector2(btnW, 38f))) _openImportModal = true;
            ImGui.PopStyleColor(3);
            ImGui.EndChild();
            return;
        }

        var currentRace = GetCurrentRaceCode();
        bool isHeadOrHair = _activeCustomCategoryId == null && (_activePrimary == "head" || _activePrimary == "hair");
        if (isHeadOrHair)
        {
            var raceLabel = string.IsNullOrWhiteSpace(currentRace) ? "当前种族" : RaceCatalog.GetRaceDisplayName(currentRace);
            ImGui.Checkbox($"仅看当前种族可用（{raceLabel}）", ref _raceCompatibleOnly);
            ImGui.Spacing();
        }

        var scope = PrimarySlots.FirstOrDefault(p => p.Key == _activePrimary).Scope;
        var cards = BuildVisibleEntries(scope, currentRace, isHeadOrHair);

        if (cards.Count == 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(ColMuted, "当前筛选条件下没有衣服。");
            ImGui.EndChild();
            return;
        }

        const int cols = 3;
        float gap = 10f;
        float cardW = Math.Max(130f, (ImGui.GetContentRegionAvail().X - gap * (cols - 1) - 10f) / cols);
        float imgH = cardW * 1.05f;
        float cardH = imgH + 36f;

        int rows = (cards.Count + cols - 1) / cols;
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
                    DrawModCard(cards[idx], scope, currentRace, isHeadOrHair, cardW, imgH, cardH);
                }
            }
        }
        clipper.End();

        DrawOptionsPopoverIfOpen(currentRace);
        ImGui.EndChild();
    }

    private List<ModEntry> BuildVisibleEntries(WardrobeApplyScope scope, string? currentRace, bool isHeadOrHair)
    {
        var all = _index.GetAllEntriesSnapshot();
        var included = _v3.State.WardrobeIncludedDirs;
        var hidden = _v3.State.HiddenModDirs;

        var customCat = _activeCustomCategoryId != null
            ? _v3.State.CustomCategories.FirstOrDefault(c => c.Id == _activeCustomCategoryId && !c.IsDeleted)
            : null;

        IEnumerable<ModEntry> q = all.Where(m => included.Contains(m.DirectoryName) && !hidden.Contains(m.DirectoryName));

        if (customCat != null)
        {
            q = q.Where(m => customCat.ModDirs.Contains(m.DirectoryName));
        }
        else if (_activePrimary != "all")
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
        if (_v3.State.SlotVisibilityOverrides.TryGetValue(mod.DirectoryName, out var ov) && ov.Count > 0)
            return ov.Contains(primaryKey);

        var cats = mod.Categories ?? new List<string>();
        var items = mod.VanillaItems ?? new List<VanillaItemRef>();
        return primaryKey switch
        {
            "set" => items.Select(i => i.EquipSlotCategory).Distinct().Count() >= 2 || cats.Any(c => c.Contains("套装")),
            "body" => items.Any(i => i.EquipSlotCategory == 4) || cats.Any(c => c.Contains("上衣") || c.Contains("上身")),
            "legs" => items.Any(i => i.EquipSlotCategory == 7) || cats.Any(c => c.Contains("下装") || c.Contains("裤")),
            "feet" => items.Any(i => i.EquipSlotCategory == 8) || cats.Any(c => c.Contains("鞋") || c.Contains("脚")),
            "head" => items.Any(i => i.EquipSlotCategory == 3) || cats.Any(c => c.Contains("头")),
            "hands" => items.Any(i => i.EquipSlotCategory == 5) || cats.Any(c => c.Contains("手")),
            "acc" => items.Any(i => i.EquipSlotCategory is 9 or 10 or 11 or 12) || cats.Any(c => c.Contains("饰品")),
            "hair" => (mod.HairIds != null && mod.HairIds.Count > 0) || cats.Any(c => c.Contains("发型")),
            "weapon" => items.Any(i => i.EquipSlotCategory is 1 or 2 or 13) || cats.Any(c => c.Contains("武器")),
            _ => true,
        };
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

    private void DrawModCard(ModEntry mod, WardrobeApplyScope scope, string? currentRace, bool isHeadOrHair, float cardW, float imgH, float cardH)
    {
        bool isWorn = _wardrobe.ActiveTemporaryMods.Values.Contains(mod.DirectoryName, StringComparer.OrdinalIgnoreCase);
        bool isPicked = _batchSelected.Contains(mod.DirectoryName);
        bool raceIncompatible = isHeadOrHair && !string.IsNullOrWhiteSpace(currentRace) && !_wardrobe.IsModCompatibleWithRace(mod, scope, currentRace);

        var startPos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();

        ImGui.PushID(mod.DirectoryName);
        ImGui.BeginGroup();
        ImGui.InvisibleButton("##CardBtn", new Vector2(cardW, cardH));
        bool hovered = ImGui.IsItemHovered();
        bool clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

        var bgCol = hovered ? ColCardHover : ColCard;
        var borderCol = isWorn || isPicked ? ColCyan : ColBorder;
        dl.AddRectFilled(startPos, new Vector2(startPos.X + cardW, startPos.Y + cardH), ImGui.GetColorU32(bgCol), 8f);
        dl.AddRect(startPos, new Vector2(startPos.X + cardW, startPos.Y + cardH), ImGui.GetColorU32(borderCol), 8f, ImDrawFlags.None, isWorn || isPicked ? 2f : 1f);

        // 封面图或占位卡片
        var imgMin = new Vector2(startPos.X + 4f, startPos.Y + 4f);
        var imgMax = new Vector2(startPos.X + cardW - 4f, startPos.Y + imgH - 2f);
        var previewPaths = _previewCache.GetPreviewPaths(mod.DirectoryName);
        if (previewPaths.Count == 0 && mod.DiscoveredEmbeddedImages.Count > 0)
            _previewCache.EnsureEmbeddedThumbnailsAsync(mod.DirectoryName, mod.DiscoveredEmbeddedImages);

        var wrap = previewPaths.Count > 0 ? _previewCache.GetThumbnailWrap(previewPaths[0]) : null;
        if (wrap != null)
        {
            dl.AddImageRounded(wrap.Handle, imgMin, imgMax, Vector2.Zero, Vector2.One, 0xFFFFFFFF, 6f);
        }
        else
        {
            dl.AddRectFilled(imgMin, imgMax, ImGui.GetColorU32(new Vector4(0.082f, 0.122f, 0.161f, 1f)), 6f);
            var placeholder = string.IsNullOrWhiteSpace(mod.Author) ? "暂无封面" : mod.Author;
            var ts = ImGui.CalcTextSize(placeholder);
            dl.AddText(new Vector2(imgMin.X + (imgMax.X - imgMin.X - ts.X) * 0.5f, imgMin.Y + (imgMax.Y - imgMin.Y - ts.Y) * 0.5f), ImGui.GetColorU32(ColMuted), placeholder);
        }

        // 角标
        if (mod.VanillaItems != null && mod.VanillaItems.Select(i => i.EquipSlotCategory).Distinct().Count() >= 2)
            dl.AddText(new Vector2(startPos.X + 10f, startPos.Y + 8f), ImGui.GetColorU32(ColMuted), "套");
        if (isWorn)
        {
            var badgeCenter = new Vector2(startPos.X + cardW - 16f, startPos.Y + 16f);
            dl.AddCircleFilled(badgeCenter, 9f, ImGui.GetColorU32(ColCyan));
            dl.AddText(new Vector2(badgeCenter.X - 4f, badgeCenter.Y - 7f), ImGui.GetColorU32(ColDarkText), "✓");
        }
        if (raceIncompatible)
            dl.AddText(new Vector2(startPos.X + 8f, imgMax.Y - 18f), ImGui.GetColorU32(new Vector4(0.95f, 0.55f, 0.45f, 1f)), "当前种族不适配");

        // 标题行 + 选项按钮
        var titleY = startPos.Y + imgH + 7f;
        var title = mod.DisplayName.Length > 14 ? mod.DisplayName[..14] + "…" : mod.DisplayName;
        dl.AddText(new Vector2(startPos.X + 8f, titleY), ImGui.GetColorU32(ColText), title);

        if (mod.OptionGroups != null && mod.OptionGroups.Count > 0)
        {
            ImGui.SetCursorScreenPos(new Vector2(startPos.X + cardW - 28f, titleY - 3f));
            if (ImGui.SmallButton("项"))
            {
                _optionsModDir = mod.DirectoryName;
                ImGui.OpenPopup("##OptionsPopover");
            }
        }

        // 左键试穿或多选
        if (clicked)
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

        // 右键菜单
        if (ImGui.BeginPopupContextItem("##CardCtx"))
        {
            if (ImGui.MenuItem("一键抓拍当前画面为封面"))
            {
                var ok = _autoCapture.StartSingleCapture(mod, out var fb, scope, alreadyWearing: isWorn);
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
                foreach (var (sKey, sLabel, _) in PrimarySlots.Skip(1))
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
            ImGui.EndPopup();
        }

        ImGui.EndGroup();
        ImGui.PopID();
    }

    private void DrawOptionsPopoverIfOpen(string? currentRace)
    {
        if (string.IsNullOrWhiteSpace(_optionsModDir)) return;
        if (!ImGui.BeginPopup("##OptionsPopover")) return;

        var mod = _index.GetAllEntriesSnapshot().FirstOrDefault(m => string.Equals(m.DirectoryName, _optionsModDir, StringComparison.OrdinalIgnoreCase));
        if (mod == null) { ImGui.CloseCurrentPopup(); ImGui.EndPopup(); return; }

        ImGui.TextColored(ColText, mod.DisplayName);
        ImGui.SameLine(0, 16f);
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

            ImGui.SetNextItemWidth(170f);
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

    private void DrawBatchBar()
    {
        ImGui.Separator();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(ColCyan, $"已选 {_batchSelected.Count} 件");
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

    private void DrawToastBar()
    {
        ImGui.TextColored(ColCyan, _toastText);
        if (_toastShowUndo)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("撤回 (Ctrl+Z)"))
            {
                if (_v3.Undo()) ShowToast("已撤回", false, 2);
            }
        }
    }

    private void DrawTryOnFooter()
    {
        ImGui.Separator();
        var active = _wardrobe.ActiveTemporaryMods.ToList();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(ColMuted, $"已试穿 {active.Count} 件");

        foreach (var (scope, dir) in active.Take(3))
        {
            ImGui.SameLine();
            var name = _index.GetAllEntriesSnapshot().FirstOrDefault(m => string.Equals(m.DirectoryName, dir, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? dir;
            if (name.Length > 8) name = name[..8] + "…";
            if (ImGui.SmallButton($"{WardrobeSlotService.GetScopeDisplayName(scope)}: {name} ×##rm_{scope}"))
            {
                _wardrobe.RemoveTemporarySlot(scope, out var fb);
                ShowToast(fb, false, 3);
            }
        }

        var rightW = 248f;
        ImGui.SameLine(Math.Max(ImGui.GetCursorPosX() + 8f, ImGui.GetWindowWidth() - rightW - 16f));
        if (ImGui.Button(_hatVisible ? "头饰: 显示" : "头饰: 隐藏", new Vector2(84f, 0)))
        {
            _hatVisible = !_hatVisible;
            (_appearance as GlamourerAdapter)?.TrySetMetaState("Hat", _hatVisible);
        }
        ImGui.SameLine();
        if (ImGui.Button("还原", new Vector2(58f, 0)))
        {
            if (!_wardrobe.RestoreBeforeWardrobe(out var fb))
            {
                if (fb.Contains("手动修改")) _openExternalRestoreConfirm = true;
                ShowToast(fb, false, 6);
            }
            else ShowToast(fb, false, 3);
        }
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Button, ColCyan);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColCyan);
        ImGui.PushStyleColor(ImGuiCol.Text, ColDarkText);
        if (ImGui.Button("存为搭配", new Vector2(84f, 0)))
        {
            _savePresetName = $"搭配 {DateTime.Now:MM-dd HH:mm}";
            _openSavePresetModal = true;
        }
        ImGui.PopStyleColor(3);
    }

    private void DrawModals()
    {
        DrawImportModal();
        DrawSimplePopups();
    }

    private void DrawImportModal()
    {
        if (_openImportModal) { ImGui.OpenPopup("从 Penumbra 收录##ImportModal"); _openImportModal = false; }
        ImGui.SetNextWindowSize(new Vector2(620f, 480f), ImGuiCond.Appearing);
        bool open = true;
        if (!ImGui.BeginPopupModal("从 Penumbra 收录##ImportModal", ref open)) return;

        var all = _index.GetAllEntriesSnapshot();
        var notIncluded = all.Where(m => !_v3.State.WardrobeIncludedDirs.Contains(m.DirectoryName)).ToList();
        var wearable = notIncluded.Where(ModIndexService.IsGlamourerWearable).ToList();
        int skippedCount = notIncluded.Count - wearable.Count;

        ImGui.SetNextItemWidth(240f);
        ImGui.InputTextWithHint("##ImportSearch", "搜索 Penumbra Mod...", ref _importSearch, 128);
        ImGui.SameLine();
        ImGui.Checkbox($"仅可试穿（已跳过 {skippedCount} 个非穿搭）", ref _importWearableOnly);
        ImGui.SameLine();
        if (ImGui.SmallButton(_importShowSkipped ? "隐藏跳过项" : "查看跳过")) _importShowSkipped = !_importShowSkipped;

        var candidates = (_importWearableOnly ? wearable : notIncluded)
            .Where(m => string.IsNullOrWhiteSpace(_importSearch)
                || m.DisplayName.Contains(_importSearch, StringComparison.OrdinalIgnoreCase)
                || m.DirectoryName.Contains(_importSearch, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.LastWriteTimeUtc)
            .ToList();

        if (_importShowSkipped)
        {
            ImGui.TextColored(ColMuted, $"已跳过项（动作/音频/UI/特效/纯底模等共 {skippedCount} 个）— 取消勾选「仅可试穿」即可手动收录。");
        }

        ImGui.BeginChild("##ImportList", new Vector2(0, -40f), true);
        var clipper = new ImGuiListClipper();
        clipper.Begin(candidates.Count);
        while (clipper.Step())
        {
            for (int i = (int)clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                var mod = candidates[i];
                bool chk = _importChecked.Contains(mod.DirectoryName);
                if (ImGui.Checkbox($"{mod.DisplayName}##imp_{mod.DirectoryName}", ref chk))
                {
                    if (chk) _importChecked.Add(mod.DirectoryName);
                    else _importChecked.Remove(mod.DirectoryName);
                }
                ImGui.SameLine();
                ImGui.TextColored(ColMuted, $"({mod.LastWriteTimeUtc.ToLocalTime():MM-dd})");
            }
        }
        clipper.End();
        ImGui.EndChild();

        if (ImGui.Button("全选当前筛选"))
        {
            foreach (var c in candidates) _importChecked.Add(c.DirectoryName);
        }
        ImGui.SameLine();
        if (ImGui.Button("清空勾选")) _importChecked.Clear();
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Button, ColCyan);
        ImGui.PushStyleColor(ImGuiCol.Text, ColDarkText);
        if (ImGui.Button($"确认收录 ({_importChecked.Count})") && _importChecked.Count > 0)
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
        ImGui.PopStyleColor(2);
        ImGui.SameLine();
        if (ImGui.Button("取消")) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawSimplePopups()
    {
        if (_openNewCatModal) { ImGui.OpenPopup("新建自定义分类##NewCat"); _openNewCatModal = false; }
        if (ImGui.BeginPopupModal("新建自定义分类##NewCat", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.InputText("分类名称", ref _newCatName, 32);
            if (ImGui.Button("确定") && !string.IsNullOrWhiteSpace(_newCatName))
            {
                _v3.AddCategory(_newCatName.Trim());
                ShowToast($"已新建分类「{_newCatName.Trim()}」", true);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openRenameCatModal) { ImGui.OpenPopup("重命名分类##RenameCat"); _openRenameCatModal = false; }
        if (ImGui.BeginPopupModal("重命名分类##RenameCat", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.InputText("新名称", ref _renameCatName, 32);
            if (ImGui.Button("保存") && !string.IsNullOrWhiteSpace(_renameCatName))
            {
                _v3.RenameCategory(_renameCatId, _renameCatName.Trim());
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openNewSubCatModal) { ImGui.OpenPopup("添加二级分类##NewSubCat"); _openNewSubCatModal = false; }
        if (ImGui.BeginPopupModal("添加二级分类##NewSubCat", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.InputText("二级分类名", ref _newSubCatName, 24);
            if (ImGui.Button("确定") && !string.IsNullOrWhiteSpace(_newSubCatName))
            {
                _activeSubCategory = _newSubCatName.Trim();
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openSavePresetModal) { ImGui.OpenPopup("保存为我的搭配##SavePreset"); _openSavePresetModal = false; }
        if (ImGui.BeginPopupModal("保存为我的搭配##SavePreset", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.InputText("搭配名称", ref _savePresetName, 64);
            ImGui.Checkbox("同时保存当前发型", ref _savePresetIncludeHair);
            if (ImGui.Button("保存") && !string.IsNullOrWhiteSpace(_savePresetName))
            {
                _presetService.SaveCurrentOutfit(_savePresetName.Trim(), out var fb);
                ShowToast(fb);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openSaveCardModal) { ImGui.OpenPopup("保存当前角色卡##SaveCard"); _openSaveCardModal = false; }
        if (ImGui.BeginPopupModal("保存当前角色卡##SaveCard", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.InputText("角色卡名称", ref _saveCardName, 48);
            if (ImGui.Button("保存") && !string.IsNullOrWhiteSpace(_saveCardName))
            {
                var raceCode = GetCurrentRaceCode() ?? string.Empty;
                var card = new CharacterCard
                {
                    Name = _saveCardName.Trim(),
                    RaceCode = raceCode,
                    RaceDisplayName = string.IsNullOrWhiteSpace(raceCode) ? string.Empty : RaceCatalog.GetRaceDisplayName(raceCode),
                    CustomizeJson = _appearance.CaptureCustomizeJson() ?? string.Empty,
                    IncludeHair = true,
                };
                _config.CharacterCards.Add(card);
                _config.ActiveCharacterCardId = card.Id;
                _saveConfig();
                ShowToast($"已保存角色卡「{card.Name}」");
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openMergeModal) { ImGui.OpenPopup("合并为套装##MergeBundle"); _openMergeModal = false; }
        if (ImGui.BeginPopupModal("合并为套装##MergeBundle", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.InputText("套装名称", ref _mergeName, 64);
            ImGui.Checkbox("合并后隐藏原单卡（不删文件）", ref _mergeHideOriginals);
            if (ImGui.Button("确认合并") && !string.IsNullOrWhiteSpace(_mergeName))
            {
                _v3.MergeBundle(_mergeName.Trim(), _batchSelected, _mergeHideOriginals);
                _batchSelected.Clear();
                _batchMode = false;
                ShowToast($"已合并套装「{_mergeName.Trim()}」", true);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openExternalRestoreConfirm) { ImGui.OpenPopup("检测到 Glamourer 外部修改##ExtRestore"); _openExternalRestoreConfirm = false; }
        if (ImGui.BeginPopupModal("检测到 Glamourer 外部修改##ExtRestore", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextWrapped("你在试穿期间于 Glamourer 手动修改过外观。为防止覆盖你的新捏脸/修改，已暂停自动还原。");
            if (ImGui.Button("仍然强行还原"))
            {
                _wardrobe.RestoreBeforeWardrobe(out var fb, forceOverwriteExternal: true);
                ShowToast(fb);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("保留当前修改")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openRecycleModal) { ImGui.OpenPopup("已隐藏回收站##Recycle"); _openRecycleModal = false; }
        ImGui.SetNextWindowSize(new Vector2(420f, 320f), ImGuiCond.Appearing);
        bool recOpen = true;
        if (ImGui.BeginPopupModal("已隐藏回收站##Recycle", ref recOpen))
        {
            var hidden = _v3.State.HiddenModDirs.ToList();
            if (hidden.Count == 0) ImGui.TextColored(ColMuted, "回收站为空。");
            foreach (var dir in hidden)
            {
                ImGui.Text(dir);
                ImGui.SameLine();
                if (ImGui.SmallButton($"恢复##rec_{dir}")) _v3.SetHidden(dir, false);
            }
            if (ImGui.Button("关闭")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openPresetsModal) { ImGui.OpenPopup("我的搭配##Presets"); _openPresetsModal = false; }
        ImGui.SetNextWindowSize(new Vector2(440f, 340f), ImGuiCond.Appearing);
        bool preOpen = true;
        if (ImGui.BeginPopupModal("我的搭配##Presets", ref preOpen))
        {
            if (_config.Presets.Count == 0) ImGui.TextColored(ColMuted, "还没有保存过搭配。");
            foreach (var preset in _config.Presets)
            {
                if (ImGui.Button($"穿戴##p_{preset.Id}"))
                {
                    _presetService.ApplyPreset(preset, out var fb);
                    ShowToast(fb);
                }
                ImGui.SameLine();
                ImGui.Text(preset.Name);
            }
            if (ImGui.Button("关闭")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

    private static void CenterText(string text, Vector4 color)
    {
        var w = ImGui.CalcTextSize(text).X;
        ImGui.SetCursorPosX(Math.Max(0f, (ImGui.GetContentRegionAvail().X - w) * 0.5f));
        ImGui.TextColored(color, text);
    }
}
