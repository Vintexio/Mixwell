using System;
using System.Collections.Generic;
using System.Linq;
namespace ModAtlas.Services;
public sealed record CharacterCardLayer(string CharacterKey, IReadOnlyCollection<string> BoundModDirs, string SnapshotId, int Priority = 500);
public sealed record ClothingLayerResult(IReadOnlyList<string> ActiveLayers, int AssignedPriority, bool PreservedOtherLayer);
public sealed record EquipConflict(string Slot, ulong VanillaItemId, string ExistingMod, string IncomingMod);
public sealed record ResourceWearability(bool Allowed, string Reason);
public sealed record SnapshotRestoreResult(bool Allowed, string Reason, string? Snapshot);
public sealed class WardrobeSafetyPolicy
{
 public const int CharacterCardPriority=500, ClothingBasePriority=600;
 public static ClothingLayerResult AddOrSwitchClothing(IEnumerable<string> activeLayers,string layer,bool removeExistingOutfit=false){var list=activeLayers.Where(x=>!string.Equals(x,layer,StringComparison.OrdinalIgnoreCase)).ToList(); if(removeExistingOutfit)list.Clear();list.Add(layer);return new(list,ClothingBasePriority+list.Count-1,!removeExistingOutfit);}
 public static IReadOnlyList<EquipConflict> FindConflicts(IEnumerable<(string Mod, ulong ItemId, string Slot)> existing,IEnumerable<(string Mod, ulong ItemId, string Slot)> incoming)=> (from a in existing from b in incoming where a.ItemId!=0&&a.ItemId==b.ItemId&&string.Equals(a.Slot,b.Slot,StringComparison.OrdinalIgnoreCase)&&!string.Equals(a.Mod,b.Mod,StringComparison.OrdinalIgnoreCase) select new EquipConflict(a.Slot,a.ItemId,a.Mod,b.Mod)).ToList();
 public static ResourceWearability CanWear(bool optionEnabled,string race,string gender,bool resourceExists,bool head,bool hairExplicit,bool isHair=false){if(!optionEnabled)return new(false,"当前选项未启用");if(!resourceExists)return new(false,head?"头部缺少有效资源":"缺少有效替换资源");if(head&&string.IsNullOrWhiteSpace(race))return new(false,"缺少种族适配信息");if(head&&string.IsNullOrWhiteSpace(gender))return new(false,"缺少性别适配信息");if(isHair&&!hairExplicit)return new(false,"发型默认锁定");return new(true,"允许穿戴");}
 public static SnapshotRestoreResult CheckRestore(string characterKey,string expectedFingerprint,string currentFingerprint,string? snapshot,ISet<string> knownKeys){if(!knownKeys.Contains(characterKey))return new(false,"角色快照不存在",null);if(!string.Equals(expectedFingerprint,currentFingerprint,StringComparison.Ordinal))return new(false,"检测到外部修改，已停止自动还原",null);return new(true,"允许还原",snapshot);}
}

