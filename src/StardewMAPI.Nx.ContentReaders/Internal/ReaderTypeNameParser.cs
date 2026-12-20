namespace StardewMAPI.Nx.ContentReaders.Internal;

/// <summary>A parsed .NET type name taken from an XNB reader-table string (possibly assembly-qualified, generic or an array).</summary>
/// <param name="FullName">The type name including backtick arity markers and <c>+</c> nesting markers, without assembly qualification, generic arguments or array suffix.</param>
/// <param name="AssemblySimpleName">The simple assembly name from the qualification (for example <c>mscorlib</c>), or <see langword="null"/> when unqualified.</param>
/// <param name="GenericArguments">The parsed generic type arguments, in order.</param>
/// <param name="ArrayRank">One for <c>T[]</c>, the rank for multi-dimensional arrays, or zero when the type is not an array.</param>
internal sealed record ParsedTypeName(
    string FullName,
    string? AssemblySimpleName,
    IReadOnlyList<ParsedTypeName> GenericArguments,
    int ArrayRank)
{
    /// <summary>Gets the total generic arity encoded in the backtick markers of <see cref="FullName"/>.</summary>
    public int GenericArity
    {
        get
        {
            int arity = 0;
            for (int i = 0; i < FullName.Length; i++)
            {
                if (FullName[i] is not '`')
                {
                    continue;
                }

                int start = i + 1;
                int end = start;
                while (end < FullName.Length && char.IsAsciiDigit(FullName[end]))
                {
                    end++;
                }

                if (end > start && int.TryParse(FullName.AsSpan(start, end - start), out int declared))
                {
                    arity += declared;
                }

                i = end - 1;
            }

            return arity;
        }
    }

    /// <summary>Returns a copy of this type with <see cref="ArrayRank"/> set to zero.</summary>
    public ParsedTypeName WithoutArray() => ArrayRank == 0 ? this : this with { ArrayRank = 0 };

    /// <summary>Renders the metadata name for Cecil lookups (nesting separators converted from <c>+</c> to <c>/</c>).</summary>
    public string ToCecilFullName() => FullName.Replace('+', '/');
}

/// <summary>Recursive-descent parser for the assembly-qualified type names found in XNB reader tables.</summary>
internal static class ReaderTypeNameParser
{
    /// <summary>Parses <paramref name="text"/> into a <see cref="ParsedTypeName"/>.</summary>
    /// <param name="text">The reader-table string or generic type argument.</param>
    /// <param name="parsed">The parsed type name on success; otherwise <see langword="null"/>.</param>
    /// <param name="error">The parse error on failure; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when parsing succeeded.</returns>
    public static bool TryParse(string? text, out ParsedTypeName? parsed, out string? error)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Reader type name is empty.";
            return false;
        }

        int position = 0;
        try
        {
            ParsedTypeName result = ParseTypeSpec(text, ref position);
            SkipWhitespace(text, ref position);
            if (position != text.Length)
            {
                throw new FormatException($"unexpected text at position {position}: '{text[position..]}'");
            }

            parsed = result;
            error = null;
            return true;
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static ParsedTypeName ParseTypeSpec(string text, ref int position)
    {
        SkipWhitespace(text, ref position);
        int nameStart = position;
        while (position < text.Length && text[position] is not ('[' or ']' or ','))
        {
            position++;
        }

        string name = text[nameStart..position].Trim();
        if (name.Length == 0)
        {
            throw new FormatException($"expected a type name at position {position}.");
        }

        int genericArity = CountGenericArity(name);
        var genericArguments = new List<ParsedTypeName>();
        SkipWhitespace(text, ref position);
        if (genericArity > 0 && position < text.Length && text[position] == '[')
        {
            if (position + 1 >= text.Length || text[position + 1] != '[')
            {
                throw new FormatException($"expected '[[' to start the generic argument list at position {position}.");
            }

            position++; // outer '['
            while (true)
            {
                SkipWhitespace(text, ref position);
                if (position >= text.Length || text[position] != '[')
                {
                    throw new FormatException($"expected '[' to start a generic argument at position {position}.");
                }

                position++;
                genericArguments.Add(ParseTypeSpec(text, ref position));
                SkipWhitespace(text, ref position);
                if (position >= text.Length || text[position] != ']')
                {
                    throw new FormatException($"expected ']' to close a generic argument at position {position}.");
                }

                position++;
                SkipWhitespace(text, ref position);
                if (position < text.Length && text[position] == ',')
                {
                    position++;
                    continue;
                }

                if (position < text.Length && text[position] == ']')
                {
                    position++;
                    break;
                }

                throw new FormatException($"expected ',' or ']' in the generic argument list at position {position}.");
            }
        }

        int arrayRank = 0;
        while (position < text.Length && text[position] == '[' && IsArraySuffix(text, position))
        {
            int commas = 0;
            position++;
            while (position < text.Length && text[position] == ',')
            {
                commas++;
                position++;
            }

            if (position >= text.Length || text[position] != ']')
            {
                throw new FormatException($"malformed array suffix at position {position}.");
            }

            position++;
            arrayRank = Math.Max(arrayRank, commas + 1);
        }

        string? assemblySimpleName = null;
        SkipWhitespace(text, ref position);
        if (position < text.Length && text[position] == ',')
        {
            position++;
            SkipWhitespace(text, ref position);
            int assemblyStart = position;
            while (position < text.Length && text[position] is not (',' or ']'))
            {
                position++;
            }

            assemblySimpleName = text[assemblyStart..position].Trim();
            if (assemblySimpleName.Length == 0)
            {
                throw new FormatException($"expected an assembly name at position {assemblyStart}.");
            }

            // Consume the remaining assembly-qualification tokens (Version=, Culture=, PublicKeyToken=) up to the
            // enclosing generic-argument bracket or the end of the string.
            while (position < text.Length && text[position] != ']')
            {
                position++;
            }
        }

        return new ParsedTypeName(name, assemblySimpleName, genericArguments, arrayRank);
    }

    private static bool IsArraySuffix(string text, int position)
    {
        int index = position + 1;
        while (index < text.Length && text[index] == ',')
        {
            index++;
        }

        return index < text.Length && text[index] == ']';
    }

    private static void SkipWhitespace(string text, ref int position)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position]))
        {
            position++;
        }
    }

    private static int CountGenericArity(string name)
    {
        int arity = 0;
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] is not '`')
            {
                continue;
            }

            int start = i + 1;
            int end = start;
            while (end < name.Length && char.IsAsciiDigit(name[end]))
            {
                end++;
            }

            if (end > start && int.TryParse(name.AsSpan(start, end - start), out int declared))
            {
                arity += declared;
            }

            i = end - 1;
        }

        return arity;
    }
}
