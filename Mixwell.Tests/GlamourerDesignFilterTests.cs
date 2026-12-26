using ModAtlas.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Mixwell.Tests;

public class GlamourerDesignFilterTests
{
    [Fact]
    public void FilterGlamourerDesignFields_HairOnlyDesign_PreservesCurrentEquipmentAndFace()
    {
        var design = JObject.Parse("""
        {
          "FileVersion": 3,
          "Identifier": "a909e91b-5296-4c72-9c82-f4b3afa65bf3",
          "Equipment": {
            "Body": { "ItemId": 8559, "Stain": 0 },
            "Legs": { "ItemId": 8560, "Stain": 0 },
            "MainHand": { "ItemId": 11428, "Stain": 0 }
          },
          "Customize": {
            "Race": { "Value": 8 },
            "Face": { "Value": 1 },
            "Hairstyle": { "Value": 154, "Apply": true }
          }
        }
        """);

        var current = JObject.Parse("""
        {
          "Equipment": {
            "Body": { "ItemId": 99901, "Stain": 5 },
            "Legs": { "ItemId": 99902, "Stain": 1 },
            "MainHand": { "ItemId": 77701, "Stain": 0 }
          },
          "Customize": {
            "Race": { "Value": 2 },
            "Face": { "Value": 4 },
            "Hairstyle": { "Value": 12 }
          }
        }
        """);

        Assert.True(GlamourerAdapter.IsGlamourerDesignJson(design));
        Assert.False(GlamourerAdapter.IsGlamourerDesignJson(current));

        GlamourerAdapter.FilterGlamourerDesignFields(design, current, includeWeapon: false);

        Assert.Equal(99901, design["Equipment"]!["Body"]!["ItemId"]!.Value<int>());
        Assert.Equal(99902, design["Equipment"]!["Legs"]!["ItemId"]!.Value<int>());
        Assert.Equal(77701, design["Equipment"]!["MainHand"]!["ItemId"]!.Value<int>());
        Assert.Equal(2, design["Customize"]!["Race"]!["Value"]!.Value<int>());
        Assert.Equal(4, design["Customize"]!["Face"]!["Value"]!.Value<int>());
        Assert.Equal(154, design["Customize"]!["Hairstyle"]!["Value"]!.Value<int>());
    }

    [Fact]
    public void FilterGlamourerDesignFields_PartialOutfitDesign_AppliesOnlyFlaggedSlots()
    {
        var design = JObject.Parse("""
        {
          "FileVersion": 3,
          "Identifier": "b909e91b-5296-4c72-9c82-f4b3afa65bf3",
          "Equipment": {
            "Body": { "ItemId": 12345, "Apply": true },
            "Legs": { "ItemId": 8560 },
            "MainHand": { "ItemId": 11428, "Apply": true }
          },
          "Customize": {
            "Hairstyle": { "Value": 154 }
          }
        }
        """);

        var current = JObject.Parse("""
        {
          "Equipment": {
            "Body": { "ItemId": 99901 },
            "Legs": { "ItemId": 99902 },
            "MainHand": { "ItemId": 77701 }
          },
          "Customize": {
            "Hairstyle": { "Value": 12 }
          }
        }
        """);

        GlamourerAdapter.FilterGlamourerDesignFields(design, current, includeWeapon: false);

        Assert.Equal(12345, design["Equipment"]!["Body"]!["ItemId"]!.Value<int>());
        Assert.Equal(99902, design["Equipment"]!["Legs"]!["ItemId"]!.Value<int>());
        Assert.Equal(77701, design["Equipment"]!["MainHand"]!["ItemId"]!.Value<int>());
        Assert.Equal(12, design["Customize"]!["Hairstyle"]!["Value"]!.Value<int>());
    }
}
