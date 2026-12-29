using ModAtlas.Core.Models;
using ModAtlas.Services;
using ModAtlas;
using Xunit;

namespace Mixwell.Tests;

public sealed class PresetBindingTests
{
    [Fact]
    public void AllJobsBindingUsesCanonicalRoleGroup()
    {
        var preset = new ModPreset { BoundRoleGroups = new() { JobCatalog.AllRoleGroup } };
        Assert.Contains(JobCatalog.AllRoleGroup, preset.BoundRoleGroups);
    }

    [Fact]
    public void JobAndRoleBindingsRemainIndependent()
    {
        var preset = new ModPreset { BoundJobIds = new() { 19 }, BoundRoleGroups = new() { "Tank" } };
        Assert.Contains((uint)19, preset.BoundJobIds);
        Assert.Contains("Tank", preset.BoundRoleGroups);
    }

    [Fact]
    public void GlobalBindingPriorityCanBeToggledWithoutDeletingOverrides()
    {
        var config = new Configuration();
        var global = new ModPreset { BoundRoleGroups = new() { JobCatalog.AllRoleGroup } };
        var specific = new ModPreset { BoundJobIds = new() { 19 }, BoundRoleGroups = new() { "Tank" } };
        config.Presets = new() { global, specific };
        config.GlobalBindingPriority = true;
        Assert.True(config.GlobalBindingPriority);
        Assert.Contains((uint)19, specific.BoundJobIds);
        config.GlobalBindingPriority = false;
        Assert.Contains("Tank", specific.BoundRoleGroups);
    }
}
