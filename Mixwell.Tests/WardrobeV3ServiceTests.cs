using System; using System.IO; using System.Linq; using Xunit; using ModAtlas.Services;
namespace Mixwell.Tests;
public sealed class WardrobeV3ServiceTests {
 static WardrobeV3Service New(out string d){d=Path.Combine(Path.GetTempPath(),"wv3-"+Guid.NewGuid().ToString("N"));return new WardrobeV3Service(d);}
 [Fact] public void EmptyAndIncludedHiddenRestore(){var s=New(out var d);try{Assert.Empty(s.State.WardrobeIncludedDirs);s.SetIncluded("a",true);s.SetHidden("a",true);Assert.Contains("a",s.State.HiddenModDirs);s.SetHidden("a",false);Assert.DoesNotContain("a",s.State.HiddenModDirs);}finally{Directory.Delete(d,true);}}
 [Fact] public void DetectNewTracksKnown(){var s=New(out var d);try{Assert.Equal(new[]{"a","b"},s.DetectNew(new[]{"a","b"}));Assert.Empty(s.DetectNew(new[]{"a"}));}finally{Directory.Delete(d,true);}}
 [Fact] public void CategoriesAndPriority(){var s=New(out var d);try{var a=s.AddCategory("A");var b=s.AddCategory("B");s.AddCategory("C");Assert.True(s.MoveCategory(b.Id,-1));Assert.True(s.RenameCategory(a.Id,"Renamed"));Assert.True(s.DeleteCategory(a.Id));Assert.True(s.RestoreCategory(a.Id));s.Mutate(x=>x.CustomCategories.First(c=>c.Id==b.Id).Keywords.Add("dress"));s.SetSubcategory("m","Manual");Assert.Equal("Manual",s.ResolveSubcategory("m","dress"));Assert.Equal("B",s.ResolveSubcategory("x","dress"));}finally{Directory.Delete(d,true);}}
 [Fact] public void StateRoundtripUndoAndBackups(){var s=New(out var d);try{s.Mutate(x=>x.SidebarOnRight=true);s.Save();Assert.True(File.Exists(Path.Combine(d,"wardrobe_v3.json")));var r=new WardrobeV3Service(d);Assert.NotNull(r.State);}finally{Directory.Delete(d,true);}}ing System; using System.IO; using System.Linq; using Xunit; using ModAtlas.Services;
namespace Mixwell.Tests;
public sealed class WardrobeV3ServiceTests {
 static WardrobeV3Service New(out string d){d=Path.Combine(Path.GetTempPath(),"wv3-"+Guid.NewGuid().ToString("N"));return new WardrobeV3Service(d);}
 [Fact] public void EmptyAndIncludedHiddenRestore(){var s=New(out var d);try{Assert.Empty(s.State.WardrobeIncludedDirs);s.SetIncluded("a",true);s.SetHidden("a",true);Assert.Contains("a",s.State.HiddenModDirs);s.SetHidden("a",false);Assert.DoesNotContain("a",s.State.HiddenModDirs);}finally{Directory.Delete(d,true);}}
 [Fact] public void DetectNewTracksKnown(){var s=New(out var d);try{Assert.Equal(new[]{"a","b"},s.DetectNew(new[]{"a","b"}));Assert.Empty(s.DetectNew(new[]{"a"}));}finally{Directory.Delete(d,true);}}
 [Fact] public void CategoriesAndPriority(){var s=New(out var d);try{var a=s.AddCategory("A");var b=s.AddCategory("B");s.AddCategory("C");Assert.True(s.MoveCategory(b.Id,-1));Assert.True(s.RenameCategory(a.Id,"Renamed"));Assert.True(s.DeleteCategory(a.Id));Assert.True(s.RestoreCategory(a.Id));s.Mutate(x=>x.CustomCategories.First(c=>c.Id==b.Id).Keywords.Add("dress"));s.SetSubcategory("m","Manual");Assert.Equal("Manual",s.ResolveSubcategory("m","dress"));Assert.Equal("B",s.ResolveSubcategory("x","dress"));}finally{Directory.Delete(d,true);}}
 [Fact] public void StateRoundtripUndoAndBackups(){var s=New(out var d);try{for(int i=0;i<25;i++)s.Mutate(x=>x.CustomSortOrder.Add(i.ToString()));s.Undo();s.Mutate(x=>{x.SidebarOnRight=true;x.ModSavedOptions["m"]=new(){"x"};x.SlotVisibilityOverrides["m"]=new(){"Body"};});var b=s.MergeBundle("set",new[]{"m","n"},true);Assert.Contains("m",s.State.HiddenModDirs);for(int i=0;i<5;i++)s.Save();Assert.True(File.Exists(Path.Combine(d,"wardrobe_v3.json.bak")));var r=new WardrobeV3Service(d);Assert.Equal(true,r.State.SidebarOnRight);Assert.Equal("set",r.State.Bundles[0].Name);}finally{Directory.Delete(d,true);}}
}



