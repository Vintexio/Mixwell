using Xunit;using System.Collections.Generic;using ModAtlas.Services;
namespace Mixwell.Tests;
public sealed class PenumbraSortOrderReaderTests { [Fact] public void ParsesAndFiltersFolders(){var f=PenumbraSortOrderReader.Parse("{\"a\":\"Outfits\",\"b\":{\"Folder\":\"Body\"}}");Assert.Equal(new[]{"a"},PenumbraSortOrderReader.Filter(new[]{"a","b"},f,"Outfits"));Assert.Equal("Body",f["b"]);} [Fact] public void InvalidInputSafelyReturnsEmpty(){Assert.Empty(PenumbraSortOrderReader.Parse("bad"));} }
