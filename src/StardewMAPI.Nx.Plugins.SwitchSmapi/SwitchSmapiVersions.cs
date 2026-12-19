using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace StardewMAPI.Nx.Plugins.SwitchSmapi;

public sealed record SwitchSmapiVersionInfo
{
    public string? SwitchSmapiVersion { get; init; }

    public string? SwitchSmapiVersionSource { get; init; }

    public string? UpstreamSmapiVersion { get; init; }

    public string? UpstreamVersionSource { get; init; }

    public string? UpstreamCommit { get; init; }
}

internal static class SwitchSmapiVersions
{
    public static async Task<SwitchSmapiVersionInfo> DetectAsync(string root, CancellationToken ct)
    {
        var switchVersion = await DetectSwitchSmapiVersionAsync(root, ct).ConfigureAwait(false);
        var upstreamVersion = await DetectUpstreamVersionAsync(root, ct).ConfigureAwait(false);
        var upstreamCommit = await ReadFirstLineAsync(
            Path.Combine(root, "upstream", "SMAPI", ".upstream-commit"),
            ct).ConfigureAwait(false);

        return new SwitchSmapiVersionInfo
        {
            SwitchSmapiVersion = switchVersion.Version,
            SwitchSmapiVersionSource = switchVersion.Source,
            UpstreamSmapiVersion = upstreamVersion.Version,
            UpstreamVersionSource = upstreamVersion.Source,
            UpstreamCommit = upstreamCommit,
        };
    }

    public static async Task<string?> ReadCsprojVersionAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                16 * 1024,
                useAsync: true);
            var document = await XDocument.LoadAsync(stream, LoadOptions.None, ct).ConfigureAwait(false);
            var root = document.Root;
            if (root is null)
            {
                return null;
            }

            foreach (var propertyName in new[] { "Version", "AssemblyVersion", "FileVersion", "InformationalVersion" })
            {
                var value = root
                    .Descendants()
                    .FirstOrDefault(element => string.Equals(element.Name.LocalName, propertyName, StringComparison.Ordinal))
                    ?.Value
                    .Trim();
                var normalized = NormalizeVersion(value);
                if (normalized is not null)
                {
                    return normalized;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }

        return null;
    }

    private static async Task<(string? Version, string? Source)> DetectSwitchSmapiVersionAsync(string root, CancellationToken ct)
    {
        var csproj = Path.Combine(root, "src", "managed", "SwitchSMAPI", "SwitchSMAPI.csproj");
        var fromCsproj = await ReadCsprojVersionAsync(csproj, ct).ConfigureAwait(false);
        if (fromCsproj is not null)
        {
            return (fromCsproj, csproj);
        }

        var readme = Path.Combine(root, "README.md");
        var fromReadme = await FindVersionNearMarkerAsync(readme, ["SwitchSMAPI-", "Switch-SMAPI "], ct).ConfigureAwait(false);
        if (fromReadme is not null)
        {
            return (fromReadme, readme);
        }

        return (null, null);
    }

    private static async Task<(string? Version, string? Source)> DetectUpstreamVersionAsync(string root, CancellationToken ct)
    {
        var upstreamReadme = Path.Combine(root, "upstream", "README.md");
        var fromUpstreamReadme = await FindVersionAfterMarkerAsync(upstreamReadme, "Upstream tag:", ct).ConfigureAwait(false);
        if (fromUpstreamReadme is not null)
        {
            return (fromUpstreamReadme, upstreamReadme);
        }

        var rootReadme = Path.Combine(root, "README.md");
        var fromRootReadme = await FindVersionAfterMarkerAsync(rootReadme, "upstream SMAPI", ct).ConfigureAwait(false);
        if (fromRootReadme is not null)
        {
            return (fromRootReadme, rootReadme);
        }

        var compatCsproj = Path.Combine(root, "src", "compat", "StardewModdingAPI", "StardewModdingAPI.csproj");
        var fromCompat = await ReadCsprojVersionAsync(compatCsproj, ct).ConfigureAwait(false);
        if (fromCompat is not null)
        {
            return (fromCompat, compatCsproj);
        }

        var coreInterfacesCsproj = Path.Combine(root, "src", "compat", "SMAPI.Toolkit.CoreInterfaces", "SMAPI.Toolkit.CoreInterfaces.csproj");
        var fromCoreInterfaces = await ReadCsprojVersionAsync(coreInterfacesCsproj, ct).ConfigureAwait(false);
        if (fromCoreInterfaces is not null)
        {
            return (fromCoreInterfaces, coreInterfacesCsproj);
        }

        return (null, null);
    }

    private static async Task<string?> FindVersionAfterMarkerAsync(string path, string marker, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                8 * 1024,
                useAsync: true);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                var markerIndex = line.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (markerIndex < 0)
                {
                    continue;
                }

                var version = ExtractVersionToken(line[(markerIndex + marker.Length)..]);
                if (version is not null)
                {
                    return version;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static async Task<string?> FindVersionNearMarkerAsync(
        string path,
        IReadOnlyList<string> markers,
        CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                8 * 1024,
                useAsync: true);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                foreach (var marker in markers)
                {
                    var markerIndex = line.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                    if (markerIndex < 0)
                    {
                        continue;
                    }

                    var version = ExtractVersionToken(line[(markerIndex + marker.Length)..]);
                    if (version is not null)
                    {
                        return version;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static async Task<string?> ReadFirstLineAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                4 * 1024,
                useAsync: true);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                var trimmed = line.Trim();
                if (trimmed.Length > 0)
                {
                    return trimmed;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    public static string? NormalizeVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > 1 && (trimmed[0] == 'v' || trimmed[0] == 'V') && char.IsAsciiDigit(trimmed[1]))
        {
            trimmed = trimmed[1..];
        }

        var plusIndex = trimmed.IndexOf('+', StringComparison.Ordinal);
        if (plusIndex > 0)
        {
            trimmed = trimmed[..plusIndex];
        }

        var parts = trimmed.Split('.');
        if (parts.Length == 4 && parts.All(static part => part.Length > 0 && part.All(char.IsAsciiDigit)))
        {
            return $"{parts[0]}.{parts[1]}.{parts[2]}";
        }

        return trimmed;
    }

    private static string? ExtractVersionToken(string text)
    {
        for (var start = 0; start < text.Length; start++)
        {
            if (!char.IsAsciiDigit(text[start]))
            {
                continue;
            }

            var end = start;
            while (end < text.Length && IsVersionCharacter(text[end]))
            {
                end++;
            }

            var token = text[start..end].TrimEnd('.', '-', '+');
            if (token.Contains('.', StringComparison.Ordinal) && token.Length >= 3)
            {
                return token;
            }
        }

        return null;
    }

    private static bool IsVersionCharacter(char value) =>
        char.IsAsciiLetterOrDigit(value) || value is '.' or '-' or '+';
}
