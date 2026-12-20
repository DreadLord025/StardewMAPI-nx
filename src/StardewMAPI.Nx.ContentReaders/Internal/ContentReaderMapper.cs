using StardewMAPI.Nx.Xnb;

namespace StardewMAPI.Nx.ContentReaders.Internal;

/// <summary>The result of mapping every distinct XNB reader string to a strategy and creation expression.</summary>
internal sealed record ContentReaderMapResult(
    IReadOnlyList<ContentReaderMapping> Mappings,
    IReadOnlySet<string> RequiredBakedReaders,
    IReadOnlyList<string> Warnings);

/// <summary>Maps exact XNB reader-table strings to <c>ContentTypeReader</c> creation expressions.</summary>
internal static class ContentReaderMapper
{
    private const string MonoGameContentPrefix = "Microsoft.Xna.Framework.Content.";
    private const string MonoGameFrameworkPrefix = "Microsoft.Xna.Framework.";

    private static readonly Dictionary<string, MonoGameGenericReader> GenericReaders = new(StringComparer.Ordinal)
    {
        ["Microsoft.Xna.Framework.Content.DictionaryReader`2"] = new("DictionaryReader", 2),
        ["Microsoft.Xna.Framework.Content.ListReader`1"] = new("ListReader", 1),
        ["Microsoft.Xna.Framework.Content.EnumReader`1"] = new("EnumReader", 1),
        ["Microsoft.Xna.Framework.Content.NullableReader`1"] = new("NullableReader", 1),
        ["Microsoft.Xna.Framework.Content.ArrayReader`1"] = new("ArrayReader", 1),
        ["Microsoft.Xna.Framework.Content.ReflectiveReader`1"] = new("ReflectiveReader", 1),
    };

    private static readonly Dictionary<string, BakedReader> BakedReaders = new(StringComparer.Ordinal)
    {
        ["Microsoft.Xna.Framework.Content.Texture2DReader"] = new("Texture2D"),
        ["Microsoft.Xna.Framework.Content.SpriteFontReader"] = new("SpriteFont"),
        ["Microsoft.Xna.Framework.Content.EffectReader"] = new("Effect"),
    };

    // Exact bare keys MonoGame 3.8.6.1 pre-registers in ContentTypeReaderManager's static constructor
    // (ContentTypeReaderManager.cs:37-114). EffectReader, ExternalReferenceReader, IndexBufferReader and
    // SpriteFontReader are only pre-registered with the assembly-qualified key, so they are not listed here.
    private static readonly HashSet<string> PreRegisteredBareReaderNames = new(StringComparer.Ordinal)
    {
        "AlphaTestEffectReader",
        "BasicEffectReader",
        "BooleanReader",
        "BoundingBoxReader",
        "BoundingFrustumReader",
        "BoundingSphereReader",
        "ByteReader",
        "CharReader",
        "ColorReader",
        "CurveReader",
        "DateTimeReader",
        "DecimalReader",
        "DoubleReader",
        "DualTextureEffectReader",
        "EffectMaterialReader",
        "EnvironmentMapEffectReader",
        "Int16Reader",
        "Int32Reader",
        "Int64Reader",
        "MatrixReader",
        "ModelReader",
        "PlaneReader",
        "PointReader",
        "QuaternionReader",
        "RayReader",
        "RectangleReader",
        "SByteReader",
        "SingleReader",
        "SkinnedEffectReader",
        "SongReader",
        "SoundEffectReader",
        "StringReader",
        "Texture2DReader",
        "Texture3DReader",
        "TextureCubeReader",
        "TextureReader",
        "TimeSpanReader",
        "UInt16Reader",
        "UInt32Reader",
        "UInt64Reader",
        "Vector2Reader",
        "Vector3Reader",
        "Vector4Reader",
        "VertexBufferReader",
        "VertexDeclarationReader",
        "VideoReader",
    };

    /// <summary>Maps every distinct reader string in <paramref name="readerStrings"/>.</summary>
    /// <param name="readerStrings">The reader-table strings collected from the content.</param>
    /// <param name="catalog">The reference type catalog used for validation.</param>
    /// <param name="generatedNamespace">The root namespace of the emitted assembly (the baked readers live in its <c>.Generated</c> child).</param>
    /// <returns>The sorted mappings, the baked reader helpers the source must contain, and warnings.</returns>
    public static ContentReaderMapResult Map(
        IEnumerable<string> readerStrings,
        TypeCatalog catalog,
        string generatedNamespace)
    {
        ArgumentNullException.ThrowIfNull(readerStrings);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrWhiteSpace(generatedNamespace);

        string[] distinct = readerStrings
            .Where(static reader => !string.IsNullOrWhiteSpace(reader))
            .Select(static reader => reader.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static reader => reader, StringComparer.Ordinal)
            .ToArray();

        var mappings = new List<ContentReaderMapping>(distinct.Length);
        var requiredBaked = new HashSet<string>(StringComparer.Ordinal);
        var warnings = new List<string>();
        foreach (string readerString in distinct)
        {
            ContentReaderMapping mapping = MapOne(readerString, catalog, generatedNamespace, requiredBaked);
            mappings.Add(mapping);
            if (mapping.Strategy == ContentReaderStrategy.Unmapped)
            {
                warnings.Add($"Unmapped XNB reader string (left to MonoGame's reflection fallback): {mapping.ReaderTypeName} - {mapping.Reason}");
            }
        }

        return new ContentReaderMapResult(mappings, requiredBaked, warnings);
    }

    private static ContentReaderMapping MapOne(
        string readerString,
        TypeCatalog catalog,
        string generatedNamespace,
        HashSet<string> requiredBaked)
    {
        if (!ReaderTypeNameParser.TryParse(readerString, out ParsedTypeName? parsed, out string? parseError))
        {
            return new ContentReaderMapping
            {
                ReaderString = readerString,
                ReaderTypeName = XnbTypeNames.GetTypeName(readerString),
                Strategy = ContentReaderStrategy.Unmapped,
                Reason = $"could not parse the reader type name: {parseError}",
            };
        }

        ParsedTypeName type = parsed!;
        string typeName = type.FullName;
        string readerTypeName = XnbTypeNames.GetTypeName(readerString);

        if (type.GenericArity != type.GenericArguments.Count)
        {
            return Unmapped(readerString, readerTypeName, $"declares {type.GenericArity} generic parameter(s) but provides {type.GenericArguments.Count} argument(s).");
        }

        if (type.ArrayRank > 0)
        {
            return Unmapped(readerString, readerTypeName, "reader types cannot be array types.");
        }

        if (type.AssemblySimpleName is null && type.GenericArguments.Count == 0 && IsPreRegisteredBareReaderName(typeName))
        {
            return new ContentReaderMapping
            {
                ReaderString = readerString,
                ReaderTypeName = readerTypeName,
                Strategy = ContentReaderStrategy.MonoGamePreRegistered,
            };
        }

        if (GenericReaders.TryGetValue(typeName, out MonoGameGenericReader? genericReader))
        {
            return MapGenericMonoGameReader(readerString, readerTypeName, typeName, type, genericReader, catalog);
        }

        if (BakedReaders.TryGetValue(typeName, out BakedReader? bakedReader))
        {
            if (type.GenericArguments.Count != 0)
            {
                return Unmapped(readerString, readerTypeName, "the baked MonoGame reader is not generic.");
            }

            requiredBaked.Add(bakedReader.HelperName);
            return new ContentReaderMapping
            {
                ReaderString = readerString,
                ReaderTypeName = readerTypeName,
                Strategy = ContentReaderStrategy.BakedMonoGameReader,
                CreationExpression = $"new global::{generatedNamespace}.Generated.Baked{bakedReader.HelperName}Reader()",
            };
        }

        if (typeName.StartsWith(MonoGameFrameworkPrefix, StringComparison.Ordinal) && typeName.EndsWith("Reader", StringComparison.Ordinal))
        {
            return Unmapped(readerString, readerTypeName, $"MonoGame built-in reader type '{typeName}' is internal in MonoGame 3.8.6.1 and has no baked replacement.");
        }

        return MapDirectReader(readerString, type, catalog);
    }

    private static ContentReaderMapping MapGenericMonoGameReader(
        string readerString,
        string readerTypeName,
        string typeName,
        ParsedTypeName type,
        MonoGameGenericReader reader,
        TypeCatalog catalog)
    {
        if (type.GenericArguments.Count != reader.Arity)
        {
            return Unmapped(readerString, readerTypeName, $"'{reader.Name}' expects {reader.Arity} generic argument(s) but {type.GenericArguments.Count} were given.");
        }

        var renderedArguments = new List<string>(reader.Arity);
        foreach (ParsedTypeName argument in type.GenericArguments)
        {
            if (!CSharpTypeRenderer.TryRender(argument, catalog, out string? argumentText, out string? argumentError))
            {
                return Unmapped(readerString, readerTypeName, $"generic argument could not be resolved: {argumentError}");
            }

            renderedArguments.Add(argumentText!);
        }

        string? validationError = ValidateGenericArgument(reader.Name, type.GenericArguments, catalog);
        if (validationError is not null)
        {
            return Unmapped(readerString, readerTypeName, validationError);
        }

        string argumentList = string.Join(", ", renderedArguments);
        return new ContentReaderMapping
        {
            ReaderString = readerString,
            ReaderTypeName = readerTypeName,
            Strategy = ContentReaderStrategy.MonoGameGenericReader,
            CreationExpression = $"new global::{MonoGameContentPrefix}{reader.Name}<{argumentList}>()",
            TypeArguments = renderedArguments,
        };
    }

    private static string? ValidateGenericArgument(string readerName, IReadOnlyList<ParsedTypeName> arguments, TypeCatalog catalog)
    {
        ParsedTypeName argument = arguments[0];
        switch (readerName)
        {
            case "EnumReader":
            {
                if (argument.ArrayRank > 0 || argument.GenericArguments.Count > 0)
                {
                    return $"EnumReader type argument '{argument.FullName}' is not an enum type.";
                }

                Mono.Cecil.TypeDefinition? definition = catalog.Find(argument.ToCecilFullName());
                if (definition is null)
                {
                    return $"EnumReader type argument '{argument.FullName}' was not found in the reference assemblies.";
                }

                if (!TypeCatalog.IsEnum(definition))
                {
                    return $"EnumReader type argument '{argument.FullName}' is not an enum type.";
                }

                return null;
            }

            case "NullableReader":
            {
                if (argument.ArrayRank > 0 || argument.GenericArguments.Count > 0)
                {
                    return $"NullableReader type argument '{argument.FullName}' is not a non-nullable value type.";
                }

                if (CSharpTypeRenderer.IsKeywordType(argument.FullName))
                {
                    return null;
                }

                Mono.Cecil.TypeDefinition? definition = catalog.Find(argument.ToCecilFullName());
                if (definition is null)
                {
                    return $"NullableReader type argument '{argument.FullName}' was not found in the reference assemblies.";
                }

                if (!definition.IsValueType)
                {
                    return $"NullableReader type argument '{argument.FullName}' is not a value type.";
                }

                return null;
            }

            case "ReflectiveReader":
            {
                if (argument.ArrayRank > 0 || argument.GenericArguments.Count > 0)
                {
                    return $"ReflectiveReader type argument '{argument.FullName}' is not a plain class type.";
                }

                Mono.Cecil.TypeDefinition? definition = catalog.Find(argument.ToCecilFullName());
                if (definition is null)
                {
                    return $"ReflectiveReader type argument '{argument.FullName}' was not found in the reference assemblies.";
                }

                if (definition.IsValueType)
                {
                    return $"ReflectiveReader type argument '{argument.FullName}' is a value type; ReflectiveReader requires a class.";
                }

                if (!TypeCatalog.HasAnyParameterlessInstanceConstructor(definition))
                {
                    return $"ReflectiveReader type argument '{argument.FullName}' has no parameterless constructor.";
                }

                return null;
            }

            default:
                return null;
        }
    }

    private static ContentReaderMapping MapDirectReader(string readerString, ParsedTypeName type, TypeCatalog catalog)
    {
        string typeName = type.FullName;
        string readerTypeName = XnbTypeNames.GetTypeName(readerString);
        Mono.Cecil.TypeDefinition? definition = catalog.Find(type.ToCecilFullName());
        if (definition is null)
        {
            return Unmapped(readerString, readerTypeName, $"reader type '{typeName}' was not found in the reference assemblies.");
        }

        if (!TypeCatalog.IsAccessible(definition))
        {
            return Unmapped(readerString, readerTypeName, $"reader type '{typeName}' is not public.");
        }

        if (definition.IsAbstract || definition.IsInterface)
        {
            return Unmapped(readerString, readerTypeName, $"reader type '{typeName}' is abstract.");
        }

        if (!TypeCatalog.DerivesFromContentTypeReader(definition))
        {
            return Unmapped(readerString, readerTypeName, $"type '{typeName}' does not derive from ContentTypeReader.");
        }

        if (!TypeCatalog.HasPublicParameterlessInstanceConstructor(definition))
        {
            return Unmapped(readerString, readerTypeName, $"reader type '{typeName}' has no public parameterless constructor.");
        }

        if (!CSharpTypeRenderer.TryRender(type, catalog, out string? renderedType, out string? renderError))
        {
            return Unmapped(readerString, readerTypeName, renderError ?? $"reader type '{typeName}' could not be rendered.");
        }

        return new ContentReaderMapping
        {
            ReaderString = readerString,
            ReaderTypeName = readerTypeName,
            Strategy = ContentReaderStrategy.DirectReader,
            CreationExpression = $"new {renderedType}()",
            TypeArguments = type.GenericArguments.Select(argument => CSharpTypeRenderer.ToCSharpName(argument.FullName)).ToArray(),
        };
    }

    private static bool IsPreRegisteredBareReaderName(string typeName) =>
        typeName.StartsWith(MonoGameContentPrefix, StringComparison.Ordinal)
        && PreRegisteredBareReaderNames.Contains(typeName[MonoGameContentPrefix.Length..]);

    private static ContentReaderMapping Unmapped(string readerString, string readerTypeName, string reason) => new()
    {
        ReaderString = readerString,
        ReaderTypeName = readerTypeName,
        Strategy = ContentReaderStrategy.Unmapped,
        Reason = reason,
    };

    private sealed record MonoGameGenericReader(string Name, int Arity);

    private sealed record BakedReader(string HelperName);
}
