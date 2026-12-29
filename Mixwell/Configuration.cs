using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Newtonsoft.Json;

namespace ModAtlas;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>
    /// Penumbra Mod 根目录（默认优先读取 Penumbra IPC，回退到此路径）。
    /// </summary>
    public string ModRootPath { get; set; } = string.Empty;

    /// <summary>
    /// 仅收录 Glamourer 可直接试穿的 Mod（服装/发型/饰品/武器）。
    /// 只影响索引暴露给界面的集合，不改动原始缓存文件；关闭后立刻恢复全库。
    /// </summary>
    public bool OnlyGlamourerWearableMods { get; set; } = true;

    /// <summary>
    /// 下载目录收件箱监控列表（不在属性初始化器里塞默认值，避免 Newtonsoft.Json 反序列化时每次重载都重复追加）。
    /// </summary>
    public List<string> InboxWatchPaths { get; set; } = new();

    /// <summary>
    /// 是否启用下载目录监控。
    /// </summary>
    public bool EnableInboxWatcher { get; set; } = true;

    /// <summary>
    /// 单 .pmp 文件是否自动直装（多文件压缩包仍进入收件箱勾选）。
    /// </summary>
    public bool AutoImportSinglePmp { get; set; } = false;

    /// <summary>
    /// 显存纹理缓存上限（LRU 回收）。
    /// </summary>
    public int MaxCachedTextures { get; set; } = 64;

    /// <summary>
    /// 卡片缩略图目标宽度（像素）。
    /// </summary>
    public int ThumbnailWidth { get; set; } = 640;

    /// <summary>
    /// 卡片网格单张卡片宽度（像素，可在主界面实时拖动缩放）。
    /// </summary>
    public float CardWidth { get; set; } = 240f;

    /// <summary>整套衣橱的竖版封面卡片宽度（150~320 px）。</summary>
    public float WardrobeCardWidth { get; set; } = 224f;

    /// <summary>任意 Mod 的星标收藏，大小写不敏感。</summary>
    public HashSet<string> FavoriteModDirs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 批量自动拍封面时，每次重绘后等待的毫秒数。
    /// </summary>
    public int CaptureRedrawDelayMs { get; set; } = 1200;

    /// <summary>
    /// 自动拍武器时用于触发「拔出/收起武器」的按键（单个字母 A-Z 或数字 0-9，默认 Z = FFXIV 默认拔刀键）。
    /// </summary>
    public string CaptureDrawWeaponKey { get; set; } = "Z";

    /// <summary>
    /// 自动拍封面时的居中裁切宽度比例（0.2 ~ 1.0）。
    /// </summary>
    public float CaptureCropWidthRatio { get; set; } = 0.45f;

    /// <summary>
    /// 自动拍封面时的居中裁切高度比例（0.2 ~ 1.0）。
    /// </summary>
    public float CaptureCropHeightRatio { get; set; } = 0.72f;

    /// <summary>
    /// 每个 Mod 的用户自定义标签（Key = Mod 文件夹名）。
    /// </summary>
    public Dictionary<string, List<string>> CustomTags { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 用户自定义关键词自动分类规则（关键词 -> 标签名）。
    /// </summary>
    public Dictionary<string, string> KeywordTagRules { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Bibo"] = "Bibo+",
        ["TBSE"] = "TBSE",
        ["Lala"] = "拉拉菲尔",
        ["Gen3"] = "Gen3"
    };

    /// <summary>
    /// 标记为「新导入」的 Mod 文件夹名集合（跨线程读写请持有 NewImportedModsLock）。
    /// </summary>
    public HashSet<string> NewImportedMods { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>保护 NewImportedMods 跨线程访问的内存锁（不序列化）。</summary>
    [JsonIgnore]
    public object NewImportedModsLock { get; } = new();

    /// <summary>
    /// 每个 Mod 绑定的预览图相对路径列表（存储在独立缩略图目录中，零侵入原库）。
    /// </summary>
    public Dictionary<string, List<string>> ModPreviewFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 预留：第二阶段「外观预设快照」数据。
    /// </summary>
    public List<Core.Models.ModPreset> Presets { get; set; } = new();

    /// <summary>
    /// 预留：第三阶段「按职业/场景自动切换」规则。
    /// </summary>
    public List<Core.Models.AutoSwitchRule> AutoSwitchRules { get; set; } = new();

    /// <summary>
    /// 自动动态优先级排序（原 PenumbraDynamicPriority 的全部设置，作为一个独立配置节点保存）。
    /// </summary>
    public Modules.DynamicPriority.DynamicPriorityConfig DynamicPriority { get; set; } = new();

    /// <summary>
    /// 是否已尝试成功迁移旧独立插件的配置；成功后不再读取旧文件，避免覆盖用户后续修改。
    /// </summary>
    public bool DynamicPriorityMigrated { get; set; } = false;

    // ===================== Stage 1 新增（衣橱 / OC / 预览屏蔽） =====================
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public bool WardrobeCompactSidebar { get; set; } = true;
    /// <summary>主窗口上次关闭/拖拽后的屏幕位置与大小；-1 表示尚未自定义过（首次启动或刚恢复默认）。</summary>
    public float MainWindowPosX { get; set; } = -1f;
    public float MainWindowPosY { get; set; } = -1f;
    public float MainWindowWidth { get; set; } = -1f;
    public float MainWindowHeight { get; set; } = -1f;
    /// <summary>衣橱 Mod 列表视图模式：false = 画报图片视图（3:4 封面卡），true = 基础信息视图（紧凑信息卡，适合未拍图 Mod）。</summary>
    public bool WardrobeInfoViewMode { get; set; } = false;
    public float WindowBgAlpha { get; set; } = 0.86f;
    /// <summary>0=高定黑金, 1=柔雾蔷薇, 2=清透琉璃。</summary>
    public int ThemePreset { get; set; } = 0;

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<Core.Models.CharacterCard> CharacterCards { get; set; } = new();
    public string ActiveCharacterCardId { get; set; } = string.Empty;

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<string, string> ModNotes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public HashSet<string> RandomExcludedMods { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public HashSet<string> HiddenPreviewPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>旧版遗留缩略图元数据（现已迁移至独立 thumbnails/index.json；迁移清空后不再写入 Mixwell.json）。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<string, string> PreviewMetaTags { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool ShouldSerializePreviewMetaTags() => PreviewMetaTags != null && PreviewMetaTags.Count > 0;

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<uint, string> JobWeaponBindings { get; set; } = new();

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<string, string> ActiveSlotModDirs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>按 ModDir 记住用户手动拖过的高跟高度（米）；优先级高于 Mod 元数据解析。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<string, float> ShoeHeelHeights { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>试穿脚部/套装时是否自动套用三级高跟逻辑。</summary>
    public bool AutoApplyHeelHeight { get; set; } = true;

    /// <summary>衣橱主分类胶囊的自定义顺序；为空时使用默认分类顺序。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> WardrobeCategoryOrder { get; set; } = new();

    /// <summary>卡片排序模式：0 = 默认（置顶/已穿/收藏优先），1 = 最近更新（新→旧），2 = 名称 A-Z。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public int WardrobeSortMode { get; set; } = 0;

    /// <summary>用户手动置顶的 Mod DirectoryName，按置顶顺序存放，匹配时大小写不敏感。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> PinnedModDirs { get; set; } = new();

    /// <summary>用户手动置顶的搭配 Id，按置顶顺序存放。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> PinnedPresetIds { get; set; } = new();

    /// <summary>发型页种族筛选胶囊自定义顺序（空时按当前种族优先 + 数量降序）。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> HairRaceFilterOrder { get; set; } = new();

    /// <summary>武器页职业筛选胶囊自定义顺序（空时按当前职业优先 + 数量降序）。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<uint> WeaponJobFilterOrder { get; set; } = new();

    public bool AutoApplyOnJobChange { get; set; } = true;
    public bool GlobalBindingPriority { get; set; } = false;
    public bool AutoCaptureMissingCoverOnPreview { get; set; } = false;
    public bool AutoHideGameHudOnCapture { get; set; } = true;
    /// <summary>连拍单件（头部/上衣/手部/下装/脚部/饰品/发型）时临时隐藏无关部位，避免原穿搭遮挡。</summary>
    public bool CaptureHideUnrelatedSlots { get; set; } = true;
    /// <summary>截图抓拍模式：0 = 自动（优先原生游戏截图，失败回退窗口抓拍），1 = 纯净窗口抓拍（GDI），2 = 仅原生游戏截图。</summary>
    public int CaptureScreenshotMode { get; set; } = 0;
    /// <summary>原生游戏截图快捷键（支持 PrintScreen / F9~F12 / ScrollLock / Insert / Home 等，适配无 PrtSc 键盘）。</summary>
    public string CaptureNativeScreenshotKey { get; set; } = "PrintScreen";

    /// <summary>持久化他人/宠物/NPC 外观绑定（Wave 2B）。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<Core.Models.TargetAppearanceBinding> TargetBindings { get; set; } = new();
}
