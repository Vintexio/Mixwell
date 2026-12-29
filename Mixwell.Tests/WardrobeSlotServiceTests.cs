using System.Collections.Generic;
using ModAtlas.Core.Models;
using ModAtlas.Services;
using Xunit;

namespace Mixwell.Tests;

public sealed class WardrobeSlotServiceTests
{
    [Fact]
    public void ComputeTemporaryPriorityCore_PreservesBasePriorityWhenNoConflicts()
    {
        var target = new ModEntry { DirectoryName = "ModA", Priority = 5 };
        var unrelated = new ModEntry { DirectoryName = "ModB", IsEnabled = true, Priority = 100 };

        int prio = WardrobeSlotService.ComputeTemporaryPriorityCore(target, new[] { target, unrelated });
        Assert.Equal(5, prio);
    }

    [Fact]
    public void ComputeTemporaryPriorityCore_ComputesMaxConflictPlusOneForEnabledAndTempConflicts()
    {
        var target = new ModEntry
        {
            DirectoryName = "ModA",
            Priority = 10,
            ConflictingModDirs = new List<string> { "ModB", "ModC", "ModDisabled" },
        };
        var conflictEnabled = new ModEntry { DirectoryName = "ModB", IsEnabled = true, Priority = 42 };
        var conflictTemp = new ModEntry { DirectoryName = "ModC", IsEnabled = false, Priority = 75 };
        var conflictDisabled = new ModEntry { DirectoryName = "ModDisabled", IsEnabled = false, Priority = 500 };

        int prio = WardrobeSlotService.ComputeTemporaryPriorityCore(
            target,
            new[] { target, conflictEnabled, conflictTemp, conflictDisabled },
            activeTempModDirs: new[] { "ModC" });

        Assert.Equal(76, prio);
    }

    [Fact]
    public void ComputeTemporaryPriorityCore_DetectsConflictBySharedVanillaItemId()
    {
        var target = new ModEntry
        {
            DirectoryName = "ModA",
            Priority = 0,
            VanillaItems = new List<VanillaItemRef> { new() { ItemId = 12345, Name = "Test Top" } },
        };
        var other = new ModEntry
        {
            DirectoryName = "ModOther",
            IsEnabled = true,
            Priority = 30,
            VanillaItems = new List<VanillaItemRef> { new() { ItemId = 12345, Name = "Test Top" } },
        };

        int prio = WardrobeSlotService.ComputeTemporaryPriorityCore(target, new[] { target, other });
        Assert.Equal(31, prio);
    }

    [Fact]
    public void IsModCompatibleWithBodyFamilyCore_ValidatesSameCrossAndMultiOptionCompatibility()
    {
        var biboMod = new ModEntry { DirectoryName = "BiboDress", BodyFamily = "Bibo" };
        var gen3Mod = new ModEntry { DirectoryName = "Gen3Dress", BodyFamily = "Gen3" };
        var universalMod = new ModEntry { DirectoryName = "UniDress", BodyFamily = "Universal" };
        var optionDualMod = new ModEntry
        {
            DirectoryName = "DualOptDress",
            BodyFamily = "Bibo",
            OptionGroups = new List<ModOptionGroup>
            {
                new() { GroupName = "Body Type", Options = new List<string> { "Bibo+", "TitanFirm" } }
            }
        };

        Assert.True(WardrobeSlotService.IsModCompatibleWithBodyFamilyCore(biboMod, "Bibo"));
        Assert.False(WardrobeSlotService.IsModCompatibleWithBodyFamilyCore(biboMod, "Gen3"));
        Assert.False(WardrobeSlotService.IsModCompatibleWithBodyFamilyCore(gen3Mod, "Bibo"));
        Assert.True(WardrobeSlotService.IsModCompatibleWithBodyFamilyCore(universalMod, "Bibo"));
        Assert.True(WardrobeSlotService.IsModCompatibleWithBodyFamilyCore(universalMod, "Gen3"));
        Assert.True(WardrobeSlotService.IsModCompatibleWithBodyFamilyCore(biboMod, "Unknown"));
        Assert.True(WardrobeSlotService.IsModCompatibleWithBodyFamilyCore(optionDualMod, "Gen3"));
    }

    [Fact]
    public void CrossBodyFamilyWarningTreatsAllBiboDerivativesAsOneFamily()
    {
        var rue = new ModEntry { BodyFamily = "Rue" };
        var tre = new ModEntry { BodyFamily = "TRE" };
        var bibo = new ModEntry { BodyFamily = "Bibo+" };
        var gen3 = new ModEntry { BodyFamily = "Gen3" };
        Assert.Null(WardrobeSlotService.GetCrossBodyFamilyWarning(rue, tre, null, WardrobeApplyScope.Body));
        Assert.Null(WardrobeSlotService.GetCrossBodyFamilyWarning(bibo, rue, null, WardrobeApplyScope.Legs));
        Assert.Null(WardrobeSlotService.GetCrossBodyFamilyWarning(bibo, gen3, null, WardrobeApplyScope.Head));
        Assert.NotNull(WardrobeSlotService.GetCrossBodyFamilyWarning(bibo, gen3, null, WardrobeApplyScope.Body));
        Assert.Null(WardrobeSlotService.GetCrossBodyFamilyWarning(new ModEntry { BodyFamily = "Unknown" }, gen3, null, WardrobeApplyScope.Body));
    }
}
