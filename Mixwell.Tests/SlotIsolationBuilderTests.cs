using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Xunit;
using ModAtlas.Core.Models;
using ModAtlas.Services;

namespace Mixwell.Tests;

public sealed class SlotIsolationBuilderTests
{
    [Fact]
    public void ResolveHonorsSingleAndMultiOptionSnapshots()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mixwell-slot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "head.mdl"), "head");
            File.WriteAllText(Path.Combine(dir, "body.mdl"), "body");
            File.WriteAllText(Path.Combine(dir, "red.tex"), "red");
            File.WriteAllText(Path.Combine(dir, "blue.tex"), "blue");
            var meta = new
            {
                DefaultData = new { Files = new Dictionary<string, string> { ["chara/equipment/e0001/model/c0101e0001_met.mdl"] = "head.mdl" } },
                Groups = new object[]
                {
                    new { Name = "Body", Type = "Single", DefaultSettings = 0, Options = new object[]
                    {
                        new { Name = "BodyOption", Files = new Dictionary<string, string> { ["chara/equipment/e0001/model/c0101e0001_top.mdl"] = "body.mdl" } },
                        new { Name = "OtherBody", Files = new Dictionary<string, string> { ["chara/equipment/e0001/model/c0101e0001_top.mdl"] = "missing.mdl" } }
                    } },
                    new { Name = "Color", Type = "Multi", Options = new object[]
                    {
                        new { Name = "Red", Files = new Dictionary<string, string> { ["chara/equipment/e0001/texture/red.tex"] = "red.tex" } },
                        new { Name = "Blue", Files = new Dictionary<string, string> { ["chara/equipment/e0001/texture/blue.tex"] = "blue.tex" } }
                    } }
                }
            };
            File.WriteAllText(Path.Combine(dir, "meta.json"), JsonConvert.SerializeObject(meta));
            var resolved = new SlotIsolationBuilder().Resolve(dir, new Dictionary<string, List<string>>
            {
                ["Body"] = new() { "BodyOption" },
                ["Color"] = new() { "Blue" }
            });
            Assert.Contains(resolved.Keys, x => x.EndsWith("_met.mdl"));
            Assert.Contains(resolved.Keys, x => x.EndsWith("_top.mdl"));
            Assert.Contains(resolved.Keys, x => x.EndsWith("blue.tex"));
            Assert.DoesNotContain(resolved.Keys, x => x.EndsWith("red.tex"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
    [Fact]
    public void FeetKeepsShoModelOnly()
    {
        var all = new Dictionary<string, string>
        {
            ["chara/equipment/e0001/model/c0101e0001_met.mdl"] = "head",
            ["chara/equipment/e0001/model/c0101e0001_top.mdl"] = "body",
            ["chara/equipment/e0001/model/c0101e0001_dwn.mdl"] = "legs",
            ["chara/equipment/e0001/model/c0101e0001_sho.mdl"] = "feet",
        };
        var filtered = SlotIsolationBuilder.FilterSlotFiles(all, EquipSlot.Feet);
        Assert.Single(filtered);
        Assert.Contains(filtered.Keys, x => x.EndsWith("_sho.mdl"));
    }

    [Fact]
    public void BodySkinAndAnimationPathsAreExcluded()
    {
        var all = new Dictionary<string, string>
        {
            ["chara/human/c0201/obj/body/b0001/model.mdl"] = "body",
            ["chara/human/c0201/obj/face/f0001/model.mdl"] = "face",
            ["chara/human/c0201/obj/skeleton/base.sklb"] = "skeleton",
            ["chara/equipment/e0001/model/c0101e0001_top.mdl"] = "top",
        };
        var filtered = SlotIsolationBuilder.FilterSlotFiles(all, EquipSlot.Body);
        Assert.Single(filtered);
        Assert.Contains(filtered.Keys, x => x.EndsWith("_top.mdl"));
    }

    [Fact]
    public void KeepsMaterialsAndTextures()
    {
        var all = new Dictionary<string, string>
        {
            ["chara/equipment/e0001/model/c0101e0001_sho.mdl"] = "mdl",
            ["chara/equipment/e0001/material/v1.mtrl"] = "mtrl",
            ["chara/equipment/e0001/texture/v1.tex"] = "tex",
        };
        var filtered = SlotIsolationBuilder.FilterSlotFiles(all, EquipSlot.Feet);
        Assert.Equal(3, filtered.Count);
    }

    [Fact]
    public void IsolatedMountsRoundTrip()
    {
        var preset = new ModPreset { IsolatedSlotMounts = new List<IsolatedSlotMount> { new() { SlotKey = "Feet", ModDir = "Mod", OptionSnapshot = new() { ["Color"] = new() { "Red" } } } } };
        var copy = JsonConvert.DeserializeObject<ModPreset>(JsonConvert.SerializeObject(preset));
        Assert.Single(copy!.IsolatedSlotMounts!);
        Assert.Equal("Feet", copy.IsolatedSlotMounts![0].SlotKey);
        Assert.Equal("Red", copy.IsolatedSlotMounts[0].OptionSnapshot["Color"][0]);
    }

    [Fact]
    public void ResolveMatchesOptionGroupNamesCaseInsensitivelyAndIgnoresMalformedJson()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mixwell-slot-edge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "head.mdl"), "head");
            File.WriteAllText(Path.Combine(dir, "meta.json"), "{ malformed");
            File.WriteAllText(Path.Combine(dir, "group_1.json"), JsonConvert.SerializeObject(new
            {
                Name = "Body", Type = "Single", DefaultSettings = 0,
                Options = new[] { new { Name = "Blue", Files = new Dictionary<string, string> { ["chara/equipment/e0001/model/c0101e0001_met.mdl"] = "head.mdl" } } }
            }));
            var resolved = new SlotIsolationBuilder().Resolve(dir, new Dictionary<string, List<string>> { ["body"] = new() { "blue" } });
            Assert.Contains(resolved.Keys, x => x.EndsWith("_met.mdl", StringComparison.OrdinalIgnoreCase));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
