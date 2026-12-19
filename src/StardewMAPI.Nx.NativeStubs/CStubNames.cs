using System.Security.Cryptography;
using System.Text;

namespace StardewMAPI.Nx.NativeStubs;

/// <summary>C identifier validation, ELF/GNU as symbol name validation and deterministic symbol mangling.</summary>
internal static class CStubNames
{
    private const string GeneratedPrefix = "pinvoke_stub_";
    private const int MaxStemLength = 64;

    private static readonly HashSet<string> CKeywords = new(StringComparer.Ordinal)
    {
        "auto", "break", "case", "char", "const", "continue", "default", "do", "double", "else", "enum", "extern",
        "float", "for", "goto", "if", "inline", "int", "long", "register", "restrict", "return", "short", "signed",
        "sizeof", "static", "struct", "switch", "typedef", "union", "unsigned", "void", "volatile", "while",
        "_Alignas", "_Alignof", "_Atomic", "_Bool", "_Complex", "_Generic", "_Imaginary", "_Noreturn",
        "_Static_assert", "_Thread_local",
    };

    private static readonly HashSet<string> ReservedRuntimeSymbols = new(StringComparer.Ordinal)
    {
        "main", "_start", "_init", "_fini", "_exit", "exit", "abort", "malloc", "calloc", "realloc", "free",
        "memcpy", "memmove", "memset", "memcmp", "strlen", "strcmp", "strcpy", "printf", "fprintf", "sprintf",
        "snprintf", "puts", "putchar", "open", "close", "read", "write", "lseek", "fopen", "fclose", "fread", "fwrite",
    };

    /// <summary>
    /// Returns <see langword="null"/> when <paramref name="symbol"/> can be emitted as a GNU as/ELF symbol name,
    /// otherwise a reason. GNU as 2.4x (devkitA64 binutils) accepts only <c>[A-Za-z0-9_.$]</c> in symbol names
    /// (letters, <c>_</c>, <c>.</c>, <c>$</c> at the start); characters such as <c>?</c> or <c>@</c> from
    /// MSVC-mangled entry points are rejected by the assembler even via an <c>__asm__</c> alias.
    /// </summary>
    public static string? GetInvalidElfNameReason(string symbol)
    {
        if (symbol.Length == 0)
        {
            return "symbol name is empty";
        }

        if (symbol.Length > 4096)
        {
            return "symbol name is longer than 4096 characters";
        }

        if (!IsElfSymbolStart(symbol[0]))
        {
            return $"character U+{(int)symbol[0]:X4} is not allowed at the start of an ELF/GNU as symbol name";
        }

        for (int i = 1; i < symbol.Length; i++)
        {
            if (!IsElfSymbolChar(symbol[i]))
            {
                return $"character U+{(int)symbol[i]:X4} is not allowed in an ELF/GNU as symbol name";
            }
        }

        return null;
    }

    /// <summary>Returns <see langword="true"/> for launcher/CRT-critical symbol names that must never be stubbed.</summary>
    public static bool IsReservedRuntimeSymbol(string symbol) => ReservedRuntimeSymbols.Contains(symbol);

    /// <summary>
    /// Returns <see langword="true"/> when the symbol is ELF-encodable but cannot be used directly as a C function
    /// identifier (not a C identifier, a C keyword, a reserved identifier, or inside the generated <c>pinvoke_stub_</c> prefix).
    /// </summary>
    public static bool NeedsAsmAlias(string symbol, out string reason)
    {
        if (!IsValidCIdentifier(symbol))
        {
            reason = "symbol name is not a valid C identifier";
            return true;
        }

        if (CKeywords.Contains(symbol))
        {
            reason = "symbol name is a C keyword";
            return true;
        }

        if (symbol[0] == '_')
        {
            reason = "symbol name starts with '_' (reserved C identifier)";
            return true;
        }

        if (symbol.StartsWith(GeneratedPrefix, StringComparison.Ordinal))
        {
            reason = "symbol name uses the generated pinvoke_stub_ prefix";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    /// <summary>
    /// Creates a deterministic mangled C identifier <c>pinvoke_stub_&lt;sanitized&gt;_&lt;sha256-prefix&gt;</c>
    /// and registers it in <paramref name="usedIdentifiers"/>; appends a counter in the unlikely event of a collision.
    /// </summary>
    public static string CreateMangledIdentifier(string symbol, HashSet<string> usedIdentifiers)
    {
        var stemBuilder = new StringBuilder(Math.Min(symbol.Length, MaxStemLength));
        foreach (char c in symbol)
        {
            if (stemBuilder.Length == MaxStemLength)
            {
                break;
            }

            stemBuilder.Append(char.IsAsciiLetterOrDigit(c) ? c : '_');
        }

        string stem = stemBuilder.Length == 0 ? "symbol" : stemBuilder.ToString();
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(symbol)))[..8];
        string candidate = $"{GeneratedPrefix}{stem}_{hash}";
        int counter = 2;
        while (!usedIdentifiers.Add(candidate))
        {
            candidate = $"{GeneratedPrefix}{stem}_{hash}_{counter}";
            counter++;
        }

        return candidate;
    }

    private static bool IsValidCIdentifier(string symbol)
    {
        if (symbol.Length == 0)
        {
            return false;
        }

        if (!char.IsAsciiLetter(symbol[0]) && symbol[0] != '_')
        {
            return false;
        }

        for (int i = 1; i < symbol.Length; i++)
        {
            char c = symbol[i];
            if (!char.IsAsciiLetterOrDigit(c) && c != '_')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsElfSymbolStart(char c) => char.IsAsciiLetter(c) || c is '_' or '.' or '$';

    private static bool IsElfSymbolChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '$';
}
