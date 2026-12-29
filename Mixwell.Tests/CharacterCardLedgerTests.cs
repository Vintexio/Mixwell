using System.Collections.Generic;
using ModAtlas.Core.Models;
using Xunit;

namespace Mixwell.Tests;

public sealed class CharacterCardLedgerTests
{
    [Fact]
    public void CharacterCardDefaultsToEmptyDiffLedger()
    {
        var card = new CharacterCard();
        Assert.Empty(card.DiffMods);
        Assert.Empty(card.LinkedGlamourerDesignId);
    }

    [Fact]
    public void CharacterCardModStateClonesSettingsShape()
    {
        var state = new CharacterCardModState { ModDir = "body/base", Settings = new Dictionary<string, List<string>> { ["Variant"] = new() { "A" } } };
        Assert.True(state.Enabled);
        Assert.Equal("A", state.Settings["Variant"][0]);
    }
}
