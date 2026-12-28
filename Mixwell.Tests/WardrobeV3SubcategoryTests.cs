using Xunit;using System.IO;using ModAtlas.Services;
namespace Mixwell.Tests;
public sealed class WardrobeV3SubcategoryTests { [Fact] public void CreatePersistsEmptyAndRestore(){var d=Path.Combine(Path.GetTempPath(),"sub-"+System.Guid.NewGuid());var s=new WardrobeV3Service(d);try{var x=s.AddSubcategory("part","Custom");Assert.Equal("Custom",x.Name);var r=new WardrobeV3Service(d);Assert.Single(r.State.CustomSubcategories);Assert.True(r.SetSubcategoryDeleted(x.Id,true));Assert.True(r.SetSubcategoryDeleted(x.Id,false));}finally{Directory.Delete(d,true);}} }
