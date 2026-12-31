using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Core;

/// <summary>
/// Parses and validates SMAPI <c>manifest.json</c> files using System.Text.Json. Property names are
/// matched case-insensitively; comments and trailing commas are tolerated.
/// </summary>
public static class ModManifestParser
{
    /// <summary>Maximum accepted manifest file size; larger files are rejected before parsing.</summary>
    public const int MaxManifestBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static ManifestParseResult Parse(string json, string? sourceName = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return ManifestParseResult.Failed(FormatSource("Manifest is empty.", sourceName));
        }

        try
        {
            using var document = JsonDocument.Parse(json, DocumentOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ManifestParseResult.Failed(FormatSource("Manifest must be a JSON object.", sourceName));
            }
        }
        catch (JsonException ex)
        {
            return ManifestParseResult.Failed(FormatSource($"Invalid manifest JSON: {ex.Message}", sourceName));
        }

        ManifestDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ManifestDto>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            return ManifestParseResult.Failed(FormatSource($"Invalid manifest JSON: {ex.Message}", sourceName));
        }

        if (dto is null)
        {
            return ManifestParseResult.Failed(FormatSource("Manifest must be a JSON object.", sourceName));
        }

        return Validate(dto);
    }

    public static ManifestParseResult ParseFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return ManifestParseResult.Failed("Manifest path is required.");
        }

        try
        {
            var json = ReadManifestText(path);
            return Parse(json, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return ManifestParseResult.Failed($"Could not read manifest '{path}': {ex.Message}");
        }
    }

    public static async Task<ManifestParseResult> ParseFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return ManifestParseResult.Failed("Manifest path is required.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var json = await ReadManifestTextAsync(path, cancellationToken).ConfigureAwait(false);
            return Parse(json, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return ManifestParseResult.Failed($"Could not read manifest '{path}': {ex.Message}");
        }
    }

    private static long EnsureRegularManifestFile(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).LinkTarget is not null)
        {
            throw new IOException($"Manifest '{path}' is a symbolic link or reparse point and cannot be read.");
        }

        if ((attributes & FileAttributes.Directory) != 0)
        {
            throw new IOException($"Manifest '{path}' is a directory, not a regular file.");
        }

        long length = new FileInfo(path).Length;
        if (length > MaxManifestBytes)
        {
            throw new IOException($"Manifest '{path}' is {length} bytes, which exceeds the {MaxManifestBytes}-byte manifest size limit.");
        }

        return length;
    }

    private static string ReadManifestText(string path)
    {
        long length = EnsureRegularManifestFile(path);
        if (length == 0)
        {
            // Also avoids blocking on zero-length special files (e.g. FIFOs) on Unix.
            return string.Empty;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        if (stream.Length > MaxManifestBytes)
        {
            throw new IOException($"Manifest '{path}' is {stream.Length} bytes, which exceeds the {MaxManifestBytes}-byte manifest size limit.");
        }

        using var buffer = new MemoryStream(4096);
        byte[] chunk = new byte[8192];
        long total = 0;
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            total += read;
            if (total > MaxManifestBytes)
            {
                throw new IOException($"Manifest '{path}' exceeds the {MaxManifestBytes}-byte manifest size limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static async Task<string> ReadManifestTextAsync(string path, CancellationToken cancellationToken)
    {
        long length = EnsureRegularManifestFile(path);
        if (length == 0)
        {
            // Also avoids blocking on zero-length special files (e.g. FIFOs) on Unix.
            return string.Empty;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaxManifestBytes)
        {
            throw new IOException($"Manifest '{path}' is {stream.Length} bytes, which exceeds the {MaxManifestBytes}-byte manifest size limit.");
        }

        using var buffer = new MemoryStream(4096);
        byte[] chunk = new byte[8192];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxManifestBytes)
            {
                throw new IOException($"Manifest '{path}' exceeds the {MaxManifestBytes}-byte manifest size limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static ManifestParseResult Validate(ManifestDto dto)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        var name = dto.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add("The 'Name' field is required.");
            name = null;
        }

        var author = dto.Author?.Trim() ?? string.Empty; // SMAPI only requires Name, Version and UniqueID.

        var uniqueId = dto.UniqueID?.Trim();
        ValidateUniqueId(uniqueId, "UniqueID", errors);

        var (version, parsedVersion) = ParseRequiredVersion(dto.Version, "Version", errors, warnings);
        var (minApiVersion, parsedMinApiVersion) = ParseOptionalVersion(dto.MinimumApiVersion, "MinimumApiVersion", errors, warnings);
        var (minGameVersion, parsedMinGameVersion) = ParseOptionalVersion(dto.MinimumGameVersion, "MinimumGameVersion", errors, warnings);

        var entryDll = string.IsNullOrWhiteSpace(dto.EntryDll) ? null : dto.EntryDll.Trim();
        if (entryDll is not null && !IsValidEntryDllFileName(entryDll))
        {
            errors.Add("The 'EntryDll' field must be a file name inside the mod folder (no directory separators or invalid filename characters).");
        }

        ContentPackFor? contentPackFor = null;
        var hasContentPackFor = dto.ContentPackFor is not null;
        if (dto.ContentPackFor is not null)
        {
            var contentPackId = dto.ContentPackFor.UniqueID?.Trim();
            ValidateUniqueId(contentPackId, "ContentPackFor.UniqueID", errors);
            var (contentMinVersion, parsedContentMinVersion) = ParseOptionalVersion(
                dto.ContentPackFor.MinimumVersion,
                "ContentPackFor.MinimumVersion",
                errors,
                warnings);

            contentPackFor = new ContentPackFor
            {
                UniqueID = contentPackId ?? string.Empty,
                MinimumVersion = contentMinVersion,
                ParsedMinimumVersion = parsedContentMinVersion,
            };
        }

        if (entryDll is null && !hasContentPackFor)
        {
            errors.Add("Manifest must specify either 'EntryDll' (a source mod) or 'ContentPackFor' (a content pack).");
        }
        else if (entryDll is not null && hasContentPackFor)
        {
            errors.Add("Manifest cannot specify both 'EntryDll' and 'ContentPackFor'.");
        }

        var dependencies = new List<ModDependency>();
        if (dto.Dependencies is not null)
        {
            var seenDependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < dto.Dependencies.Count; i++)
            {
                var dependencyDto = dto.Dependencies[i];
                var prefix = $"Dependencies[{i}]";
                if (dependencyDto is null)
                {
                    errors.Add($"The '{prefix}' entry must be an object.");
                    continue;
                }

                var dependencyId = dependencyDto.UniqueID?.Trim();
                if (string.IsNullOrWhiteSpace(dependencyId))
                {
                    errors.Add($"The '{prefix}.UniqueID' field is required.");
                    dependencyId = string.Empty;
                }
                else if (ContainsWhitespaceOrComma(dependencyId))
                {
                    errors.Add($"The '{prefix}.UniqueID' field can't contain whitespace or commas.");
                }
                else if (!IsValidSlug(dependencyId))
                {
                    errors.Add($"The '{prefix}.UniqueID' field is invalid (IDs must only contain letters, numbers, underscores, periods, or hyphens).");
                }

                var (dependencyMinVersion, parsedDependencyMinVersion) = ParseOptionalVersion(
                    dependencyDto.MinimumVersion,
                    $"{prefix}.MinimumVersion",
                    errors,
                    warnings);

                if (dependencyId.Length > 0 && !seenDependencies.Add(dependencyId))
                {
                    warnings.Add($"Dependency '{dependencyId}' is listed more than once.");
                }

                dependencies.Add(new ModDependency
                {
                    UniqueID = dependencyId,
                    MinimumVersion = dependencyMinVersion,
                    ParsedMinimumVersion = parsedDependencyMinVersion,
                    IsRequired = dependencyDto.IsRequired ?? true,
                    ExtraFields = CopyExtraFields(dependencyDto.ExtraFields),
                });
            }
        }

        var updateKeys = new List<string>();
        if (dto.UpdateKeys is not null)
        {
            foreach (var rawKey in dto.UpdateKeys)
            {
                if (string.IsNullOrWhiteSpace(rawKey))
                {
                    warnings.Add("The 'UpdateKeys' field contains an empty entry, which was ignored.");
                    continue;
                }

                updateKeys.Add(rawKey.Trim());
            }
        }

        if (errors.Count > 0)
        {
            return new ManifestParseResult
            {
                Manifest = null,
                Errors = errors,
                Warnings = warnings,
            };
        }

        var manifest = new ModManifest
        {
            Name = name!,
            Author = author,
            Version = version,
            ParsedVersion = parsedVersion,
            Description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description.Trim(),
            UniqueID = uniqueId!,
            EntryDll = entryDll,
            MinimumApiVersion = minApiVersion,
            ParsedMinimumApiVersion = parsedMinApiVersion,
            MinimumGameVersion = minGameVersion,
            ParsedMinimumGameVersion = parsedMinGameVersion,
            ContentPackFor = contentPackFor,
            Dependencies = dependencies,
            UpdateKeys = updateKeys,
            ExtraFields = CopyExtraFields(dto.ExtraFields),
        };

        return new ManifestParseResult
        {
            Manifest = manifest,
            Errors = [],
            Warnings = warnings,
        };
    }

    private static (string Raw, SemanticVersion Parsed) ParseRequiredVersion(
        string? rawValue,
        string fieldName,
        List<string> errors,
        List<string> warnings)
    {
        var text = rawValue?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            errors.Add($"The '{fieldName}' field is required.");
            return (string.Empty, default);
        }

        if (!SemanticVersion.TryParseDetailed(text, out var parsed, out var warning, out var error))
        {
            errors.Add($"The '{fieldName}' field is not a valid semantic version: {error}");
            return (text, default);
        }

        if (warning is not null)
        {
            warnings.Add($"{fieldName} '{text}': {warning}");
        }

        // SMAPI's ManifestValidator treats a 0.0.0 version (including 0.0 / 0.0.0.0 normalized) as a missing field.
        if (parsed.ToString() == "0.0.0")
        {
            errors.Add($"The '{fieldName}' field is required (version 0.0.0 is treated as missing by SMAPI).");
        }

        return (text, parsed);
    }

    private static (string? Raw, SemanticVersion? Parsed) ParseOptionalVersion(
        string? rawValue,
        string fieldName,
        List<string> errors,
        List<string> warnings)
    {
        if (rawValue is null)
        {
            return (null, null);
        }

        var text = rawValue.Trim();
        if (text.Length == 0)
        {
            errors.Add($"The '{fieldName}' field is not a valid semantic version: Version is empty.");
            return (rawValue, null);
        }

        if (!SemanticVersion.TryParseDetailed(text, out var parsed, out var warning, out var error))
        {
            errors.Add($"The '{fieldName}' field is not a valid semantic version: {error}");
            return (text, null);
        }

        if (warning is not null)
        {
            warnings.Add($"{fieldName} '{text}': {warning}");
        }

        return (text, parsed);
    }

    private static void ValidateUniqueId(string? value, string fieldName, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"The '{fieldName}' field is required.");
            return;
        }

        if (ContainsWhitespaceOrComma(value))
        {
            errors.Add($"The '{fieldName}' field can't contain whitespace or commas.");
        }
        else if (!IsValidSlug(value))
        {
            errors.Add($"The '{fieldName}' field is invalid (IDs must only contain letters, numbers, underscores, periods, or hyphens).");
        }
    }

    /// <summary>Matches SMAPI's <c>PathUtilities.IsSlug</c>: letters, digits, underscore, period, hyphen.</summary>
    internal static bool IsValidSlug(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        foreach (char ch in value)
        {
            if (!char.IsLetterOrDigit(ch) && ch is not ('_' or '.' or '-'))
                return false;
        }

        return true;
    }

    private static bool IsValidEntryDllFileName(string entryDll)
    {
        if (entryDll.Contains('/') || entryDll.Contains('\\') || entryDll is "." or "..")
            return false;
        foreach (char ch in entryDll)
        {
            if (ch == '\0' || Path.GetInvalidFileNameChars().Contains(ch))
                return false;
        }

        return true;
    }

    private static bool ContainsWhitespaceOrComma(string value)
    {
        foreach (var ch in value)
        {
            if (char.IsWhiteSpace(ch) || ch == ',')
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyDictionary<string, JsonElement> CopyExtraFields(Dictionary<string, JsonElement>? source)
    {
        if (source is null || source.Count == 0)
        {
            return ModDependency.EmptyExtraFields;
        }

        return new ReadOnlyDictionary<string, JsonElement>(
            new Dictionary<string, JsonElement>(source, StringComparer.Ordinal));
    }

    private static string FormatSource(string message, string? sourceName)
        => string.IsNullOrWhiteSpace(sourceName) ? message : $"{message} ({sourceName})";

    private sealed class ManifestDto
    {
        public string? Name { get; set; }

        public string? Author { get; set; }

        public string? Version { get; set; }

        public string? Description { get; set; }

        public string? UniqueID { get; set; }

        public string? EntryDll { get; set; }

        public string? MinimumApiVersion { get; set; }

        public string? MinimumGameVersion { get; set; }

        public ContentPackForDto? ContentPackFor { get; set; }

        public List<DependencyDto?>? Dependencies { get; set; }

        public List<string?>? UpdateKeys { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtraFields { get; set; }
    }

    private sealed class ContentPackForDto
    {
        public string? UniqueID { get; set; }

        public string? MinimumVersion { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtraFields { get; set; }
    }

    private sealed class DependencyDto
    {
        public string? UniqueID { get; set; }

        public string? MinimumVersion { get; set; }

        public bool? IsRequired { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtraFields { get; set; }
    }
}
