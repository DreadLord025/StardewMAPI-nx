using System.Text;

namespace StardewMAPI.Nx.Baking.Internal;

/// <summary>C# and XML text helpers used by the source and project emitters.</summary>
internal static class CSharpText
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

    /// <summary>Whether <paramref name="value"/> is a valid non-keyword C# identifier without a leading <c>@</c>.</summary>
    public static bool IsValidIdentifier(string? value)
        => IsIdentifierSyntax(value) && !Keywords.Contains(value!);

    private static bool IsIdentifierSyntax(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        if (!IsIdentifierStart(value[0]))
            return false;

        for (int i = 1; i < value.Length; i++)
        {
            if (!IsIdentifierPart(value[i]))
                return false;
        }

        return true;
    }

    /// <summary>Escape a valid identifier with <c>@</c> when it is a C# keyword, or return <c>null</c> when invalid.</summary>
    public static string? RenderIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string trimmed = value.Trim();
        if (trimmed[0] == '@')
        {
            string inner = trimmed[1..];
            return IsIdentifierSyntax(inner) ? "@" + inner : null;
        }

        if (!IsIdentifierSyntax(trimmed))
            return null;

        return Keywords.Contains(trimmed) ? "@" + trimmed : trimmed;
    }

    /// <summary>Canonical identifier for collision checks (a leading <c>@</c> escape is ignored).</summary>
    public static string CanonicalIdentifier(string? renderedOrRaw)
    {
        if (string.IsNullOrEmpty(renderedOrRaw))
            return string.Empty;
        string trimmed = renderedOrRaw.Trim();
        return trimmed.StartsWith('@') ? trimmed[1..] : trimmed;
    }

    /// <summary>Canonical dot-separated namespace for collision checks (each segment's <c>@</c> escape is ignored).</summary>
    public static string CanonicalNamespace(string? renderedNamespace)
    {
        if (string.IsNullOrEmpty(renderedNamespace))
            return string.Empty;
        return string.Join(".", renderedNamespace.Trim().Split('.').Select(CanonicalIdentifier));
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
            string? segment = RenderIdentifier(segments[i]);
            if (segment is null)
                return null;
            rendered[i] = segment;
        }

        return string.Join(".", rendered);
    }

    /// <summary>
    /// Render a full type name (dots or <c>+</c>/<c>/</c> for nested types, optional <c>global::</c>) for use in
    /// generated code, or return <c>null</c> when the name contains invalid identifiers.
    /// </summary>
    public static string? RenderFullName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string trimmed = value.Trim();
        if (trimmed.StartsWith("global::", StringComparison.Ordinal))
            trimmed = trimmed["global::".Length..];

        trimmed = trimmed.Replace('+', '.').Replace('/', '.');
        if (trimmed.Length == 0)
            return null;

        string[] segments = trimmed.Split('.');
        var rendered = new string[segments.Length];
        for (int i = 0; i < segments.Length; i++)
        {
            string? segment = RenderIdentifier(segments[i]);
            if (segment is null)
                return null;
            rendered[i] = segment;
        }

        return "global::" + string.Join(".", rendered);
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
                    // char.IsControl excludes U+2028/U+2029, but C# treats both as line terminators inside
                    // string literals (CS1010), so escape them explicitly along with all control characters.
                    if (char.IsControl(ch) || ch is '\u2028' or '\u2029')
                        builder.Append("\\u").Append(((int)ch).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    else
                        builder.Append(ch);
                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    /// <summary>Render a C# verbatim string literal for text whose newlines are already normalized to <c>\n</c>.</summary>
    public static string VerbatimLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "@\"" + value
            .Replace("\u2028", "\\u2028", StringComparison.Ordinal)
            .Replace("\u2029", "\\u2029", StringComparison.Ordinal)
            .Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>Normalize a host (SD card) path to forward slashes without trailing slashes.</summary>
    public static string NormalizeHostPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        string normalized = value.Trim().Replace('\\', '/');
        return normalized.TrimEnd('/');
    }

    /// <summary>Sanitize a string into a safe single path component, falling back to <paramref name="fallback"/>.</summary>
    public static string SanitizeFileComponent(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        var builder = new StringBuilder(value.Length);
        foreach (char ch in value.Trim())
        {
            bool invalid = ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsControl(ch);
            builder.Append(invalid ? '_' : ch);
        }

        string sanitized = builder.ToString().Trim().TrimEnd('.');
        return sanitized.Length == 0 ? fallback : sanitized;
    }

    /// <summary>Get the last path component of a Windows or POSIX path without consulting the host OS.</summary>
    public static string GetLeafName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        string trimmed = path.Trim().TrimEnd('/', '\\');
        int index = trimmed.LastIndexOfAny(['/', '\\']);
        return index >= 0 ? trimmed[(index + 1)..] : trimmed;
    }

    /// <summary>Whether <paramref name="value"/> is a safe project name (letters, digits, dot, underscore, hyphen).</summary>
    public static bool IsValidProjectName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string trimmed = value.Trim();
        if (trimmed is "." or "..")
            return false;

        if (!char.IsAsciiLetterOrDigit(trimmed[0]) && trimmed[0] != '_')
            return false;

        foreach (char ch in trimmed)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-'))
                return false;
        }

        return true;
    }

    /// <summary>Whether <paramref name="value"/> is a simple target-framework token (for example <c>net8.0</c>).</summary>
    public static bool IsValidToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string trimmed = value.Trim();
        if (!char.IsAsciiLetterOrDigit(trimmed[0]))
            return false;

        foreach (char ch in trimmed)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_'))
                return false;
        }

        return true;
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

    private static bool IsIdentifierStart(char ch) => ch == '_' || char.IsLetter(ch);

    private static bool IsIdentifierPart(char ch) => ch == '_' || char.IsLetterOrDigit(ch);
}
