using System;
using System.IO;
using System.Linq;
using Xunit;
using ModAtlas.Core.Models;
using ModAtlas.Services;
namespace Mixwell.Tests;
public sealed class WardrobeV3ArchiveAndFilterTests
{
 [Fact] public void ArchiveRoundtripAndUndo(){var d=Path.Combine(Path.GetTempPath(),"wv3-arc-"+Guid.NewGuid().ToString("N"));try{var s=new WardrobeV3Service(d);s.SetIncluded("dress",true);s.SetArchived("dress",true);Assert.Contains("dress",s.State.ArchivedModDirs);Assert.True(s.Undo());Assert.DoesNotContain("dress",s.State.ArchivedModDirs);s.SetArchived("dress",true);var loaded=new WardrobeV3Service(d);Assert.Contains("dress",loaded.State.ArchivedModDirs);loaded.SetArchived("dress",false);Assert.False(loaded.IsArchived("dress"));}finally{if(Directory.Exists(d))Directory.Delete(d,true);}}
 [Fact] public void WeaponAndBundleVisibilityRules(){var weapon=new ModEntry{DirectoryName="w",VanillaItems={new VanillaItemRef{EquipSlotCategory=1}}};Assert.True(ModIndexService.IsPureWeaponMod(weapon));Assert.False(ModIndexService.IsVisibleInSlot(weapon,"all"));var set=new ModEntry{DirectoryName="s",VanillaItems={new VanillaItemRef{EquipSlotCategory=4},new VanillaItemRef{EquipSlotCategory=7}}};Assert.True(ModIndexService.IsVisibleInSlot(set,"set"));Assert.False(ModIndexService.IsVisibleInSlot(set,"body"));var overrides=new System.Collections.Generic.Dictionary<string,System.Collections.Generic.HashSet<string>>(StringComparer.OrdinalIgnoreCase){{"s",new System.Collections.Generic.HashSet<string>{"body"}}};Assert.True(ModIndexService.IsVisibleInSlot(set,"body",overrides));}
}
