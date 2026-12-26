using System;
using System.Collections.Generic;
using System.IO;
using ModAtlas;
using ModAtlas.Core.Models;
using ModAtlas.Services;
using Xunit;

namespace Mixwell.Tests;

public sealed class PreviewCacheServiceTests
{
    [Theory]
    [InlineData("套装", "full")]
    [InlineData("全身", "full")]
    [InlineData("上衣", "top")]
    [InlineData("body", "top")]
    [InlineData("武器", "wep")]
    [InlineData("发型", "hair")]
    [InlineData("饰品", "accessories")]
    [InlineData("", "full")]
    public void NormalizePreviewSlotTag_MapsAliasesConsistently(string raw, string expected)
    {
        Assert.Equal(expected, PreviewCacheService.NormalizePreviewSlotTag(raw));
    }

    [Fact]
    public void NormalizePath_CanonicalizesRelativeSegments()
    {
        var raw = @"C:\Temp\Mixwell\..\Mixwell\thumb.png ";
        var norm = PreviewCacheService.NormalizePath(raw);
        Assert.Equal(Path.GetFullPath(@"C:\Temp\Mixwell\thumb.png"), norm);
        Assert.Equal(string.Empty, PreviewCacheService.NormalizePath("   "));
    }

    [Theory]
    [InlineData("PrintScreen", true, 0x2C, "PrintScreen")]
    [InlineData("PrtSc", true, 0x2C, "PrintScreen")]
    [InlineData("F12", true, 0x7B, "F12")]
    [InlineData("f9", true, 0x78, "F9")]
    [InlineData("ScrollLock", true, 0x91, "ScrollLock")]
    [InlineData("Insert", true, 0x2D, "Insert")]
    [InlineData("无效键", false, 0x2C, "无效键")]
    public void TryResolveNativeScreenshotVk_ValidatesHotkeys(string key, bool expectedValid, byte expectedVk, string expectedNorm)
    {
        bool ok = PreviewCacheService.TryResolveNativeScreenshotVk(key, out byte vk, out string norm);
        Assert.Equal(expectedValid, ok);
        Assert.Equal(expectedVk, vk);
        Assert.Equal(expectedNorm, norm);
    }

    [Theory]
    [InlineData("Z", true, "Z")]
    [InlineData("x", true, "X")]
    [InlineData("5", true, "5")]
    [InlineData("tab", true, "Tab")]
    [InlineData("f8", true, "F8")]
    [InlineData("拔刀", false, "拔刀")]
    [InlineData("F13", false, "F13")]
    public void TryValidateDrawWeaponKey_ValidatesWeaponKeys(string key, bool expectedValid, string expectedNorm)
    {
        bool ok = GearsetSwitcherService.TryValidateDrawWeaponKey(key, out string norm, out _);
        Assert.Equal(expectedValid, ok);
        Assert.Equal(expectedNorm, norm);
    }

    [Fact]
    public void PreviewCacheService_MigratesMetaTagsToIndexJsonAndCleansOrphans()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "MixwellTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var thumbDir = Path.Combine(tempRoot, "thumbnails");
            Directory.CreateDirectory(thumbDir);

            var validFile = Path.Combine(thumbDir, "valid_cover.png");
            var orphanFile = Path.Combine(thumbDir, "orphan_cover.png");
            var presetCover = Path.Combine(thumbDir, "preset_cover.png");
            File.WriteAllBytes(validFile, new byte[256]);
            File.WriteAllBytes(orphanFile, new byte[512]);
            File.WriteAllBytes(presetCover, new byte[128]);

            var config = new Configuration();
            config.ModPreviewFiles["TestMod"] = new List<string> { validFile, Path.Combine(thumbDir, "missing.png") };
            config.PreviewMetaTags[validFile] = "source=capture;slot=top";
            config.PreviewMetaTags[orphanFile] = "source=capture;slot=full";
            config.Presets.Add(new ModPreset { Id = "p1", Name = "Preset1", CoverImagePath = presetCover });

            bool saved = false;
            using var cache = new PreviewCacheService(config, null!, null!, tempRoot, () => saved = true);

            // 1) Legacy PreviewMetaTags migrated into thumbnails/index.json and cleared from Mixwell.json
            Assert.True(saved);
            Assert.Empty(config.PreviewMetaTags);
            Assert.False(config.ShouldSerializePreviewMetaTags());
            Assert.True(File.Exists(Path.Combine(thumbDir, "index.json")));
            Assert.Equal("top", cache.GetPreviewSlotTag(validFile));

            // 2) CleanupOrphanThumbnails deletes orphan_cover.png, keeps valid_cover.png and preset_cover.png
            var (deleted, prunedMeta, freedBytes) = cache.CleanupOrphanThumbnails();
            Assert.Equal(1, deleted);
            Assert.True(prunedMeta >= 1);
            Assert.Equal(512, freedBytes);
            Assert.True(File.Exists(validFile));
            Assert.True(File.Exists(presetCover));
            Assert.False(File.Exists(orphanFile));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
