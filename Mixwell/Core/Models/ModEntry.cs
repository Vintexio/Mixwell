using System;
using System.Collections.Generic;

namespace ModAtlas.Core.Models;

/// <summary>
/// 鍗曚釜 Penumbra Mod 鐨勮交閲忕储寮曟潯鐩紙浠呰В鏋愰《灞?JSON锛屼笉鎺ヨЕ澶т綋绉簩杩涘埗鏂囦欢锛夈€?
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
    /// 鑷姩鍒嗙被缁撴灉锛堟敮鎸佸鏍囩褰掑睘锛屽 ["濂楄", "涓婅。", "涓嬭"]锛夈€?
    /// </summary>
    public List<string> Categories { get; set; } = new();

    /// <summary>
    /// 璇嗗埆鍑虹殑瑁呭閮ㄤ綅鎴栬祫婧愮被鍨嬶紙濡?"涓婅。", "鍙戝瀷 142"锛夈€?
    /// </summary>
    public List<string> Slots { get; set; } = new();

    /// <summary>
    /// 璇?Mod 鏇挎崲鐨勫彂鍨嬬紪鍙凤紙濡?h0115 -> 115锛屾寜鍙戠幇椤哄簭鍘婚噸锛夈€?
    /// </summary>
    public List<int> HairIds { get; set; } = new();

    /// <summary>鎸夌鏃忔€у埆鐮侊紙濡?c0801锛夊綊绫荤殑鍙戝瀷缂栧彿銆?/summary>
    public Dictionary<string, List<int>> HairIdsByRace { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>璇?Mod 姝﹀櫒鍙鍝簺鑱屼笟浣跨敤锛圠umina ClassJob RowId锛夈€?/summary>
    public List<uint> WeaponJobIds { get; set; } = new();

    /// <summary>
    /// 閫氳繃 Lumina 鍙嶆煡鍑虹殑鍥芥湇涓枃鍘熺増瑁呭/鐗╁搧淇℃伅銆?
    /// </summary>
    public List<VanillaItemRef> VanillaItems { get; set; } = new();

    /// <summary>
    /// 椤跺眰 JSON 涓０鏄庣殑鎵€鏈夋父鎴忔枃浠惰矾寰勶紙鐢ㄤ簬鍐茬獊妫€娴嬩笌鑷姩鍒嗙被锛夈€?
    /// </summary>
    public List<string> ReplacedGamePaths { get; set; } = new();

    /// <summary>
    /// 椤跺眰 group_*.json 涓殑瀛愰€夐」缁勪俊鎭€?
    /// </summary>
    public List<ModOptionGroup> OptionGroups { get; set; } = new();

    /// <summary>
    /// 鏄惁閫傚悎閫氳繃 Glamourer 绌挎埓鑷姩鎷嶆憚灏侀潰锛堟湇瑁?鍙戝瀷/姝﹀櫒锛夈€?
    /// </summary>
    public bool SupportsAutoCapture { get; set; }

    /// <summary>浣撳瀷搴曞骇瀹舵棌锛?Unknown" / "Universal" / "Bibo" / "TRE" / "Gen3" / "TBSE"銆?/summary>
    public string BodyFamily { get; set; } = "Unknown";

    /// <summary>缁嗗垎浣撳瀷鍚嶏紙濡?"YAB"銆?Bibo+"銆?Lavabod"銆?TitanFirm"銆?TBSE-X"锛夈€?/summary>
    public string BodySubType { get; set; } = string.Empty;

    /// <summary>鏄惁涓虹函搴曞眰鍩虹浣撳瀷妯″瀷 Mod锛堜笉鍚父瑙勮澶囷紝涔熶笉鍚函璐村浘/濡嗗/楠ㄩ锛夈€?/summary>
    public bool IsBaseBodyMod { get; set; }

    /// <summary>
    /// 鐩綍鍐呭彂鐜扮殑鍘熷鑷甫鍥剧墖璺緞锛堜竴绾ц嚜鍔ㄦ彁鍥炬潵婧愶級銆?
    /// </summary>
    public List<string> DiscoveredEmbeddedImages { get; set; } = new();

    // 杩愯鏃剁姸鎬侊紙浠?Penumbra IPC 瀹炴椂鍚屾锛屼笉鍐欏叆纾佺洏缂撳瓨锛?
    public bool IsEnabled { get; set; }
    public int Priority { get; set; }
    public List<string> ConflictingModDirs { get; set; } = new();
    public bool IsShadowedByConflict { get; set; }
}

public class VanillaItemRef
{
    /// <summary>Glamourer 鐗╁搧 ID锛氬師鐗堢墿鍝佷负 RowId锛汵PC/鑷畾涔夋ā鍨嬩负 64 浣?CustomItemId銆?/summary>
    public ulong ItemId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string SlotName { get; set; } = string.Empty;
    public byte EquipSlotCategory { get; set; }
    public ushort ModelId { get; set; }
    /// <summary>ModelMain 涓殑鏉愯川鍙樹綋鍙凤紙鏃х紦瀛樻棤姝ゅ瓧娈垫椂涓?0锛夈€?/summary>
    public ushort VariantId { get; set; }
}

public class ModOptionGroup
{
    public string GroupName { get; set; } = string.Empty;
    public string Type { get; set; } = "Single"; // Single / Multi
    public List<string> Options { get; set; } = new();
}

/// <summary>
/// 棰勭暀锛氱浜岄樁娈点€屽瑙傞璁惧揩鐓с€嶆暟鎹ā鍨嬨€?
/// </summary>
[Serializable]
public class ModPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string CollectionName { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>鍏ㄨ韩鐓у皝闈㈣矾寰勶紱鐩稿璺緞鎸夋彃浠堕厤缃洰褰曡В鏋愩€?/summary>
    public string CoverImagePath { get; set; } = string.Empty;

    /// <summary>Glamourer 瀹屾暣鐜╁澶栬锛堣澶囥€佹煋鑹层€佹崗鑴搞€佸彂鍨嬶級鐨?Base64 蹇収銆?/summary>
    public string GlamourerStateBase64 { get; set; } = string.Empty;

    /// <summary>鎴愬鎹㈣鎵€绠＄悊鐨?Penumbra Mod锛堜粎鏈嶈/鍙戝瀷/楗板搧/姝﹀櫒/浣撳瀷濡嗗锛屼笉鍚?UI 涓庨煶鏁堬級銆?/summary>
    public List<PresetModState> EnabledMods { get; set; } = new();

    public bool IsFavorite { get; set; }

    /// <summary>濂楄澶囨敞銆?/summary>
    public string Note { get; set; } = string.Empty;

    /// <summary>鍗曠嫭鑱屼笟缁戝畾锛堜紭鍏堢骇鏈€楂橈級銆?/summary>
    public List<uint> BoundJobIds { get; set; } = new();

    /// <summary>鑱岃兘缁勭粦瀹氾細"Tank","Healer","Melee","Ranged","Caster","Crafter","Gatherer","All"锛堜紭鍏堢骇浣庝簬鍗曠嫭缁戝畾锛夈€?/summary>
    public List<string> BoundRoleGroups { get; set; } = new();

    /// <summary>鍒囨崲濂楄鏃舵槸鍚﹁繛鍚屾鍣ㄤ竴璧峰簲鐢ㄣ€?/summary>
    public bool IncludeWeapon { get; set; } = false;

    /// <summary>鏄惁浠?Glamourer 璁捐瀵煎叆锛堜粎澧為噺鍚敤/鎻愭潈鍖归厤 Mod 骞跺彧搴旂敤璁捐涓嬀閫?Apply 鐨勯儴浣嶏紝涓嶆壒閲忓叧闂韩涓婂叾浠?Mod锛夈€?/summary>
    public bool IsGlamourerImport { get; set; }
    public bool IncludeHair { get; set; } = true;

    /// <summary>鐢ㄦ埛宸插湪姝т箟鎸戦€夊脊绐椾腑鎵嬪姩纭骞跺啓鍏ヨ棰勮鐨勭簿纭?Mod 鍒楄〃锛涗负 true 鏃剁洿鎺ユ寜 EnabledMods 搴旂敤锛屼笉鍐嶅弽鏌ョ寽娴嬨€?/summary>
    public bool IsUserConfirmedMods { get; set; }

    /// <summary>淇濆瓨濂楄鏃?SimpleHeels 鐨勫綋鍓嶉珮璺熼珮搴︼紙绫筹級锛涙棫棰勮涓虹┖锛屼繚鎸佸師瑙勫垯銆?/summary>
    public float? HeelOffset { get; set; }

    /// <summary>鏃х増鎵嬪姩棰勮缁撴瀯锛屼繚鐣欎互鍏煎鍘嗗彶閰嶇疆銆?/summary>
    public Dictionary<string, ModPresetItem> Mods { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<IsolatedSlotMount>? IsolatedSlotMounts { get; set; }
}

[Serializable]
public sealed class IsolatedSlotMount
{
    public string SlotKey { get; set; } = string.Empty;
    public string ModDir { get; set; } = string.Empty;
    public Dictionary<string, List<string>> OptionSnapshot { get; set; } = new(StringComparer.OrdinalIgnoreCase);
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

[Serializable]
public class CharacterCardModState
{
    public string ModDir { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public int Priority { get; set; }
    public Dictionary<string, List<string>> Settings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// OC 瑙掕壊鍗★細淇濆瓨鐜╁鑷畾涔夊瑙傦紙鑲よ壊/鐬宠壊/鍙戣壊/鎸戞煋/鍞囪壊/濡嗗鑹诧級涓庤鑹蹭俊鎭€?
/// </summary>
[Serializable]
public class CharacterCard
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string RaceCode { get; set; } = string.Empty;
    public string RaceDisplayName { get; set; } = string.Empty;
    /// <summary>Glamourer Customize 瀹屾暣 JSON锛堝惈鑲よ壊/鐬宠壊/鍙戣壊/鎸戞煋/鍞囪壊/濡嗗鑹诧級銆?/summary>
    public string CustomizeJson { get; set; } = string.Empty;
    public bool IncludeHair { get; set; } = true;
    public string CoverImagePath { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    /// <summary>缁戝畾鐨?Customize+ 韬潗棰勮 UniqueId锛涚┖琛ㄧず涓嶇粦瀹氥€?/summary>
    public string CustomizePlusProfileId { get; set; } = string.Empty;
    public string CustomizePlusProfileName { get; set; } = string.Empty;
    /// <summary>瑙掕壊鍗″簳灞傦紙浼樺厛绾?500锛夌粦瀹氱殑 Mod 鐩綍锛堥潰闆?鑰冲熬/搴曟ā/濡嗗绛夛級銆?/summary>
    public List<string> BoundModDirs { get; set; } = new();
    public string LinkedGlamourerDesignId { get; set; } = string.Empty;
    public string LinkedGlamourerDesignName { get; set; } = string.Empty;
    public List<CharacterCardModState> DiffMods { get; set; } = new();
}

/// <summary>
/// 鎸佷箙鍖栫洰鏍囧瑙傜粦瀹氾細鎶婃煇涓帺瀹?/ 瀹犵墿 / NPC 鐨勫悕瀛楃粦瀹氬埌涓€濂椼€屾垜鐨勬惌閰嶃€?BoundPresetId) 鍜?鎴栦竴寮犺鑹插崱 (BoundCardId)銆?
/// 鐩爣杩涘叆瑙嗛噹鍚庣敱 WardrobeSlotService 鑷姩搴旂敤涓€娆★紙绂诲紑瑙嗛噹鍚庡啀鍑虹幇浼氶噸鏂板簲鐢級銆?
/// </summary>
[Serializable]
public class TargetAppearanceBinding
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string TargetName { get; set; } = string.Empty;
    /// <summary>"Player" / "Pet" / "Npc"銆?/summary>
    public string TargetKind { get; set; } = "Player";
    public string? BoundPresetId { get; set; }
    public string? BoundCardId { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// 棰勭暀锛氱涓夐樁娈点€屾寜鑱屼笟/鍦烘櫙鑷姩鍒囨崲銆嶈鍒欐ā鍨嬨€?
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
/// 涓嬭浇鐩綍鏀朵欢绠辨潯鐩€?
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
    public string StatusMessage { get; set; } = "绛夊緟纭";
}

public class InboxPackageVariant
{
    public string EntryPath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Selected { get; set; } = true;
}


