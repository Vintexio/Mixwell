using System.Collections.Generic;
using Newtonsoft.Json;
using Xunit;
using ModAtlas.Core.Models;
using ModAtlas.Services;

namespace Mixwell.Tests;

public sealed class SlotIsolationBuilderTests
{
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
}
