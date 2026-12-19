using System.Text.RegularExpressions;

namespace StardewMAPI.Nx.SwitchAssets;

/// <summary>
/// Path-based heuristics for likely Switch/controller-specific assets and localized
/// variants. These are intentionally filename heuristics only; they never inspect
/// game content.
/// </summary>
public static partial class AssetPathHeuristics
{
    /// <summary>Reason reported for files under loose sprite paths.</summary>
    public const string LooseSpritesReason = "loose sprites";
    /// <summary>Reason reported for controller paths.</summary>
    public const string ControllerReason = "controller";
    /// <summary>Reason reported for glyph paths.</summary>
    public const string GlyphReason = "glyph";
    /// <summary>Reason reported for cursor paths.</summary>
    public const string CursorReason = "cursor";
    /// <summary>Reason reported for button paths.</summary>
    public const string ButtonsReason = "buttons";
    /// <summary>Reason reported for mobile paths.</summary>
    public const string MobileReason = "mobile";
    /// <summary>Reason reported for switch paths.</summary>
    public const string SwitchReason = "switch";
    /// <summary>Reason reported for gamepad paths.</summary>
    public const string GamepadReason = "gamepad";
    /// <summary>Reason reported for strings/localization paths.</summary>
    public const string StringsReason = "strings";

    private static readonly HashSet<string> KnownLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "af", "ar", "as", "az", "be", "bg", "bn", "bo", "ca", "cs", "cy", "da", "de", "dz",
        "el", "en", "es", "et", "eu", "fa", "fi", "fr", "ga", "gl", "gu", "he", "hi", "hr",
        "hu", "hy", "id", "is", "it", "ja", "ka", "kk", "km", "kn", "ko", "lo", "lt", "lv",
        "mk", "ml", "mn", "mr", "ms", "mt", "my", "nb", "ne", "nl", "no", "or", "pa", "pl",
        "pt", "ro", "ru", "si", "sk", "sl", "sq", "sr", "sv", "sw", "ta", "te", "th", "tr",
        "uk", "ur", "uz", "vi", "zh",
    };

    [GeneratedRegex(@"^(?<lang>[a-z]{2})(?:[-_](?<region>[a-z]{2}|\d{3}))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LocaleSegmentRegex();

    [GeneratedRegex(@"[._-](?<lang>[a-z]{2})(?:[-_](?<region>[a-z]{2}|\d{3}))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LocaleSuffixRegex();

    /// <summary>Returns the heuristic categories that match a relative path, in a fixed order.</summary>
    public static IReadOnlyList<string> GetMatchReasons(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return Array.Empty<string>();
        }

        var reasons = new List<string>();
        string[] segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (string segment in segments)
        {
            string normalized = NormalizeToken(segment);
            if (normalized.Length == 0)
            {
                continue;
            }

            AddReason(reasons, LooseSpritesReason, normalized.Contains("loosesprite", StringComparison.Ordinal));
            AddReason(reasons, ControllerReason, normalized.Contains("controller", StringComparison.Ordinal));
            AddReason(reasons, GlyphReason, normalized.Contains("glyph", StringComparison.Ordinal));
            AddReason(reasons, CursorReason, normalized.Contains("cursor", StringComparison.Ordinal));
            AddReason(reasons, ButtonsReason, normalized.Contains("button", StringComparison.Ordinal));
            AddReason(reasons, MobileReason, normalized.Contains("mobile", StringComparison.Ordinal));
            AddReason(reasons, SwitchReason, normalized.Contains("switch", StringComparison.Ordinal));
            AddReason(reasons, GamepadReason, normalized.Contains("gamepad", StringComparison.Ordinal));
            AddReason(reasons, StringsReason, normalized.Contains("string", StringComparison.Ordinal));
        }

        // Keep the category order stable rather than path-segment order.
        string[] ordered = [LooseSpritesReason, ControllerReason, GlyphReason, CursorReason, ButtonsReason, MobileReason, SwitchReason, GamepadReason, StringsReason];
        return ordered.Where(reasons.Contains).ToArray();
    }

    /// <summary>Returns <see langword="true"/> when the path matches at least one Switch-asset heuristic.</summary>
    public static bool IsLikelySwitchSpecific(string relativePath) => GetMatchReasons(relativePath).Count > 0;

    /// <summary>
    /// Returns <see langword="true"/> when a path looks like a localized variant, such as
    /// <c>Strings/Strings.de-DE.xnb</c>, <c>Data/Objects.fr-FR.xnb</c> or <c>Localization/ru-RU/UI.xnb</c>.
    /// </summary>
    public static bool IsLocaleVariant(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        string[] segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (IsLocaleCode(segments[i], LocaleSegmentRegex()))
            {
                return true;
            }
        }

        string fileName = segments[^1];
        int extensionDot = fileName.LastIndexOf('.');
        string stem = extensionDot > 0 ? fileName[..extensionDot] : fileName;
        Match match = LocaleSuffixRegex().Match(stem);
        return match.Success && KnownLanguages.Contains(match.Groups["lang"].Value);
    }

    private static bool IsLocaleCode(string value, Regex regex)
    {
        Match match = regex.Match(value);
        return match.Success && KnownLanguages.Contains(match.Groups["lang"].Value);
    }

    private static string NormalizeToken(string value)
    {
        Span<char> buffer = value.Length <= 256 ? stackalloc char[value.Length] : new char[value.Length];
        int length = 0;
        foreach (char c in value)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                buffer[length++] = char.ToLowerInvariant(c);
            }
        }

        return new string(buffer[..length]);
    }

    private static void AddReason(List<string> reasons, string reason, bool matched)
    {
        if (matched && !reasons.Contains(reason))
        {
            reasons.Add(reason);
        }
    }
}
