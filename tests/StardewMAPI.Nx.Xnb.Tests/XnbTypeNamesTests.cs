using Xunit;

namespace StardewMAPI.Nx.Xnb.Tests;

public sealed class XnbTypeNamesTests
{
    [Fact]
    public void GetTypeName_StripsXnaAssemblyQualification()
    {
        Assert.Equal(
            "Microsoft.Xna.Framework.Content.Texture2DReader",
            XnbTypeNames.GetTypeName(SyntheticXnb.XnaTexture2DReader));
        Assert.Equal(
            "Microsoft.Xna.Framework.Content.SpriteFontReader",
            XnbTypeNames.GetTypeName(SyntheticXnb.XnaSpriteFontReader));
        Assert.Equal(
            "Microsoft.Xna.Framework.Content.StringReader",
            XnbTypeNames.GetTypeName(SyntheticXnb.XnaStringReader));
    }

    [Fact]
    public void GetTypeName_KeepsGenericArguments()
    {
        const string reader = "Microsoft.Xna.Framework.Content.ListReader`1[[System.String, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089]]";

        Assert.Equal("Microsoft.Xna.Framework.Content.ListReader`1[[System.String, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089]]", XnbTypeNames.GetTypeName(reader));
        Assert.Null(XnbTypeNames.GetAssemblyQualification(reader));
        Assert.Null(XnbTypeNames.GetAssemblyVersion(reader));
    }

    [Fact]
    public void GetTypeName_HandlesNestedGenericsWithCommas()
    {
        const string reader = "Microsoft.Xna.Framework.Content.DictionaryReader`2[[System.Int32, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089],[System.Collections.Generic.List`1[[System.String, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089]], mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089]]";

        string typeName = XnbTypeNames.GetTypeName(reader);

        Assert.StartsWith("Microsoft.Xna.Framework.Content.DictionaryReader`2[[", typeName, StringComparison.Ordinal);
        Assert.EndsWith("]]", typeName, StringComparison.Ordinal);
        Assert.Null(XnbTypeNames.GetAssemblyQualification(reader));
    }

    [Fact]
    public void GetTypeName_UnqualifiedName_IsReturnedAsIs()
    {
        Assert.Equal("Microsoft.Xna.Framework.Content.StringReader", XnbTypeNames.GetTypeName("Microsoft.Xna.Framework.Content.StringReader"));
        Assert.Equal("xTile.Pipeline.TideReader", XnbTypeNames.GetTypeName("xTile.Pipeline.TideReader, xTile"));
    }

    [Fact]
    public void GetAssemblyQualification_ReturnsSuffixAfterTopLevelComma()
    {
        Assert.Equal(
            "xTile",
            XnbTypeNames.GetAssemblyQualification("xTile.Pipeline.TideReader, xTile"));
        Assert.Equal(
            "MonoGame.Framework, Version=3.8.0.1641, Culture=neutral, PublicKeyToken=null",
            XnbTypeNames.GetAssemblyQualification(SyntheticXnb.MonoGame380EffectReader));
    }

    [Theory]
    [InlineData("Microsoft.Xna.Framework.Content.Texture2DReader, Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553", "4.0.0.0")]
    [InlineData("Microsoft.Xna.Framework.Content.EffectReader, MonoGame.Framework, Version=3.8.0.1641, Culture=neutral, PublicKeyToken=null", "3.8.0.1641")]
    [InlineData("xTile.Pipeline.TideReader, xTile", null)]
    [InlineData("Microsoft.Xna.Framework.Content.StringReader", null)]
    public void GetAssemblyVersion_ExtractsVersionToken(string reader, string? expected)
    {
        Assert.Equal(expected, XnbTypeNames.GetAssemblyVersion(reader));
    }
}

public sealed class MgfxProfileTests
{
    [Theory]
    [InlineData(0, "OpenGL")]
    [InlineData(1, "DirectX_11")]
    [InlineData(2, "DirectX_12")]
    [InlineData(80, "Vulkan")]
    [InlineData(7, "Unknown (7)")]
    public void GetName_MapsProfileIds(int profileId, string expected)
    {
        Assert.Equal(expected, MgfxProfile.GetName(profileId));
    }

    [Fact]
    public void GetName_UnknownId_Distinct()
    {
        Assert.Equal("Unknown (7)", MgfxProfile.GetName(7));
        Assert.NotEqual(MgfxProfile.GetName(0), MgfxProfile.GetName(80));
    }
}
