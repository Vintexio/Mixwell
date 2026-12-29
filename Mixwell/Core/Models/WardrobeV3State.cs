using System;
using System.Collections.Generic;
namespace ModAtlas.Core.Models;
[Serializable] public sealed class FavoriteSlotPiece
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SlotKey { get; set; } = string.Empty;
    public string ModDir { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? CoverImagePath { get; set; }
    public Dictionary<string, List<string>> OptionSnapshot { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Pinned { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
[Serializable] public sealed class WardrobeV3Category { public string Id {get;set;}=Guid.NewGuid().ToString("N"); public string Name{get;set;}=""; public bool IsDeleted{get;set;} public List<string> Keywords{get;set;}=new(); public HashSet<string> ModDirs{get;set;}=new(StringComparer.OrdinalIgnoreCase); }
[Serializable] public sealed class WardrobeV3State { public HashSet<string> WardrobeIncludedDirs{get;set;}=new(StringComparer.OrdinalIgnoreCase); public HashSet<string> HiddenModDirs{get;set;}=new(StringComparer.OrdinalIgnoreCase); public HashSet<string> ArchivedModDirs{get;set;}=new(StringComparer.OrdinalIgnoreCase); public HashSet<string> KnownPenumbraDirs{get;set;}=new(StringComparer.OrdinalIgnoreCase); public List<FavoriteSlotPiece> FavoriteSlotPieces{get;set;}=new(); public List<WardrobeV3Category> CustomCategories{get;set;}=new(); public List<WardrobeV3Subcategory> CustomSubcategories{get;set;}=new(); public Dictionary<string,string> SubcategoryOverrides{get;set;}=new(StringComparer.OrdinalIgnoreCase); public Dictionary<string,HashSet<string>> SlotVisibilityOverrides{get;set;}=new(StringComparer.OrdinalIgnoreCase); public Dictionary<string,Dictionary<string,List<string>>> ModSavedOptions{get;set;}=new(StringComparer.OrdinalIgnoreCase); public List<string> CustomSortOrder{get;set;}=new(); public bool SidebarOnRight{get;set;}=true; public bool PortraitMode{get;set;}=false; public List<WardrobeV3Bundle> Bundles{get;set;}=new(); public HashSet<string> HiddenBundleIds{get;set;}=new(StringComparer.OrdinalIgnoreCase); }

[Serializable] public sealed class WardrobeV3Bundle { public string Id{get;set;}=Guid.NewGuid().ToString("N"); public string Name{get;set;}=""; public List<string> ModDirs{get;set;}=new(); public bool HideOriginalCards{get;set;} }

[Serializable] public sealed class WardrobeV3Subcategory { public string Id{get;set;}=Guid.NewGuid().ToString("N"); public string ParentCategoryId{get;set;}=""; public string Name{get;set;}=""; public bool IsDeleted{get;set;} }

