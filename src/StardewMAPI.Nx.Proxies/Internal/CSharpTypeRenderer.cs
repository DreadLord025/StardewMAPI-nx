using System.Globalization;
using System.Text;
using Mono.Cecil;

namespace StardewMAPI.Nx.Proxies.Internal;

/// <summary>Context used while rendering members of a closed interface type.</summary>
internal sealed class CSharpTypeContext
{
    /// <summary>The closed generic type arguments of the interface definition whose members are being rendered.</summary>
    public IReadOnlyList<TypeReference>? TypeArguments { get; init; }

    /// <summary>Assembly simple name to <c>extern alias</c> identifier map for assemblies with ambiguous type full names.</summary>
    public IReadOnlyDictionary<string, string>? AssemblyAliases { get; init; }

    /// <summary>A shared empty context.</summary>
    public static CSharpTypeContext Empty { get; } = new();
}

/// <summary>C# and XML text helpers plus the Cecil type-to-C# renderer used by the proxy emitter.</summary>
internal static class CSharpTypeRenderer
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
        "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
        "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
        "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
        "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
        "void", "volatile", "while",
    };

    private static readonly Dictionary<string, string> PrimitiveKeywords = new(StringComparer.Ordinal)
    {
        ["System.Void"] = "void",
        ["System.Boolean"] = "bool",
        ["System.Char"] = "char",
        ["System.SByte"] = "sbyte",
        ["System.Byte"] = "byte",
        ["System.Int16"] = "short",
        ["System.UInt16"] = "ushort",
        ["System.Int32"] = "int",
        ["System.UInt32"] = "uint",
        ["System.Int64"] = "long",
        ["System.UInt64"] = "ulong",
        ["System.Single"] = "float",
        ["System.Double"] = "double",
        ["System.Decimal"] = "decimal",
        ["System.String"] = "string",
        ["System.Object"] = "object",
    };

    /// <summary>Escape a C# identifier with <c>@</c> when it is a keyword; sanitize invalid characters.</summary>
    public static string EscapeIdentifier(string? name, string fallback = "member")
    {
        if (string.IsNullOrWhiteSpace(name))
            return fallback;

        string trimmed = name.Trim();
        var builder = new StringBuilder(trimmed.Length + 1);
        for (int i = 0; i < trimmed.Length; i++)
        {
            char ch = trimmed[i];
            if (i == 0)
            {
                if (!(ch == '_' || char.IsLetter(ch)))
                    builder.Append('_');
            }

            if (ch == '_' || char.IsLetterOrDigit(ch))
                builder.Append(ch);
            else
                builder.Append('_');
        }

        string sanitized = builder.ToString();
        if (sanitized.Length == 0 || sanitized == "_")
            sanitized = fallback;

        return Keywords.Contains(sanitized) ? "@" + sanitized : sanitized;
    }

    /// <summary>Render a dot-separated namespace with keyword escaping, or return <c>null</c> when invalid.</summary>
    public static string? RenderNamespace(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string[] segments = value.Trim().Split('.');
        var rendered = new string[segments.Length];
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i].Trim();
            bool escaped = segment.Length > 0 && segment[0] == '@';
            string bare = escaped ? segment[1..] : segment;
            if (bare.Length == 0 || bare[0] == '@' || !(IsValidIdentifier(bare) || Keywords.Contains(bare)))
                return null;
            rendered[i] = escaped || Keywords.Contains(bare) ? "@" + bare : bare;
        }

        return string.Join(".", rendered);
    }

    /// <summary>Canonical identifier used for collision checks (a leading <c>@</c> escape is ignored).</summary>
    public static string CanonicalIdentifier(string? identifier)
    {
        if (string.IsNullOrEmpty(identifier))
            return string.Empty;
        string trimmed = identifier.Trim();
        return trimmed.StartsWith('@') ? trimmed[1..] : trimmed;
    }

    /// <summary>Whether <paramref name="value"/> is a valid C# identifier that is not a keyword.</summary>
    public static bool IsValidIdentifier(string? value)
    {
        if (string.IsNullOrEmpty(value) || Keywords.Contains(value))
            return false;

        if (!(value[0] == '_' || char.IsLetter(value[0])))
            return false;

        for (int i = 1; i < value.Length; i++)
        {
            if (!(value[i] == '_' || char.IsLetterOrDigit(value[i])))
                return false;
        }

        return true;
    }

    /// <summary>Strip the CLR generic arity suffix (<c>`1</c>) from a type name.</summary>
    public static string StripArity(string name)
    {
        int index = name.IndexOf('`', StringComparison.Ordinal);
        return index >= 0 ? name[..index] : name;
    }

    /// <summary>
    /// Render a C# type expression. Named types are <c>global::</c>-qualified unless
    /// <paramref name="global"/> is <c>false</c> (display mode). Returns <c>false</c> for pointer
    /// types, function pointers and unresolved open interface type parameters.
    /// </summary>
    public static bool TryRenderType(TypeReference type, CSharpTypeContext context, bool global, out string rendered)
    {
        rendered = string.Empty;

        while (true)
        {
            switch (type)
            {
                case RequiredModifierType required:
                    type = required.ElementType;
                    continue;
                case OptionalModifierType optional:
                    type = optional.ElementType;
                    continue;
                case PinnedType pinned:
                    type = pinned.ElementType;
                    continue;
                case SentinelType sentinel:
                    type = sentinel.ElementType;
                    continue;
            }

            break;
        }

        switch (type)
        {
            case GenericParameter parameter:
                return TryRenderGenericParameter(parameter, context, global, out rendered);

            case GenericInstanceType instance:
                return TryRenderGenericInstance(instance, context, global, out rendered);

            case ArrayType array:
                if (!TryRenderType(array.ElementType, context, global, out string element))
                    return false;
                var suffix = new StringBuilder("[");
                for (int i = 1; i < array.Rank; i++)
                    suffix.Append(',');
                suffix.Append(']');
                rendered = element + suffix;
                return true;

            case ByReferenceType byRef:
                return TryRenderType(byRef.ElementType, context, global, out rendered);

            case PointerType:
            case FunctionPointerType:
                return false;

            case TypeDefinition:
            case TypeReference:
                return TryRenderNamedType(type, context, global, out rendered);

            default:
                return false;
        }
    }

    /// <summary>Render a C# type expression or return <c>null</c> when unsupported.</summary>
    public static string? RenderType(TypeReference type, CSharpTypeContext context, bool global = true)
        => TryRenderType(type, context, global, out string rendered) ? rendered : null;

    /// <summary>Render a human-readable type name (no <c>global::</c>, keyword primitives, generic arguments included).</summary>
    public static string RenderDisplay(TypeReference type)
    {
        if (TryRenderType(type, CSharpTypeContext.Empty, global: false, out string rendered))
            return rendered;

        return type.FullName;
    }

    /// <summary>Render a human-readable type name for a possibly open type (used before resolution).</summary>
    public static string RenderDisplayOpen(TypeReference type)
    {
        switch (type)
        {
            case GenericParameter parameter:
                return EscapeIdentifier(parameter.Name, "T");

            case GenericInstanceType instance:
                var builder = new StringBuilder(RenderDisplayOpen(instance.ElementType));
                builder.Append('<');
                for (int i = 0; i < instance.GenericArguments.Count; i++)
                {
                    if (i > 0)
                        builder.Append(", ");
                    builder.Append(RenderDisplayOpen(instance.GenericArguments[i]));
                }

                builder.Append('>');
                return builder.ToString();

            case ArrayType array:
                return RenderDisplayOpen(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]";

            case ByReferenceType byRef:
                return RenderDisplayOpen(byRef.ElementType);

            case TypeSpecification specification:
                return RenderDisplayOpen(specification.ElementType);

            default:
                if (PrimitiveKeywords.TryGetValue(type.FullName, out string? keyword))
                    return keyword;

                string name = StripArity(type.Name);
                if (type.DeclaringType is not null)
                    return RenderDisplayOpen(type.DeclaringType) + "." + name;

                return string.IsNullOrEmpty(type.Namespace) ? name : type.Namespace + "." + name;
        }
    }

    /// <summary>Render a C# string literal.</summary>
    public static string Quote(string? value)
    {
        if (value is null)
            return "null";

        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (char ch in value)
        {
            switch (ch)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\0':
                    builder.Append("\\0");
                    break;
                default:
                    if (char.IsControl(ch))
                        builder.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        builder.Append(ch);
                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    /// <summary>Escape text for use in XML element content or quoted attribute values.</summary>
    public static string EscapeXml(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);
    }

    private static bool TryRenderGenericParameter(GenericParameter parameter, CSharpTypeContext context, bool global, out string rendered)
    {
        if (parameter.Type == GenericParameterType.Method)
        {
            rendered = EscapeIdentifier(parameter.Name, "T");
            return true;
        }

        if (context.TypeArguments is not null && parameter.Position >= 0 && parameter.Position < context.TypeArguments.Count)
            return TryRenderType(context.TypeArguments[parameter.Position], new CSharpTypeContext { AssemblyAliases = context.AssemblyAliases }, global, out rendered);

        rendered = string.Empty;
        return false;
    }

    private static bool TryRenderGenericInstance(GenericInstanceType instance, CSharpTypeContext context, bool global, out string rendered)
    {
        rendered = string.Empty;

        if (instance.ElementType.FullName == "System.Nullable`1" && instance.GenericArguments.Count == 1)
        {
            if (!TryRenderType(instance.GenericArguments[0], context, global, out string inner))
                return false;
            rendered = inner + "?";
            return true;
        }

        if (!TryRenderNamedType(instance.ElementType, context, global, out string element))
            return false;

        var builder = new StringBuilder(element);
        builder.Append('<');
        for (int i = 0; i < instance.GenericArguments.Count; i++)
        {
            if (i > 0)
                builder.Append(", ");
            if (!TryRenderType(instance.GenericArguments[i], context, global, out string argument))
                return false;
            builder.Append(argument);
        }

        builder.Append('>');
        rendered = builder.ToString();
        return true;
    }

    private static bool TryRenderNamedType(TypeReference type, CSharpTypeContext context, bool global, out string rendered)
    {
        rendered = string.Empty;

        if (type.DeclaringType is not null)
        {
            if (!TryRenderNamedType(type.DeclaringType, context, global, out string declaring))
                return false;
            rendered = declaring + "." + EscapeIdentifier(StripArity(type.Name), "Type");
            return true;
        }

        string fullName = type.FullName;
        if (PrimitiveKeywords.TryGetValue(fullName, out string? keyword))
        {
            rendered = keyword;
            return true;
        }

        if (type.Namespace == "System" && type.Name is "IntPtr" or "UIntPtr")
        {
            rendered = global ? "global::System." + type.Name : "System." + type.Name;
            return true;
        }

        string? alias = global ? GetAssemblyAlias(type, context) : null;
        string prefix = alias is not null ? alias + "::" : (global ? "global::" : string.Empty);

        string name = EscapeIdentifier(StripArity(type.Name), "Type");
        if (string.IsNullOrEmpty(type.Namespace))
        {
            rendered = prefix + name;
            return true;
        }

        string? ns = RenderNamespace(type.Namespace);
        if (ns is null)
            return false;

        rendered = prefix + ns + "." + name;
        return true;
    }

    private static string? GetAssemblyAlias(TypeReference type, CSharpTypeContext context)
    {
        if (context.AssemblyAliases is not { Count: > 0 } aliases)
            return null;

        string? assemblyName = GetDeclaringAssemblyName(type);
        return assemblyName is not null && aliases.TryGetValue(assemblyName, out string? alias) ? alias : null;
    }

    private static string? GetDeclaringAssemblyName(TypeReference type)
    {
        if (type is TypeDefinition definition)
            return definition.Module.Assembly.Name.Name;

        try
        {
            TypeDefinition? resolved = type.Resolve();
            if (resolved is not null)
                return resolved.Module.Assembly.Name.Name;
        }
        catch (Exception ex) when (ex is AssemblyResolutionException or ResolutionException)
        {
            // Fall through to the assembly reference scope.
        }

        if (type.Scope is AssemblyNameReference reference)
            return reference.Name;

        return type.Module?.Assembly.Name.Name;
    }
}
