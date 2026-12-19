using System.Globalization;

namespace StardewMAPI.Nx.NativeStubs;

/// <summary>
/// Classification and stub-generation policy for P/Invoke libraries and symbols.
/// </summary>
/// <remarks>
/// <para>
/// A library is classified with the following precedence: <see cref="ExcludeLibraries"/> (by normalized name) →
/// <see cref="RealLibraries"/> (by normalized name) → <see cref="StubLibraryPatterns"/> (wildcard match on the
/// raw, extension-stripped or normalized name) → <see cref="PInvokeLibraryClassification.Unmatched"/>.
/// Everything that is not real-linked or excluded is stubbed with the default <c>*</c> pattern.
/// </para>
/// <para>
/// Library names are compared after <see cref="NormalizeLibraryName"/>: the last path segment only, lowercase,
/// a trailing <c>.dll</c>/<c>.dylib</c>/<c>.so[.N]*</c> removed, and a leading <c>lib</c> removed. This makes
/// <c>SDL2.dll</c> match <c>SDL2</c>, <c>libEGL.dll</c> match <c>EGL</c> and <c>libc.so.6</c> match <c>c</c>.
/// </para>
/// <para>
/// <c>dl</c> is intentionally <b>not</b> in the default <see cref="RealLibraries"/> list: Horizon has no dynamic
/// linker and direct-pinvoke builds do not link the dl-shim, so <c>dlopen</c>/<c>dlsym</c> are stubbed by default.
/// Add <c>dl</c> (or <c>libdl.so.2</c>/<c>libSystem.dylib</c>) to a policy file when a real dl-shim is linked.
/// </para>
/// </remarks>
public sealed record PInvokePolicy
{
    /// <summary>Gets the default real-linked library allowlist: <c>__Internal</c>, <c>nx</c>, <c>SDL2</c>, <c>EGL</c>, <c>GLESv2</c>, <c>vulkan</c>, <c>m</c>, <c>c</c>.</summary>
    public static IReadOnlyList<string> DefaultRealLibraries { get; } =
        ["__Internal", "nx", "SDL2", "EGL", "GLESv2", "vulkan", "m", "c"];

    /// <summary>Gets the default stub-target patterns: <c>*</c> (every library not excluded or real-linked).</summary>
    public static IReadOnlyList<string> DefaultStubLibraryPatterns { get; } = ["*"];

    /// <summary>Gets the default policy: stub every library that is not in the real-linked allowlist.</summary>
    public static PInvokePolicy Default { get; } = new();

    /// <summary>Gets library names that resolve against real statically linked libraries and must not be stubbed.</summary>
    public IReadOnlyList<string> RealLibraries { get; init; } = DefaultRealLibraries;

    /// <summary>Gets exact native symbol (entry point) names that must never be stubbed, regardless of library.</summary>
    public IReadOnlyList<string> ExcludeSymbols { get; init; } = [];

    /// <summary>Gets library names whose imports are ignored entirely (neither stubbed nor treated as real-linked).</summary>
    public IReadOnlyList<string> ExcludeLibraries { get; init; } = [];

    /// <summary>Gets wildcard patterns (<c>*</c>, <c>?</c>) selecting the libraries that are stub targets; empty matches nothing.</summary>
    public IReadOnlyList<string> StubLibraryPatterns { get; init; } = DefaultStubLibraryPatterns;

    /// <summary>
    /// Normalizes a library module name or policy entry to a canonical identity: last path segment, lowercase,
    /// without a <c>.dll</c>/<c>.dylib</c>/<c>.so[.N]*</c> suffix and without a leading <c>lib</c>.
    /// </summary>
    /// <param name="library">Raw library name such as <c>Kernel32.dll</c>, <c>/usr/lib/libSystem.dylib</c> or <c>libc</c>.</param>
    /// <returns>The canonical lowercase identity, or an empty string for blank input.</returns>
    public static string NormalizeLibraryName(string library)
    {
        if (string.IsNullOrWhiteSpace(library))
        {
            return string.Empty;
        }

        string name = GetBaseName(library);
        name = StripKnownExtension(name);
        if (name.StartsWith("lib", StringComparison.Ordinal) && name.Length > 3)
        {
            name = name[3..];
        }

        return name;
    }

    internal static HashSet<string> NormalizeLibraryList(IEnumerable<string> libraries)
    {
        var normalized = new HashSet<string>(StringComparer.Ordinal);
        foreach (string library in libraries)
        {
            string value = NormalizeLibraryName(library);
            if (value.Length > 0)
            {
                normalized.Add(value);
            }
        }

        return normalized;
    }

    internal static bool MatchesStubPatterns(string library, IReadOnlyList<string> patterns)
    {
        if (patterns.Count == 0)
        {
            return false;
        }

        string[] candidates = GetLibraryNameCandidates(library);
        foreach (string rawPattern in patterns)
        {
            if (string.IsNullOrWhiteSpace(rawPattern))
            {
                continue;
            }

            string pattern = rawPattern.Trim().ToLowerInvariant();
            foreach (string candidate in candidates)
            {
                if (WildcardMatch(pattern, candidate))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static string[] GetLibraryNameCandidates(string library)
    {
        string baseName = GetBaseName(library);
        string withoutExtension = StripKnownExtension(baseName);
        string canonical = NormalizeLibraryName(library);

        var candidates = new List<string>(3) { baseName };
        if (withoutExtension.Length > 0 && !string.Equals(withoutExtension, baseName, StringComparison.Ordinal))
        {
            candidates.Add(withoutExtension);
        }

        if (canonical.Length > 0 && !candidates.Contains(canonical, StringComparer.Ordinal))
        {
            candidates.Add(canonical);
        }

        return [.. candidates];
    }

    private static string GetBaseName(string library)
    {
        string trimmed = library.Trim();
        int slash = trimmed.LastIndexOfAny(['/', '\\']);
        return (slash >= 0 ? trimmed[(slash + 1)..] : trimmed).ToLowerInvariant();
    }

    private static string StripKnownExtension(string name)
    {
        if (name.EndsWith(".dll", StringComparison.Ordinal))
        {
            return name[..^4];
        }

        if (name.EndsWith(".dylib", StringComparison.Ordinal))
        {
            return name[..^6];
        }

        int soIndex = name.IndexOf(".so", StringComparison.Ordinal);
        if (soIndex > 0 && IsSoVersionSuffix(name.AsSpan(soIndex)))
        {
            return name[..soIndex];
        }

        return name;
    }

    private static bool IsSoVersionSuffix(ReadOnlySpan<char> suffix)
    {
        // Matches ".so" followed by zero or more ".digits" groups.
        if (!suffix.StartsWith(".so", StringComparison.Ordinal))
        {
            return false;
        }

        int index = 3;
        while (index < suffix.Length)
        {
            if (suffix[index] != '.')
            {
                return false;
            }

            index++;
            int digitsStart = index;
            while (index < suffix.Length && char.IsAsciiDigit(suffix[index]))
            {
                index++;
            }

            if (index == digitsStart)
            {
                return false;
            }
        }

        return true;
    }

    private static bool WildcardMatch(string pattern, string text)
    {
        int p = 0;
        int t = 0;
        int star = -1;
        int starMatch = 0;

        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == text[t]))
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                starMatch = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++starMatch;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }
}
