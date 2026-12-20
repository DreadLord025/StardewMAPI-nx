using StardewMAPI.Nx.ContentReaders.Internal;
using Xunit;
using static StardewMAPI.Nx.ContentReaders.Tests.ReaderStringFixtures;

namespace StardewMAPI.Nx.ContentReaders.Tests;

public sealed class ReaderTypeNameParserTests
{
    private static ParsedTypeName Parse(string text)
    {
        Assert.True(ReaderTypeNameParser.TryParse(text, out ParsedTypeName? parsed, out string? error), $"Parse failed: {error}");
        return parsed!;
    }

    [Fact]
    public void Parse_UnqualifiedNonGenericReader()
    {
        ParsedTypeName parsed = Parse(StringReaderKey);

        Assert.Equal("Microsoft.Xna.Framework.Content.StringReader", parsed.FullName);
        Assert.Null(parsed.AssemblySimpleName);
        Assert.Empty(parsed.GenericArguments);
        Assert.Equal(0, parsed.ArrayRank);
        Assert.Equal(0, parsed.GenericArity);
    }

    [Fact]
    public void Parse_AssemblyQualifiedReader_KeepsSimpleAssemblyName()
    {
        ParsedTypeName parsed = Parse(Texture2DReader);
        Assert.Equal("Microsoft.Xna.Framework.Content.Texture2DReader", parsed.FullName);
        Assert.Equal("Microsoft.Xna.Framework.Graphics", parsed.AssemblySimpleName);
        Assert.Empty(parsed.GenericArguments);

        ParsedTypeName monoGame = Parse(EffectReaderMonoGame);
        Assert.Equal("Microsoft.Xna.Framework.Content.EffectReader", monoGame.FullName);
        Assert.Equal("MonoGame.Framework", monoGame.AssemblySimpleName);
    }

    [Fact]
    public void Parse_ClosedGenericReader_WithTwoArguments()
    {
        ParsedTypeName parsed = Parse(DictionaryStringString);

        Assert.Equal("Microsoft.Xna.Framework.Content.DictionaryReader`2", parsed.FullName);
        Assert.Null(parsed.AssemblySimpleName);
        Assert.Equal(2, parsed.GenericArity);
        Assert.Equal(2, parsed.GenericArguments.Count);
        Assert.Equal("System.String", parsed.GenericArguments[0].FullName);
        Assert.Equal("mscorlib", parsed.GenericArguments[0].AssemblySimpleName);
        Assert.Equal("System.String", parsed.GenericArguments[1].FullName);
        Assert.Equal("mscorlib", parsed.GenericArguments[1].AssemblySimpleName);
    }

    [Fact]
    public void Parse_NestedGenericArgument_AndAssemblyQualifiedOuterArgument()
    {
        ParsedTypeName parsed = Parse(DictionaryIntList);

        Assert.Equal("Microsoft.Xna.Framework.Content.DictionaryReader`2", parsed.FullName);
        ParsedTypeName key = parsed.GenericArguments[0];
        ParsedTypeName value = parsed.GenericArguments[1];
        Assert.Equal("System.Int32", key.FullName);
        Assert.Equal("mscorlib", key.AssemblySimpleName);
        Assert.Equal("System.Collections.Generic.List`1", value.FullName);
        Assert.Equal("mscorlib", value.AssemblySimpleName);
        ParsedTypeName element = Assert.Single(value.GenericArguments);
        Assert.Equal("System.String", element.FullName);
        Assert.Equal("mscorlib", element.AssemblySimpleName);
    }

    [Fact]
    public void Parse_ArrayTypeArgument()
    {
        ParsedTypeName parsed = Parse(ListIntArray);

        ParsedTypeName element = Assert.Single(parsed.GenericArguments);
        Assert.Equal("System.Int32", element.FullName);
        Assert.Equal(1, element.ArrayRank);
        Assert.Equal("System.Int32", element.WithoutArray().FullName);
        Assert.Equal(0, element.WithoutArray().ArrayRank);
    }

    [Fact]
    public void Parse_MultiDimensionalArrayTypeArgument()
    {
        ParsedTypeName parsed = Parse(ArrayReader(Type("System.Int32[,]", MsCorlib)));

        ParsedTypeName element = Assert.Single(parsed.GenericArguments);
        Assert.Equal("System.Int32", element.FullName);
        Assert.Equal(2, element.ArrayRank);
    }

    [Fact]
    public void Parse_NestedTypeName_KeepsPlusMarker()
    {
        ParsedTypeName parsed = Parse(EnumNested);

        ParsedTypeName argument = Assert.Single(parsed.GenericArguments);
        Assert.Equal("StardewValley.GameData.QuantityModifier+ModificationType", argument.FullName);
        Assert.Equal("StardewValley.GameData.QuantityModifier/ModificationType", argument.ToCecilFullName());
        Assert.Equal("StardewValley.GameData", argument.AssemblySimpleName);
    }

    [Fact]
    public void Parse_GameDataReflectiveReader()
    {
        ParsedTypeName parsed = Parse(ReflectiveWedding);

        Assert.Equal("Microsoft.Xna.Framework.Content.ReflectiveReader`1", parsed.FullName);
        ParsedTypeName argument = Assert.Single(parsed.GenericArguments);
        Assert.Equal("StardewValley.GameData.WeddingData", argument.FullName);
        Assert.Equal("StardewValley.GameData", argument.AssemblySimpleName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Microsoft.Xna.Framework.Content.DictionaryReader`2[System.String]")]
    [InlineData("Microsoft.Xna.Framework.Content.DictionaryReader`2[[System.String, mscorlib]")]
    [InlineData("Microsoft.Xna.Framework.Content.DictionaryReader`2[[System.String, mscorlib]] trailing")]
    [InlineData("Microsoft.Xna.Framework.Content.ListReader`1[[System.Int32,, mscorlib]]")]
    public void TryParse_MalformedInput_FailsWithReason(string text)
    {
        Assert.False(ReaderTypeNameParser.TryParse(text, out ParsedTypeName? parsed, out string? error));
        Assert.Null(parsed);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
