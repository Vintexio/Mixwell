using System;
using System.Collections.Generic;

namespace ModAtlas.Core.Models;

/// <summary>
/// 单个 Penumbra Mod 的轻量索引条目（仅解析顶层 JSON，不接触大体积二进制文件）。
/// </summary>
public class ModEntry
{
    public string DirectoryName { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTime LastWriteTimeUtc { get; set; }

    /// <summary>
    /// 自动分类结果（支持多标签归属，如 ["套装", "上衣", "下装"]）。
    /// </summary>
    public List<string> Categories { get; set; } = new();

    /// <summary>
    /// 识别出的装备部位或资源类型（如 "上衣", "发型 142"）。
    /// </summary>
    public List<string> Slots { get; set; } = new();

    /// <summary>
    /// 该 Mod 替换的发型编号（如 h0115 -> 115，按发现顺序去重）。
    /// </summary>
    public List<int> HairIds { get; set; } = new();

    /// <summary>按种族性别码（如 c0801）归类的发型编号。</summary>
    public Dictionary<string, List<int>> HairIdsByRace { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>该 Mod 武器可被哪些职业使用（Lumina ClassJob RowId）。</summary>
    public List<uint> WeaponJobIds { get; set; } = new();

    /// <summary>
    /// 通过 Lumina 反查出的国服中文原版装备/物品信息。
    /// </summary>
    public List<VanillaItemRef> VanillaItems { get; set; } = new();

    /// <summary>
    /// 顶层 JSON 中声明的所有游戏文件路径（用于冲突检测与自动分类）。
    /// </summary>
    public List<string> ReplacedGamePaths { get; set; } = new();

    /// <summary>
    /// 顶层 group_*.json 中的子选项组信息。
    /// </summary>
    public List<ModOptionGroup> OptionGroups { get; set; } = new();

    /// <summary>
    /// 是否适合通过 Glamourer 穿戴自动拍摄封面（服装/发型/武器）。
    /// </summary>
    public bool SupportsAutoCapture { get; set; }

    /// <summary>体型底座家族："Unknown" / "Universal" / "Bibo" / "TRE" / "Gen3" / "TBSE"。</summary>
    public string BodyFamily { get; set; } = "Unknown";

    /// <summary>细分体型名（如 "YAB"、"Bibo+"、"Lavabod"、"TitanFirm"、"TBSE-X"）。</summary>
    public string BodySubType { get; set; } = string.Empty;

    /// <summary>是否为纯底层基础体型模型 Mod（不含常规装备，也不含纯贴图/妆容/骨骼）。</summary>
    public bool IsBaseBodyMod { get; set; }

    /// <summary>
    /// 目录内发现的原始自带图片路径（一级自动提图来源）。
    /// </summary>
    public List<string> DiscoveredEmbeddedImages { get; set; } = new();

    // 运行时状态（从 Penumbra IPC 实时同步，不写入磁盘缓存）
    public bool IsEnabled { get; set; }
    public int Priority { get; set; }
    public List<string> ConflictingModDirs { get; set; } = new();
    public bool IsShadowedByConflict { get; set; }
}

public class VanillaItemRef
{
    /// <summary>Glamourer 物品 ID：原版物品为 RowId；NPC/自定义模型为 64 位 CustomItemId。</summary>
    public ulong ItemId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string SlotName { get; set; } = string.Empty;
    public byte EquipSlotCategory { get; set; }
    public ushort ModelId { get; set; }
    /// <summary>ModelMain 中的材质变体号（旧缓存无此字段时为 0）。</summary>
    public ushort VariantId { get; set; }
}

public class ModOptionGroup
{
    public string GroupName { get; set; } = string.Empty;
    public string Type { get; set; } = "Single"; // Single / Multi
    public List<string> Options { get; set; } = new();
}

/// <summary>
/// 预留：第二阶段「外观预设快照」数据模型。
/// </summary>
[Serializable]
public class ModPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string CollectionName { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>全身照封面路径；相对路径按插件配置目录解析。</summary>
    public string CoverImagePath { get; set; } = string.Empty;

    /// <summary>Glamourer 完整玩家外观（装备、染色、捏脸、发型）的 Base64 快照。</summary>
    public string GlamourerStateBase64 { get; set; } = string.Empty;

    /// <summary>成套换装所管理的 Penumbra Mod（仅服装/发型/饰品/武器/体型妆容，不含 UI 与音效）。</summary>
    public List<PresetModState> EnabledMods { get; set; } = new();

    public bool IsFavorite { get; set; }

    /// <summary>套装备注。</summary>
    public string Note { get; set; } = string.Empty;

    /// <summary>单独职业绑定（优先级最高）。</summary>
    public List<uint> BoundJobIds { get; set; } = new();

    /// <summary>职能组绑定："Tank","Healer","Melee","Ranged","Caster","Crafter","Gatherer","All"（优先级低于单独绑定）。</summary>
    public List<string> BoundRoleGroups { get; set; } = new();

    /// <summary>切换套装时是否连同武器一起应用。</summary>
    public bool IncludeWeapon { get; set; } = false;

    /// <summary>是否从 Glamourer 设计导入（仅增量启用/提权匹配 Mod 并只应用设计中勾选 Apply 的部位，不批量关闭身上其他 Mod）。</summary>
    public bool IsGlamourerImport { get; set; }

    /// <summary>用户已在歧义挑选弹窗中手动确认并写入该预设的精确 Mod 列表；为 true 时直接按 EnabledMods 应用，不再反查猜测。</summary>
    public bool IsUserConfirmedMods { get; set; }

    /// <summary>保存套装时 SimpleHeels 的当前高跟高度（米）；旧预设为空，保持原规则。</summary>
    public float? HeelOffset { get; set; }

    /// <summary>旧版手动预设结构，保留以兼容历史配置。</summary>
    public Dictionary<string, ModPresetItem> Mods { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

[Serializable]
public class PresetModState
{
    public string ModDir { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public int Priority { get; set; }
    public Dictionary<string, List<string>> Settings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

[Serializable]
public class ModPresetItem
{
    public bool Enabled { get; set; }
    public int Priority { get; set; }
    public Dictionary<string, List<string>> Settings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// OC 角色卡：保存玩家自定义外观（肤色/瞳色/发色/挑染/唇色/妆容色）与角色信息。
/// </summary>
[Serializable]
public class CharacterCard
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string RaceCode { get; set; } = string.Empty;
    public string RaceDisplayName { get; set; } = string.Empty;
    /// <summary>Glamourer Customize 完整 JSON（含肤色/瞳色/发色/挑染/唇色/妆容色）。</summary>
    public string CustomizeJson { get; set; } = string.Empty;
    public bool IncludeHair { get; set; } = true;
    public string CoverImagePath { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    /// <summary>绑定的 Customize+ 身材预设 UniqueId；空表示不绑定。</summary>
    public string CustomizePlusProfileId { get; set; } = string.Empty;
    public string CustomizePlusProfileName { get; set; } = string.Empty;
    /// <summary>角色卡底层（优先级 500）绑定的 Mod 目录（面雕/耳尾/底模/妆容等）。</summary>
    public List<string> BoundModDirs { get; set; } = new();
}

/// <summary>
/// 持久化目标外观绑定：把某个玩家 / 宠物 / NPC 的名字绑定到一套「我的搭配」(BoundPresetId) 和/或一张角色卡 (BoundCardId)。
/// 目标进入视野后由 WardrobeSlotService 自动应用一次（离开视野后再出现会重新应用）。
/// </summary>
[Serializable]
public class TargetAppearanceBinding
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string TargetName { get; set; } = string.Empty;
    /// <summary>"Player" / "Pet" / "Npc"。</summary>
    public string TargetKind { get; set; } = "Player";
    public string? BoundPresetId { get; set; }
    public string? BoundCardId { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// 预留：第三阶段「按职业/场景自动切换」规则模型。
/// </summary>
[Serializable]
public class AutoSwitchRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public uint? ClassJobId { get; set; }
    public uint? TerritoryId { get; set; }
    public string TargetCollectionOrPreset { get; set; } = string.Empty;
}

/// <summary>
/// 下载目录收件箱条目。
/// </summary>
public class InboxItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SourceFilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public DateTime DetectedAtUtc { get; set; } = DateTime.UtcNow;
    public bool IsArchive { get; set; }
    public List<InboxPackageVariant> Variants { get; set; } = new();
    public List<string> EmbeddedImageEntries { get; set; } = new();
    public string StatusMessage { get; set; } = "等待确认";
}

public class InboxPackageVariant
{
    public string EntryPath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Selected { get; set; } = true;
}
