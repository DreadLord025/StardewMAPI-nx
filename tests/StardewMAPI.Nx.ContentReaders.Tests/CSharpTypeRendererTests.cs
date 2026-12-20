using StardewMAPI.Nx.ContentReaders.Internal;
using Xunit;
using static StardewMAPI.Nx.ContentReaders.Tests.ReaderStringFixtures;

namespace StardewMAPI.Nx.ContentReaders.Tests;

public sealed class CSharpTypeRendererTests : IDisposable
{
    private readonly TypeCatalog _catalog;

    public CSharpTypeRendererTests()
    {
        var errors = new List<string>();
        _catalog = TypeCatalog.Load([TestWorkspace.ReferenceStubsAssemblyPath], errors);
        Assert.Empty(errors);
        Assert.NotNull(_catalog.Find("StardewValley.GameData.WeddingData"));
    }

    public void Dispose() => _catalog.Dispose();

    private string Render(string typeText)
    {
        Assert.True(ReaderTypeNameParser.TryParse(typeText, out ParsedTypeName? parsed, out string? parseError), $"Parse failed: {parseError}");
        Assert.True(CSharpTypeRenderer.TryRender(parsed!, _catalog, out string? rendered, out string? error), $"Render failed: {error}");
        return rendered!;
    }

    [Theory]
    [InlineData("System.Boolean", "bool")]
    [InlineData("System.Byte", "byte")]
    [InlineData("System.SByte", "sbyte")]
    [InlineData("System.Char", "char")]
    [InlineData("System.Decimal", "decimal")]
    [InlineData("System.Double", "double")]
    [InlineData("System.Single", "float")]
    [InlineData("System.Int32", "int")]
    [InlineData("System.UInt32", "uint")]
    [InlineData("System.Int64", "long")]
    [InlineData("System.UInt64", "ulong")]
    [InlineData("System.Int16", "short")]
    [InlineData("System.UInt16", "ushort")]
    [InlineData("System.Object", "object")]
    [InlineData("System.String", "string")]
    public void Render_BclKeywords(string fullName, string expected)
    {
        Assert.Equal(expected, Render(Type(fullName, MsCorlib)));
    }

    [Fact]
    public void Render_ArraysAndBclGenerics()
    {
        Assert.Equal("int[]", Render(Type("System.Int32[]", MsCorlib)));
        Assert.Equal("string[]", Render(Type("System.String[]", MsCorlib)));
        Assert.Equal("global::System.Collections.Generic.List<string>", Render(ListOfStringType));
        Assert.Equal(
            "global::System.Collections.Generic.Dictionary<int, global::System.Collections.Generic.List<string>>",
            Render(Generic("System.Collections.Generic.Dictionary`2", Int32Type, ListOfStringType) + ", " + MsCorlib));
    }

    [Fact]
    public void Render_NestedAndFrameworkTypes()
    {
        Assert.Equal("global::Microsoft.Xna.Framework.Point", Render(PointType));
        Assert.Equal("global::StardewValley.Season", Render(SeasonType));
        Assert.Equal("global::StardewValley.GameData.WeddingData", Render(WeddingDataType));
        Assert.Equal("global::StardewValley.GameData.QuantityModifier.ModificationType", Render(ModificationTypeEnum));
        Assert.Equal("global::StardewValley.GameData.NestedHolder.NestedData", Render(Type("StardewValley.GameData.NestedHolder+NestedData", GameData)));
    }

    [Fact]
    public void Render_MissingOrInternalOrArityMismatch_Fails()
    {
        Assert.True(ReaderTypeNameParser.TryParse(Type("StardewValley.GameData.MissingType", GameData), out ParsedTypeName? missing, out _));
        Assert.False(CSharpTypeRenderer.TryRender(missing!, _catalog, out string? rendered, out string? error));
        Assert.Null(rendered);
        Assert.Contains("was not found in the reference assemblies", error, StringComparison.Ordinal);

        Assert.True(ReaderTypeNameParser.TryParse("Fixture.InternalReader", out ParsedTypeName? internalType, out _));
        Assert.False(CSharpTypeRenderer.TryRender(internalType!, _catalog, out rendered, out error));
        Assert.Contains("not public", error, StringComparison.Ordinal);

        Assert.True(ReaderTypeNameParser.TryParse(Generic("System.Collections.Generic.List`1", StringType, StringType) + ", " + MsCorlib, out ParsedTypeName? badArity, out _));
        Assert.False(CSharpTypeRenderer.TryRender(badArity!, _catalog, out rendered, out error));
        Assert.Contains("expects 1 generic argument(s) but 2 were given", error, StringComparison.Ordinal);
    }
}
