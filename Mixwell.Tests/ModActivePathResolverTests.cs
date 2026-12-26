using System.Collections.Generic;
using ModAtlas.Services;
using Xunit;

namespace Mixwell.Tests;

public sealed class ModActivePathResolverTests
{
    [Fact]
    public void FilterSignificantDiffuseVariants_DropsTinyPlaceholderTextures()
    {
        var variants = new HashSet<ushort> { 1, 2, 3 };
        var sizes = new Dictionary<ushort, long>
        {
            [1] = 2048,      // 2KB transparent placeholder
            [2] = 524288,    // 512KB real diffuse texture
            [3] = 4096,      // 4KB transparent placeholder
        };

        var filtered = ModActivePathResolver.FilterSignificantDiffuseVariants(variants, sizes);
        Assert.Single(filtered);
        Assert.Contains((ushort)2, filtered);
    }

    [Fact]
    public void FilterSignificantDiffuseVariants_KeepsAllSubstantialVariants()
    {
        var variants = new HashSet<ushort> { 1, 2 };
        var sizes = new Dictionary<ushort, long>
        {
            [1] = 262144,
            [2] = 524288,
        };

        var filtered = ModActivePathResolver.FilterSignificantDiffuseVariants(variants, sizes);
        Assert.Equal(2, filtered.Count);
        Assert.Contains((ushort)1, filtered);
        Assert.Contains((ushort)2, filtered);
    }

    [Fact]
    public void FilterSignificantDiffuseVariants_DoesNotDropWhenAllBelowThreshold()
    {
        var variants = new HashSet<ushort> { 1, 2 };
        var sizes = new Dictionary<ushort, long>
        {
            [1] = 2048,
            [2] = 8192,
        };

        var filtered = ModActivePathResolver.FilterSignificantDiffuseVariants(variants, sizes);
        Assert.Equal(2, filtered.Count);
    }
}
