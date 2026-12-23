using System.Globalization;

namespace StardewMAPI.Nx.Core;

/// <summary>
/// A SemVer 2.0 version. Three numeric parts plus optional prerelease and build metadata are standard;
/// a two-part major.minor version (patch 0) is accepted for SMAPI compatibility, and a fourth numeric
/// part is tolerated with a warning for SMAPI compatibility.
/// </summary>
public readonly struct SemanticVersion : IComparable<SemanticVersion>, IComparable, IEquatable<SemanticVersion>
{
    public SemanticVersion(
        int major,
        int minor,
        int patch,
        string? prerelease = null,
        string? buildMetadata = null,
        int revision = 0)
    {
        if (major < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(major));
        }

        if (minor < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minor));
        }

        if (patch < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(patch));
        }

        if (revision < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(revision));
        }

        Major = major;
        Minor = minor;
        Patch = patch;
        Revision = revision;
        Prerelease = string.IsNullOrEmpty(prerelease) ? null : prerelease;
        BuildMetadata = string.IsNullOrEmpty(buildMetadata) ? null : buildMetadata;
    }

    public int Major { get; }

    public int Minor { get; }

    public int Patch { get; }

    /// <summary>The optional non-standard fourth numeric part (0 when omitted).</summary>
    public int Revision { get; }

    public string? Prerelease { get; }

    public string? BuildMetadata { get; }

    public static SemanticVersion Parse(string value)
    {
        if (!TryParseDetailed(value, out var version, out _, out var error))
        {
            throw new FormatException(error ?? $"Invalid semantic version '{value}'.");
        }

        return version;
    }

    public static bool TryParse(string? value, out SemanticVersion version)
        => TryParse(value, out version, out _);

    public static bool TryParse(string? value, out SemanticVersion version, out string? warning)
        => TryParseDetailed(value, out version, out warning, out _);

    internal static bool TryParseDetailed(
        string? value,
        out SemanticVersion version,
        out string? warning,
        out string? error)
    {
        version = default;
        warning = null;
        error = null;

        if (string.IsNullOrWhiteSpace(value))
        {
            error = "Version is empty.";
            return false;
        }

        var text = value.Trim();

        if (text.Length > 1 && (text[0] == 'v' || text[0] == 'V') && char.IsAsciiDigit(text[1]))
        {
            text = text[1..];
            warning = "Version uses a leading 'v', which is non-standard.";
        }

        string? build = null;
        var plusIndex = text.IndexOf('+');
        if (plusIndex >= 0)
        {
            build = text[(plusIndex + 1)..];
            text = text[..plusIndex];
            if (!IsValidBuildMetadata(build))
            {
                error = "Build metadata is invalid.";
                return false;
            }
        }

        string? prerelease = null;
        var dashIndex = text.IndexOf('-');
        if (dashIndex >= 0)
        {
            prerelease = text[(dashIndex + 1)..];
            text = text[..dashIndex];
            if (!IsValidPrerelease(prerelease))
            {
                error = "Prerelease identifier is invalid.";
                return false;
            }
        }

        // SMAPI's SemanticVersionReader accepts "<major>.<minor>" (patch is optional) and a non-standard fourth
        // numeric part; match that so real-world manifests like Version "7.3" or MinimumApiVersion "4.1" parse.
        var parts = text.Split('.');
        if (parts.Length is < 2 or > 4)
        {
            error = "Version must contain 2 to 4 numeric parts (SMAPI accepts major.minor with patch 0).";
            return false;
        }

        if (!TryParseCorePart(parts[0], out var major, out error) ||
            !TryParseCorePart(parts[1], out var minor, out error))
        {
            return false;
        }

        var patch = 0;
        if (parts.Length >= 3 && !TryParseCorePart(parts[2], out patch, out error))
        {
            return false;
        }

        var revision = 0;
        if (parts.Length == 4)
        {
            if (!TryParseCorePart(parts[3], out revision, out error))
            {
                return false;
            }

            const string fourPartWarning = "Version has 4 numeric parts, which is non-standard for SemVer 2.0.";
            warning = warning is null ? fourPartWarning : warning + " " + fourPartWarning;
        }

        version = new SemanticVersion(major, minor, patch, prerelease, build, revision);
        return true;
    }

    public int CompareTo(SemanticVersion other)
    {
        var result = Major.CompareTo(other.Major);
        if (result != 0)
        {
            return result;
        }

        result = Minor.CompareTo(other.Minor);
        if (result != 0)
        {
            return result;
        }

        result = Patch.CompareTo(other.Patch);
        if (result != 0)
        {
            return result;
        }

        result = Revision.CompareTo(other.Revision);
        if (result != 0)
        {
            return result;
        }

        if (Prerelease is null && other.Prerelease is null)
        {
            return 0;
        }

        if (Prerelease is null)
        {
            return 1;
        }

        if (other.Prerelease is null)
        {
            return -1;
        }

        return ComparePrerelease(Prerelease, other.Prerelease);
    }

    public int CompareTo(object? obj)
    {
        if (obj is null)
        {
            return 1;
        }

        if (obj is SemanticVersion other)
        {
            return CompareTo(other);
        }

        throw new ArgumentException($"Object must be of type {nameof(SemanticVersion)}.", nameof(obj));
    }

    public bool Equals(SemanticVersion other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is SemanticVersion other && Equals(other);

    public override int GetHashCode()
    {
        // Build metadata is intentionally excluded because SemVer precedence ignores it.
        var hash = new HashCode();
        hash.Add(Major);
        hash.Add(Minor);
        hash.Add(Patch);
        hash.Add(Revision);
        hash.Add(Prerelease, StringComparer.Ordinal);
        return hash.ToHashCode();
    }

    public override string ToString()
    {
        var core = Revision != 0
            ? $"{Major}.{Minor}.{Patch}.{Revision}"
            : $"{Major}.{Minor}.{Patch}";

        if (Prerelease is not null)
        {
            core += "-" + Prerelease;
        }

        if (BuildMetadata is not null)
        {
            core += "+" + BuildMetadata;
        }

        return core;
    }

    public static bool operator ==(SemanticVersion left, SemanticVersion right) => left.Equals(right);

    public static bool operator !=(SemanticVersion left, SemanticVersion right) => !left.Equals(right);

    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;

    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;

    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;

    private static bool TryParseCorePart(string part, out int value, out string? error)
    {
        value = 0;
        error = null;

        if (part.Length == 0)
        {
            error = "Version part is empty.";
            return false;
        }

        if (part.Length > 1 && part[0] == '0')
        {
            error = $"Version part '{part}' must not have leading zeros.";
            return false;
        }

        foreach (var ch in part)
        {
            if (!char.IsAsciiDigit(ch))
            {
                error = $"Version part '{part}' is not numeric.";
                return false;
            }
        }

        if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            error = $"Version part '{part}' is too large.";
            return false;
        }

        return true;
    }

    private static bool IsValidPrerelease(string prerelease)
    {
        if (prerelease.Length == 0)
        {
            return false;
        }

        var identifiers = prerelease.Split('.');
        foreach (var identifier in identifiers)
        {
            if (identifier.Length == 0)
            {
                return false;
            }

            var allDigits = true;
            foreach (var ch in identifier)
            {
                if (!IsIdentifierChar(ch))
                {
                    return false;
                }

                if (!char.IsAsciiDigit(ch))
                {
                    allDigits = false;
                }
            }

            if (allDigits && identifier.Length > 1 && identifier[0] == '0')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidBuildMetadata(string build)
    {
        if (build.Length == 0)
        {
            return false;
        }

        var identifiers = build.Split('.');
        foreach (var identifier in identifiers)
        {
            if (identifier.Length == 0)
            {
                return false;
            }

            foreach (var ch in identifier)
            {
                if (!IsIdentifierChar(ch))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsIdentifierChar(char ch)
        => char.IsAsciiLetterOrDigit(ch) || ch == '-';

    private static int ComparePrerelease(string left, string right)
    {
        var leftIdentifiers = left.Split('.');
        var rightIdentifiers = right.Split('.');
        var count = Math.Min(leftIdentifiers.Length, rightIdentifiers.Length);

        for (var i = 0; i < count; i++)
        {
            var result = CompareIdentifier(leftIdentifiers[i], rightIdentifiers[i]);
            if (result != 0)
            {
                return result;
            }
        }

        return leftIdentifiers.Length.CompareTo(rightIdentifiers.Length);
    }

    private static int CompareIdentifier(string left, string right)
    {
        var leftIsNumeric = IsNumeric(left);
        var rightIsNumeric = IsNumeric(right);

        if (leftIsNumeric && rightIsNumeric)
        {
            return CompareNumericIdentifiers(left, right);
        }

        if (leftIsNumeric)
        {
            return -1;
        }

        if (rightIsNumeric)
        {
            return 1;
        }

        return string.CompareOrdinal(left, right);
    }

    private static bool IsNumeric(string identifier)
    {
        foreach (var ch in identifier)
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        return identifier.Length > 0;
    }

    private static int CompareNumericIdentifiers(string left, string right)
    {
        var leftTrimmed = left.TrimStart('0');
        var rightTrimmed = right.TrimStart('0');

        var lengthResult = leftTrimmed.Length.CompareTo(rightTrimmed.Length);
        if (lengthResult != 0)
        {
            return lengthResult;
        }

        return string.CompareOrdinal(leftTrimmed, rightTrimmed);
    }
}

/// <summary>
/// Compares semantic versions, optionally parsing version strings. Invalid strings sort before valid
/// versions and fall back to ordinal comparison when both are invalid.
/// </summary>
public sealed class SemanticVersionComparer : IComparer<SemanticVersion>, IComparer<string?>
{
    public static SemanticVersionComparer Instance { get; } = new();

    private SemanticVersionComparer()
    {
    }

    public int Compare(SemanticVersion x, SemanticVersion y) => x.CompareTo(y);

    public int Compare(string? x, string? y)
    {
        var xParsed = SemanticVersion.TryParse(x, out var xVersion);
        var yParsed = SemanticVersion.TryParse(y, out var yVersion);

        if (xParsed && yParsed)
        {
            return xVersion.CompareTo(yVersion);
        }

        if (xParsed)
        {
            return 1;
        }

        if (yParsed)
        {
            return -1;
        }

        return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
    }
}
