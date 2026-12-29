using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using ModAtlas.Services;

namespace Mixwell.Tests;

public sealed class WardrobeV3ServiceTests
{
    private static WardrobeV3Service New(out string directory)
    {
        directory = Path.Combine(Path.GetTempPath(), "wv3-" + Guid.NewGuid().ToString("N"));
        return new WardrobeV3Service(directory);
    }

    [Fact]
    public void EmptyAndIncludedHiddenRestore()
    {
        var service = New(out var directory);
        try
        {
            Assert.Empty(service.State.WardrobeIncludedDirs);
            service.SetIncluded("a", true);
            service.SetHidden("a", true);
            Assert.Contains("a", service.State.HiddenModDirs);
            service.SetHidden("a", false);
            Assert.DoesNotContain("a", service.State.HiddenModDirs);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void DetectNewTracksKnown()
    {
        var service = New(out var directory);
        try { Assert.Equal(new[] { "a", "b" }, service.DetectNew(new[] { "a", "b" })); Assert.Empty(service.DetectNew(new[] { "a" })); }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void CategoriesAndPriority()
    {
        var service = New(out var directory);
        try
        {
            var a = service.AddCategory("A");
            var b = service.AddCategory("B");
            service.AddCategory("C");
            Assert.True(service.MoveCategory(b.Id, -1));
            Assert.True(service.RenameCategory(a.Id, "Renamed"));
            Assert.True(service.DeleteCategory(a.Id));
            Assert.True(service.RestoreCategory(a.Id));
            service.Mutate(state => state.CustomCategories.First(c => c.Id == b.Id).Keywords.Add("dress"));
            service.SetSubcategory("m", "Manual");
            Assert.Equal("Manual", service.ResolveSubcategory("m", "dress"));
            Assert.Equal("B", service.ResolveSubcategory("x", "dress"));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void StateRoundtripUndoAndBackups()
    {
        var service = New(out var directory);
        try
        {
            var category = service.AddCategory("Body");
            service.Mutate(state => state.CustomCategories.First(c => c.Id == category.Id).Keywords.Add("dress"));
            service.SetIncluded("inc", true);
            service.SetHidden("hid", true);
            Assert.Equal(new[] { "new" }, service.DetectNew(new[] { "new" }));
            service.SetSubcategory("mod", "Manual");
            service.SetSlotVisibility("mod", "Body", true);
            service.Mutate(state => { state.ModSavedOptions["mod"] = new() { ["group"] = new() { "opt" } }; state.CustomSortOrder.Add("mod"); state.SidebarOnRight = true; });
            var bundle = service.MergeBundle("Merged", new[] { "mod" }, true);
            Assert.True(bundle.HideOriginalCards);

            for (var i = 0; i < 25; i++) service.Mutate(state => state.CustomSortOrder.Add(i.ToString()));
            for (var i = 0; i < 20; i++) Assert.True(service.Undo());
            Assert.False(service.Undo());

            for (var i = 0; i < 5; i++) service.Save();
            Assert.True(File.Exists(Path.Combine(directory, "wardrobe_v3.json.bak")));
            Assert.True(File.Exists(Path.Combine(directory, "wardrobe_v3.json.bak2")));
            var loaded = new WardrobeV3Service(directory);
            Assert.Contains("inc", loaded.State.WardrobeIncludedDirs);
            Assert.Contains("hid", loaded.State.HiddenModDirs);
            Assert.Contains("new", loaded.State.KnownPenumbraDirs);
            Assert.Equal("Manual", loaded.State.SubcategoryOverrides["mod"]);
            Assert.Contains("Body", loaded.State.SlotVisibilityOverrides["mod"]);
            Assert.Equal("Merged", loaded.State.Bundles[0].Name);
            Assert.Equal(new[] { "opt" }, loaded.State.ModSavedOptions["mod"]["group"]);
            Assert.Contains("mod", loaded.State.CustomSortOrder);
            Assert.True(loaded.State.SidebarOnRight);
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void MergeBundlePreservesSavedModOrder()
    {
        var service = New(out var directory);
        try
        {
            var bundle = service.MergeBundle("Ordered", new[] { "first", "second", "third" }, false);
            Assert.Equal(new[] { "first", "second", "third" }, bundle.ModDirs);
            var loaded = new WardrobeV3Service(directory);
            Assert.Equal(bundle.ModDirs, loaded.State.Bundles[0].ModDirs);
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void CustomSortAndCategoryMoveAreAtomic()
    {
        var service = New(out var directory);
        try
        {
            var category = service.AddCategory("Favorites");
            service.Mutate(state => state.CustomSortOrder.AddRange(new[] { "a", "b", "c" }));
            Assert.True(service.MoveCustomSortOrder("c", 0));
            Assert.Equal(new[] { "c", "a", "b" }, service.State.CustomSortOrder);
            Assert.False(service.MoveCustomSortOrder("missing", 0));
            service.SetModInCustomCategory(category.Id, "c", true);
            Assert.Contains("c", service.State.CustomCategories[0].ModDirs);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void ReorderCustomSortOrderInitializesAndSupportsUndo()
    {
        var service = New(out var directory);
        try
        {
            Assert.False(service.ReorderCustomSortOrder("a", "a", new[] { "a", "b", "c" }));
            Assert.True(service.ReorderCustomSortOrder("c", "a", new[] { "a", "b", "c" }));
            Assert.Equal(new[] { "c", "a", "b" }, service.State.CustomSortOrder);
            Assert.True(service.Undo());
            Assert.Empty(service.State.CustomSortOrder);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void FavoriteSlotPieces_CrudDeduplicatesAndPersists()
    {
        var service = New(out var directory);
        try
        {
            var options = new Dictionary<string, System.Collections.Generic.List<string>> { ["Color"] = new() { "Red" } };
            var first = service.AddOrUpdateFavoritePiece("Body", "mods/dress", "Dress", options);
            var same = service.AddOrUpdateFavoritePiece("Body", "mods/dress", "Dress", options);
            Assert.Equal(first.Id, same.Id);
            Assert.Single(service.GetFavoritePiecesForSlot("body"));
            Assert.True(service.ToggleFavoritePiecePinned(first.Id));
            Assert.True(service.UpdateFavoritePieceCover(first.Id, "cover.png"));
            var loaded = new WardrobeV3Service(directory);
            Assert.True(loaded.State.FavoriteSlotPieces[0].Pinned);
            Assert.Equal("cover.png", loaded.State.FavoriteSlotPieces[0].CoverImagePath);
            Assert.True(loaded.RemoveFavoritePiece(first.Id));
            Assert.Empty(loaded.State.FavoriteSlotPieces);
        }
        finally { Directory.Delete(directory, true); }
    }
}




