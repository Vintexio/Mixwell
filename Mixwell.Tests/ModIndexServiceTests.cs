using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using ModAtlas.Core.Models;
using ModAtlas.Services;
using Xunit;

namespace Mixwell.Tests;

public sealed class ModIndexServiceTests
{
    [Fact]
    public void PreviewSourcePath_RejectsFalsePositivesAndRanksPreviewNames()
    {
        var root = Path.Combine(Path.GetTempPath(), "MixwellPreviewTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var preview = Path.Combine(root, "preview.png");
            var effect = Path.Combine(root, "效果图", "01.jpg");
            var showcase = Path.Combine(root, "ColorA", "showcase.webp");
            Assert.True(ModIndexService.IsLikelyPreviewSourcePath(preview, root));
            Assert.True(ModIndexService.IsLikelyPreviewSourcePath(effect, root));
            Assert.True(ModIndexService.IsLikelyPreviewSourcePath(showcase, root));
            Assert.True(ModIndexService.ScorePreviewSourcePath(preview, root) > ModIndexService.ScorePreviewSourcePath(Path.Combine(root, "ColorA", "generic.jpg"), root));
            Assert.True(ModIndexService.ScorePreviewSourcePath(effect, root) > ModIndexService.ScorePreviewSourcePath(Path.Combine(root, "ColorA", "generic.jpg"), root));
            Assert.True(ModIndexService.ScorePreviewSourcePath(showcase, root) > ModIndexService.ScorePreviewSourcePath(Path.Combine(root, "ColorA", "generic.jpg"), root));
            Assert.False(ModIndexService.IsLikelyPreviewSourcePath(Path.Combine(root, "textures", "body_n.png"), root));
            Assert.False(ModIndexService.IsLikelyPreviewSourcePath(Path.Combine(root, "chara", "equipment", "top_m.png"), root));
            Assert.False(ModIndexService.IsLikelyPreviewSourcePath(Path.Combine(root, "tos.png"), root));
            Assert.False(ModIndexService.IsLikelyPreviewSourcePath(Path.Combine(root, "logo.png"), root));
            Assert.False(ModIndexService.IsLikelyPreviewSourcePath(Path.Combine(root, "uv_map.png"), root));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Theory]
    [InlineData("Bibo+ Dress", "Bibo", "Bibo+")]
    [InlineData("YAB Gothic Top", "Bibo", "YAB")]
    [InlineData("RueL Velvet Skirt", "Bibo", "Rue")]
    [InlineData("Uranus Swimsuit", "Bibo", "Uranus")]
    [InlineData("NeoLithe Bodysuit", "Bibo", "NeoLithe")]
    [InlineData("TitanFirm Armor", "Gen3", "TitanFirm")]
    [InlineData("Gen3 Casual Outfit", "Gen3", "Gen3")]
    [InlineData("TBSE Streetwear", "TBSE", "TBSE")]
    [InlineData("TRE Classic Gown", "TRE", "TRE")]
    public void TryDetectBodyInfo_RecognizesKnownBodyKeywords(string input, string expectedFamily, string expectedSubType)
    {
        bool matched = ModIndexService.TryDetectBodyInfo(input, out string family, out string subType);
        Assert.True(matched);
        Assert.Equal(expectedFamily, family);
        Assert.Equal(expectedSubType, subType);
    }

    [Theory]
    [InlineData("Everyday Casual Shirt")]
    [InlineData("True Knight Cape")]
    [InlineData("Cherry Tree Kimono")]
    [InlineData("Yours Forever Dress")]
    public void TryDetectBodyInfo_DoesNotFalseMatchBoundarySensitiveWords(string input)
    {
        bool matched = ModIndexService.TryDetectBodyInfo(input, out string family, out _);
        Assert.False(matched);
        Assert.Equal("Unknown", family);
    }

    [Fact]
    public void ClassifyBodyInfo_DetectsMultiFamilyAsUniversal()
    {
        var mod = new ModEntry
        {
            DirectoryName = "MultiBody_Outfit",
            DisplayName = "Multi Body Dress",
            OptionGroups = new List<ModOptionGroup>
            {
                new() { GroupName = "Body", Options = new List<string> { "Bibo+", "Gen3" } }
            }
        };

        ModIndexService.ClassifyBodyInfo(mod);
        Assert.Equal("Universal", mod.BodyFamily);
    }

    [Theory]
    [InlineData(@"D:\mods\MyMod\images\showcase.png", "MyMod", true)]
    [InlineData(@"D:\mods\MyMod\preview_01.jpg", "MyMod", true)]
    [InlineData(@"D:\mods\MyMod\封面.webp", "MyMod", true)]
    [InlineData(@"D:\mods\MyMod\images\body_n.png", "MyMod", false)]
    [InlineData(@"D:\mods\MyMod\images\dress_norm.png", "MyMod", false)]
    [InlineData(@"D:\mods\MyMod\images\cloth_mask.png", "MyMod", false)]
    [InlineData(@"D:\mods\MyMod\images\bibo_skin.png", "MyMod", false)]
    [InlineData(@"D:\mods\MyMod\images\c0201e0001_top.png", "MyMod", false)]
    [InlineData(@"D:\mods\MyMod\random_texture.png", "MyMod", false)]
    public void IsLikelyPreviewSourcePath_FiltersTexturesAndAcceptsRealPreviews(string path, string modDir, bool expected)
    {
        Assert.Equal(expected, ModIndexService.IsLikelyPreviewSourcePath(path, modDir));
    }

    [Fact]
    public void PreviewSourcePath_DoesNotRejectPhotoWordsContainingBlacklistTokens()
    {
        var root = Path.Combine(Path.GetTempPath(), "mixwell-preview-edge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Assert.True(ModIndexService.IsLikelyPreviewSourcePath(Path.Combine(root, "photos_01.png"), root));
            Assert.True(ModIndexService.IsLikelyPreviewSourcePath(Path.Combine(root, "luv_preview.png"), root));
            Assert.Equal(int.MinValue, ModIndexService.ScorePreviewSourcePath(null, root));
            Assert.Equal(int.MinValue, ModIndexService.ScorePreviewSourcePath(Path.Combine(root, "preview.png"), Path.Combine(root, "missing")));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
    [Fact]
    public void ParseSingleModTopLevelOnly_PreservesAllCoreModelAndMaterialPaths()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mixwell-path-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var files = new JObject();
            for (var i = 0; i < 200; i++)
            {
                files[$"chara/human/c0101/obj/body/b{i:D4}.mdl"] = "";
                files[$"chara/human/c0101/obj/body/m{i:D4}.mtrl"] = "";
                files[$"chara/human/c0101/obj/body/t{i:D4}.tex"] = "";
            }
            File.WriteAllText(Path.Combine(dir, "meta.json"), new JObject { ["Name"] = "Test", ["DefaultData"] = new JObject { ["Files"] = files } }.ToString());
            var method = typeof(ModIndexService).GetMethod("ParseSingleModTopLevelOnly", BindingFlags.NonPublic | BindingFlags.Static)!;
            var entry = (ModEntry)method.Invoke(null, new object[] { dir, "Test", Directory.GetLastWriteTimeUtc(dir) })!;
            Assert.Equal(400, entry.ReplacedGamePaths.Count(p => p.EndsWith(".mdl") || p.EndsWith(".mtrl")));
            Assert.Equal(400, entry.ReplacedGamePaths.Count);
        }
        finally { Directory.Delete(dir, true); }
    }

}



