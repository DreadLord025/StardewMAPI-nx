namespace StardewMAPI.Nx.ContentReaders.Tests;

/// <summary>Builders for assembly-qualified reader strings in the same shape as XNA/MonoGame XNB reader tables.</summary>
internal static class ReaderStringFixtures
{
    public const string MsCorlib = "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
    public const string XnaGraphics = "Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553";
    public const string XnaFramework = "Microsoft.Xna.Framework, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553";
    public const string GameData = "StardewValley.GameData, Version=1.6.15.24356, Culture=neutral, PublicKeyToken=null";

    public const string StringReaderKey = "Microsoft.Xna.Framework.Content.StringReader";
    public const string Int32Reader = "Microsoft.Xna.Framework.Content.Int32Reader";
    public const string Texture2DReader = "Microsoft.Xna.Framework.Content.Texture2DReader, " + XnaGraphics;
    public const string SpriteFontReader = "Microsoft.Xna.Framework.Content.SpriteFontReader, " + XnaGraphics;
    public const string EffectReaderXna = "Microsoft.Xna.Framework.Content.EffectReader, " + XnaGraphics;
    public const string EffectReaderMonoGame = "Microsoft.Xna.Framework.Content.EffectReader, MonoGame.Framework, Version=3.8.0.1641, Culture=neutral, PublicKeyToken=null";
    public const string SoundEffectReader = "Microsoft.Xna.Framework.Content.SoundEffectReader, " + XnaGraphics;
    public const string TideReader = "xTile.Pipeline.TideReader, xTile";
    public const string BmFontReader = "BmFont.XmlSourceReader, BmFont, Version=2012.1.7.0, Culture=neutral, PublicKeyToken=null";

    public static string Type(string fullName, string assembly) => fullName + ", " + assembly;

    public static string Generic(string definition, params string[] arguments) =>
        definition + "[" + string.Join(",", arguments.Select(static argument => "[" + argument + "]")) + "]";

    public static string DictionaryReader(string keyType, string valueType) =>
        Generic("Microsoft.Xna.Framework.Content.DictionaryReader`2", keyType, valueType);

    public static string ListReader(string elementType) =>
        Generic("Microsoft.Xna.Framework.Content.ListReader`1", elementType);

    public static string EnumReader(string enumType) =>
        Generic("Microsoft.Xna.Framework.Content.EnumReader`1", enumType);

    public static string NullableReader(string valueType) =>
        Generic("Microsoft.Xna.Framework.Content.NullableReader`1", valueType);

    public static string ArrayReader(string elementType) =>
        Generic("Microsoft.Xna.Framework.Content.ArrayReader`1", elementType);

    public static string ReflectiveReader(string typeName) =>
        Generic("Microsoft.Xna.Framework.Content.ReflectiveReader`1", typeName);

    public static string StringType => Type("System.String", MsCorlib);
    public static string Int32Type => Type("System.Int32", MsCorlib);
    public static string Int32ArrayType => Type("System.Int32[]", MsCorlib);
    public static string ListOfStringType => Generic("System.Collections.Generic.List`1", StringType) + ", " + MsCorlib;
    public static string PointType => Type("Microsoft.Xna.Framework.Point", XnaFramework);
    public static string SeasonType => Type("StardewValley.Season", GameData);
    public static string WeddingDataType => Type("StardewValley.GameData.WeddingData", GameData);
    public static string ModificationTypeEnum => Type("StardewValley.GameData.QuantityModifier+ModificationType", GameData);

    public static readonly string DictionaryStringString = DictionaryReader(StringType, StringType);
    public static readonly string DictionaryIntList = DictionaryReader(Int32Type, ListOfStringType);
    public static readonly string ListIntArray = ListReader(Int32ArrayType);
    public static readonly string ListSeason = ListReader(SeasonType);
    public static readonly string EnumSeason = EnumReader(SeasonType);
    public static readonly string EnumNested = EnumReader(ModificationTypeEnum);
    public static readonly string NullableInt = NullableReader(Int32Type);
    public static readonly string NullableSeason = NullableReader(SeasonType);
    public static readonly string NullablePoint = NullableReader(PointType);
    public static readonly string ArrayInt = ArrayReader(Int32Type);
    public static readonly string ReflectiveWedding = ReflectiveReader(WeddingDataType);

    /// <summary>All bare non-generic MonoGame reader names pre-registered by ContentTypeReaderManager's static constructor.</summary>
    public static readonly string[] MonoGamePreRegisteredBareReaderStrings =
    [
        "Microsoft.Xna.Framework.Content.AlphaTestEffectReader",
        "Microsoft.Xna.Framework.Content.BasicEffectReader",
        "Microsoft.Xna.Framework.Content.BooleanReader",
        "Microsoft.Xna.Framework.Content.BoundingBoxReader",
        "Microsoft.Xna.Framework.Content.BoundingFrustumReader",
        "Microsoft.Xna.Framework.Content.BoundingSphereReader",
        "Microsoft.Xna.Framework.Content.ByteReader",
        "Microsoft.Xna.Framework.Content.CharReader",
        "Microsoft.Xna.Framework.Content.ColorReader",
        "Microsoft.Xna.Framework.Content.CurveReader",
        "Microsoft.Xna.Framework.Content.DateTimeReader",
        "Microsoft.Xna.Framework.Content.DecimalReader",
        "Microsoft.Xna.Framework.Content.DoubleReader",
        "Microsoft.Xna.Framework.Content.DualTextureEffectReader",
        "Microsoft.Xna.Framework.Content.EffectMaterialReader",
        "Microsoft.Xna.Framework.Content.EnvironmentMapEffectReader",
        "Microsoft.Xna.Framework.Content.Int16Reader",
        "Microsoft.Xna.Framework.Content.Int32Reader",
        "Microsoft.Xna.Framework.Content.Int64Reader",
        "Microsoft.Xna.Framework.Content.MatrixReader",
        "Microsoft.Xna.Framework.Content.ModelReader",
        "Microsoft.Xna.Framework.Content.PlaneReader",
        "Microsoft.Xna.Framework.Content.PointReader",
        "Microsoft.Xna.Framework.Content.QuaternionReader",
        "Microsoft.Xna.Framework.Content.RayReader",
        "Microsoft.Xna.Framework.Content.RectangleReader",
        "Microsoft.Xna.Framework.Content.SByteReader",
        "Microsoft.Xna.Framework.Content.SingleReader",
        "Microsoft.Xna.Framework.Content.SkinnedEffectReader",
        "Microsoft.Xna.Framework.Content.SongReader",
        "Microsoft.Xna.Framework.Content.SoundEffectReader",
        "Microsoft.Xna.Framework.Content.StringReader",
        "Microsoft.Xna.Framework.Content.Texture2DReader",
        "Microsoft.Xna.Framework.Content.Texture3DReader",
        "Microsoft.Xna.Framework.Content.TextureCubeReader",
        "Microsoft.Xna.Framework.Content.TextureReader",
        "Microsoft.Xna.Framework.Content.TimeSpanReader",
        "Microsoft.Xna.Framework.Content.UInt16Reader",
        "Microsoft.Xna.Framework.Content.UInt32Reader",
        "Microsoft.Xna.Framework.Content.UInt64Reader",
        "Microsoft.Xna.Framework.Content.Vector2Reader",
        "Microsoft.Xna.Framework.Content.Vector3Reader",
        "Microsoft.Xna.Framework.Content.Vector4Reader",
        "Microsoft.Xna.Framework.Content.VertexBufferReader",
        "Microsoft.Xna.Framework.Content.VertexDeclarationReader",
        "Microsoft.Xna.Framework.Content.VideoReader",
    ];
}
