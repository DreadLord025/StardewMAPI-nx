using System.Text;
using StardewMAPI.Nx.ContentReaders.Internal;

namespace StardewMAPI.Nx.ContentReaders;

/// <summary>
/// Generates <c>GeneratedContentReaders.g.cs</c> and <c>ContentReaders.csproj</c> from the distinct XNB reader-table
/// strings of a content scan. The generated <c>ContentReaders.dll</c> registers one creator per distinct reader string
/// with MonoGame's <c>ContentTypeReaderManager.AddTypeCreator</c> so XNB loading takes the <c>typeCreators</c> fast
/// path (no <c>Type.GetType</c>, no reflection constructors, no runtime generic construction).
/// </summary>
public static class ContentReadersGenerator
{
    /// <summary>Generator name recorded in reports and generated file headers.</summary>
    public const string GeneratorName = "StardewMAPI.Nx.ContentReaders";

    /// <summary>Generator version recorded in reports and generated file headers.</summary>
    public const string GeneratorVersion = "0.1.0";

    /// <summary>File name of the generated registration source.</summary>
    public const string SourceFileName = "GeneratedContentReaders.g.cs";

    /// <summary>File name of the generated project.</summary>
    public const string ProjectFileName = "ContentReaders.csproj";

    /// <summary>Default file name of the generation report.</summary>
    public const string ReportFileName = "content-readers.json";

    /// <summary>
    /// Returns whether <c>BakedTexture2DReader</c> can read a surface format (Color passes through; Dxt1/Dxt3/Dxt5 are
    /// decoded to Color). Font atlas textures in Stardew Valley content are Dxt3.
    /// </summary>
    private static bool IsDecodedTextureFormat(string formatName) => formatName.ToLowerInvariant() switch
    {
        "color" or "dxt1" or "dxt3" or "dxt5" => true,
        _ => false,
    };

    /// <summary>
    /// Maps every distinct reader string in <paramref name="options"/>, validates the referenced types against the
    /// reference assemblies, writes <c>GeneratedContentReaders.g.cs</c> and <c>ContentReaders.csproj</c> into
    /// <see cref="ContentReaderGenerationOptions.OutputDirectory"/> and returns the generation report.
    /// Unmapped reader strings are warnings (left to MonoGame's reflection fallback), not errors.
    /// </summary>
    /// <param name="options">The generation options.</param>
    /// <returns>The generation result; <see cref="ContentReadersGenerationResult.Errors"/> is non-empty when validation failed and nothing was written.</returns>
    public static ContentReadersGenerationResult Generate(ContentReaderGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();

        IReadOnlyList<string> readerStrings = options.ReaderStrings ?? [];
        if (readerStrings.Count == 0)
        {
            errors.Add("At least one XNB reader string is required.");
        }

        string? outputDirectory = TryGetFullPath(options.OutputDirectory, "Output directory", errors);
        string? monoGameAssembly = TryGetFullPath(options.MonoGameAssemblyPath, "MonoGame assembly path", errors);
        if (monoGameAssembly is not null && !File.Exists(monoGameAssembly))
        {
            errors.Add($"MonoGame assembly not found: {monoGameAssembly}");
        }

        if (string.IsNullOrWhiteSpace(options.TargetFramework) || !IsValidFrameworkToken(options.TargetFramework.Trim()))
        {
            errors.Add($"Invalid target framework token '{options.TargetFramework}'.");
        }

        if (string.IsNullOrWhiteSpace(options.AssemblyName) || !IsValidAssemblyName(options.AssemblyName.Trim()))
        {
            errors.Add($"Invalid assembly name '{options.AssemblyName}'.");
        }

        if (string.IsNullOrWhiteSpace(options.Namespace) || !IsValidNamespace(options.Namespace.Trim()))
        {
            errors.Add($"Invalid namespace '{options.Namespace}'.");
        }

        var referencePaths = new List<string>();
        var seenPaths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (monoGameAssembly is not null && File.Exists(monoGameAssembly) && seenPaths.Add(monoGameAssembly))
        {
            referencePaths.Add(monoGameAssembly);
        }

        foreach (string rawPath in options.ReferenceAssemblyPaths ?? [])
        {
            string? fullPath = TryGetFullPath(rawPath, "Reference assembly path", errors);
            if (fullPath is null)
            {
                continue;
            }

            if (!File.Exists(fullPath))
            {
                errors.Add($"Reference assembly not found: {fullPath}");
                continue;
            }

            if (seenPaths.Add(fullPath))
            {
                referencePaths.Add(fullPath);
            }
        }

        if (errors.Count > 0 || outputDirectory is null)
        {
            return new ContentReadersGenerationResult { Errors = errors };
        }

        using TypeCatalog catalog = TypeCatalog.Load(referencePaths, errors);
        if (errors.Count > 0)
        {
            return new ContentReadersGenerationResult { Errors = errors };
        }

        string namespaceName = options.Namespace.Trim();
        ContentReaderMapResult map = ContentReaderMapper.Map(readerStrings, catalog, namespaceName);
        var warnings = new List<string>(map.Warnings);

        if (map.RequiredBakedReaders.Contains("Texture2D") && options.TextureFormats is { Count: > 0 })
        {
            string[] unsupportedFormats = options.TextureFormats
                .Where(static entry => entry.Count > 0 && !IsDecodedTextureFormat(entry.Key))
                .Select(static entry => $"{entry.Key} ({entry.Count})")
                .ToArray();
            if (unsupportedFormats.Length > 0)
            {
                warnings.Add(
                    $"Content scan reports texture surface formats BakedTexture2DReader does not decode ({string.Join(", ", unsupportedFormats)}); BakedTexture2DReader supports SurfaceFormat.Color, Dxt1, Dxt3 and Dxt5.");
            }
        }

        var effectiveOptions = options with
        {
            OutputDirectory = outputDirectory,
            MonoGameAssemblyPath = monoGameAssembly!,
            TargetFramework = options.TargetFramework.Trim(),
            AssemblyName = options.AssemblyName.Trim(),
            Namespace = namespaceName,
        };

        string source = GeneratedSourceWriter.Write(map.Mappings, map.RequiredBakedReaders, effectiveOptions);
        string project = GeneratedProjectWriter.Write(effectiveOptions, referencePaths);
        string sourcePath = Path.Combine(outputDirectory, GeneratedContentReadersFiles.SourceFileName);
        string projectPath = Path.Combine(outputDirectory, GeneratedContentReadersFiles.ProjectFileName);
        try
        {
            Directory.CreateDirectory(outputDirectory);
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            File.WriteAllText(sourcePath, source, utf8);
            File.WriteAllText(projectPath, project, utf8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            errors.Add($"Failed to write generated files to '{outputDirectory}': {ex.Message}");
            return new ContentReadersGenerationResult { Errors = errors };
        }

        ContentReadersReport report = CreateReport(effectiveOptions, map, warnings, referencePaths, sourcePath, projectPath);
        return new ContentReadersGenerationResult
        {
            Errors = errors,
            Warnings = warnings,
            Report = report,
            Source = source,
            Project = project,
            SourcePath = sourcePath,
            ProjectPath = projectPath,
        };
    }

    private static ContentReadersReport CreateReport(
        ContentReaderGenerationOptions options,
        ContentReaderMapResult map,
        IReadOnlyList<string> warnings,
        IReadOnlyList<string> referencePaths,
        string sourcePath,
        string projectPath)
    {
        IReadOnlyList<ContentReaderMapping> mappings = map.Mappings;
        string[] distinctTypeNames = mappings.Select(static mapping => mapping.ReaderTypeName).Distinct(StringComparer.Ordinal).ToArray();
        int registered = mappings.Count(static mapping => mapping.Strategy is ContentReaderStrategy.MonoGameGenericReader or ContentReaderStrategy.BakedMonoGameReader or ContentReaderStrategy.DirectReader);
        int preRegistered = mappings.Count(static mapping => mapping.Strategy == ContentReaderStrategy.MonoGamePreRegistered);
        int unmapped = mappings.Count(static mapping => mapping.Strategy == ContentReaderStrategy.Unmapped);
        ContentReaderMapping[] unmappedMappings = mappings.Where(static mapping => mapping.Strategy == ContentReaderStrategy.Unmapped).ToArray();

        string[] mappedTypeNames = mappings
            .Where(static mapping => mapping.Strategy != ContentReaderStrategy.Unmapped)
            .Select(static mapping => mapping.ReaderTypeName)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        string[] unmappedTypeNames = unmappedMappings
            .Select(static mapping => mapping.ReaderTypeName)
            .Where(typeName => !mappedTypeNames.Contains(typeName, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        ContentReaderCountEntry[] strategyCounts = Enum.GetValues<ContentReaderStrategy>()
            .Select(strategy => new ContentReaderCountEntry(strategy.ToString(), mappings.Count(mapping => mapping.Strategy == strategy)))
            .ToArray();

        string[] keySamples = mappings
            .Where(static mapping => mapping.Strategy is ContentReaderStrategy.MonoGameGenericReader or ContentReaderStrategy.BakedMonoGameReader or ContentReaderStrategy.DirectReader)
            .Take(5)
            .Select(static mapping => mapping.ReaderString)
            .ToArray();

        return new ContentReadersReport
        {
            ContentRoot = options.ContentRoot,
            ReaderStringsTotal = mappings.Count,
            ReaderTypeNamesTotal = distinctTypeNames.Length,
            RegisteredReaderStrings = registered,
            PreRegisteredReaderStrings = preRegistered,
            MappedReaderStrings = registered + preRegistered,
            UnmappedReaderStrings = unmapped,
            MappedReaderTypeNames = mappedTypeNames.Length,
            UnmappedReaderTypeNames = unmappedTypeNames.Length,
            StrategyCounts = strategyCounts,
            Mappings = mappings,
            KeySamples = keySamples,
            Unmapped = unmappedMappings,
            Warnings = warnings,
            TargetFramework = options.TargetFramework,
            AssemblyName = options.AssemblyName,
            Namespace = options.Namespace,
            SourcePath = sourcePath,
            ProjectPath = projectPath,
            ReferencedAssemblies = GeneratedProjectWriter.GetReferenceNames(referencePaths),
        };
    }

    private static string? TryGetFullPath(string? path, string label, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            errors.Add($"{label} is required.");
            return null;
        }

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errors.Add($"Invalid {label.ToLowerInvariant()} '{path}': {ex.Message}");
            return null;
        }
    }

    private static bool IsValidFrameworkToken(string value) =>
        value.Length > 0 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+');

    private static bool IsValidAssemblyName(string value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        return value.Length > 0 && !value.Contains(Path.DirectorySeparatorChar) && !value.Contains(Path.AltDirectorySeparatorChar) && value.IndexOfAny(invalid) < 0;
    }

    private static bool IsValidNamespace(string value)
    {
        foreach (string segment in value.Split('.'))
        {
            if (segment.Length == 0 || !IsIdentifierStart(segment[0]) || !segment.Skip(1).All(IsIdentifierPart))
            {
                return false;
            }
        }

        return true;

        static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';
        static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';
    }
}
