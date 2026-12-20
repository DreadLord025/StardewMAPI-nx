using System.Text;

namespace StardewMAPI.Nx.ContentReaders.Internal;

/// <summary>Renders parsed .NET type names (from XNB reader strings) as fully qualified C# type expressions.</summary>
internal static class CSharpTypeRenderer
{
    private static readonly Dictionary<string, string> KeywordTypes = new(StringComparer.Ordinal)
    {
        ["System.Boolean"] = "bool",
        ["System.Byte"] = "byte",
        ["System.SByte"] = "sbyte",
        ["System.Char"] = "char",
        ["System.Decimal"] = "decimal",
        ["System.Double"] = "double",
        ["System.Single"] = "float",
        ["System.Int32"] = "int",
        ["System.UInt32"] = "uint",
        ["System.Int64"] = "long",
        ["System.UInt64"] = "ulong",
        ["System.Int16"] = "short",
        ["System.UInt16"] = "ushort",
        ["System.Object"] = "object",
        ["System.String"] = "string",
    };

    private static readonly Dictionary<string, BclGenericType> BclGenericTypes = new(StringComparer.Ordinal)
    {
        ["System.Collections.Generic.List`1"] = new("global::System.Collections.Generic.List", 1),
        ["System.Collections.Generic.Dictionary`2"] = new("global::System.Collections.Generic.Dictionary", 2),
        ["System.Collections.Generic.KeyValuePair`2"] = new("global::System.Collections.Generic.KeyValuePair", 2),
        ["System.Nullable`1"] = new("global::System.Nullable", 1),
    };

    /// <summary>Returns <see langword="true"/> when <paramref name="fullName"/> is one of the BCL keyword types (<c>int</c>, <c>string</c>, ...).</summary>
    public static bool IsKeywordType(string fullName) => KeywordTypes.ContainsKey(fullName);

    /// <summary>Renders <paramref name="type"/> as a C# type expression, validating referenced types against <paramref name="catalog"/>.</summary>
    /// <param name="type">The parsed type name.</param>
    /// <param name="catalog">The reference type catalog used for non-BCL types.</param>
    /// <param name="rendered">The rendered C# type expression on success; otherwise <see langword="null"/>.</param>
    /// <param name="error">The reason rendering failed on failure; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the type was rendered.</returns>
    public static bool TryRender(ParsedTypeName type, TypeCatalog catalog, out string? rendered, out string? error)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(catalog);
        if (!TryRenderCore(type.WithoutArray(), catalog, out string? baseName, out error))
        {
            rendered = null;
            return false;
        }

        if (type.ArrayRank > 0)
        {
            var builder = new StringBuilder(baseName);
            builder.Append('[').Append(',', type.ArrayRank - 1).Append(']');
            rendered = builder.ToString();
            return true;
        }

        rendered = baseName;
        return true;
    }

    /// <summary>Removes backtick arity markers from every segment of a metadata type name and converts <c>+</c> nesting to <c>.</c>.</summary>
    /// <param name="fullName">The metadata type name (for example <c>Ns.Outer+Inner`1</c>).</param>
    /// <returns>The C#-style name (for example <c>Ns.Outer.Inner</c>).</returns>
    public static string ToCSharpName(string fullName)
    {
        ArgumentNullException.ThrowIfNull(fullName);
        var builder = new StringBuilder(fullName.Length);
        for (int i = 0; i < fullName.Length; i++)
        {
            char c = fullName[i];
            if (c == '+')
            {
                builder.Append('.');
            }
            else if (c == '`')
            {
                i++;
                while (i < fullName.Length && char.IsAsciiDigit(fullName[i]))
                {
                    i++;
                }

                i--;
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static bool TryRenderCore(ParsedTypeName type, TypeCatalog catalog, out string? rendered, out string? error)
    {
        if (type.GenericArguments.Count == 0 && KeywordTypes.TryGetValue(type.FullName, out string? keyword))
        {
            rendered = keyword;
            error = null;
            return true;
        }

        if (BclGenericTypes.TryGetValue(type.FullName, out BclGenericType? bclGeneric))
        {
            if (type.GenericArguments.Count != bclGeneric.Arity)
            {
                rendered = null;
                error = $"type '{type.FullName}' expects {bclGeneric.Arity} generic argument(s) but {type.GenericArguments.Count} were given.";
                return false;
            }

            if (!TryRenderArguments(type.GenericArguments, catalog, out IReadOnlyList<string> bclArguments, out error))
            {
                rendered = null;
                return false;
            }

            rendered = $"{bclGeneric.ClrName}<{string.Join(", ", bclArguments)}>";
            return true;
        }

        Mono.Cecil.TypeDefinition? definition = catalog.Find(type.ToCecilFullName());
        if (definition is null)
        {
            rendered = null;
            error = $"type '{type.FullName}' was not found in the reference assemblies.";
            return false;
        }

        if (!TypeCatalog.IsAccessible(definition))
        {
            rendered = null;
            error = $"type '{type.FullName}' is not public.";
            return false;
        }

        if (definition.GenericParameters.Count != type.GenericArguments.Count)
        {
            rendered = null;
            error = $"type '{type.FullName}' expects {definition.GenericParameters.Count} generic argument(s) but {type.GenericArguments.Count} were given.";
            return false;
        }

        string clrName = "global::" + ToCSharpName(type.FullName);
        if (type.GenericArguments.Count == 0)
        {
            rendered = clrName;
            error = null;
            return true;
        }

        if (!TryRenderArguments(type.GenericArguments, catalog, out IReadOnlyList<string> arguments, out error))
        {
            rendered = null;
            return false;
        }

        rendered = $"{clrName}<{string.Join(", ", arguments)}>";
        return true;
    }

    private static bool TryRenderArguments(
        IReadOnlyList<ParsedTypeName> arguments,
        TypeCatalog catalog,
        out IReadOnlyList<string> rendered,
        out string? error)
    {
        var results = new List<string>(arguments.Count);
        foreach (ParsedTypeName argument in arguments)
        {
            if (!TryRender(argument, catalog, out string? argumentText, out error))
            {
                rendered = [];
                return false;
            }

            results.Add(argumentText!);
        }

        rendered = results;
        error = null;
        return true;
    }

    private sealed record BclGenericType(string ClrName, int Arity);
}
