using Xunit; using ModAtlas.Services; using System.Collections.Generic; using System.Linq;
namespace Mixwell.Tests;
public sealed class WardrobeSafetyPolicyTests {
 [Fact] public void LayersKeepCharacterAndClothing(){var card=new CharacterCardLayer("Alice@S",new[]{"card"},"snap");Assert.Equal(500,card.Priority);var r=WardrobeSafetyPolicy.AddOrSwitchClothing(new[]{"old"},"new");Assert.Contains("old",r.ActiveLayers);Assert.Equal(601,r.AssignedPriority);}
 [Fact] public void ConflictsAreExplicit(){var c=WardrobeSafetyPolicy.FindConflicts(new[]{("a",12UL,"body")},new[]{("b",12UL,"body")});Assert.Single(c);Assert.Equal("a",c[0].ExistingMod);}
 [Fact] public void SnapshotIsolatedAndProtected(){var keys=new HashSet<string>{"A@S"};Assert.False(WardrobeSafetyPolicy.CheckRestore("B@S","x","x","s",keys).Allowed);Assert.False(WardrobeSafetyPolicy.CheckRestore("A@S","x","y","s",keys).Allowed);Assert.True(WardrobeSafetyPolicy.CheckRestore("A@S","x","x","s",keys).Allowed);}
 [Fact] public void ResourceRaceGenderAndHairGates(){Assert.False(WardrobeSafetyPolicy.CanWear(true,"Au Ra","Female",false,true,false).Allowed);Assert.False(WardrobeSafetyPolicy.CanWear(true,"Au Ra","Female",true,false,false,isHair:true).Allowed);Assert.True(WardrobeSafetyPolicy.CanWear(true,"Au Ra","Female",true,false,false,isHair:false).Allowed);Assert.False(WardrobeSafetyPolicy.CanWear(true,"","Female",true,true,false).Allowed);Assert.True(WardrobeSafetyPolicy.CanWear(true,"Au Ra","Female",true,true,true).Allowed);}
}

