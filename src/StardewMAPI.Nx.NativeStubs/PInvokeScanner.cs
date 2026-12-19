using System.Diagnostics;
using System.Reflection;
using System.Text;
using Mono.Cecil;

namespace StardewMAPI.Nx.NativeStubs;

/// <summary>
/// Scans managed assemblies for <c>DllImport</c> (<c>PInvokeInfo</c>) declarations without executing or resolving them.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ScanDirectory"/> enumerates top-level <c>*.dll</c> files in deterministic file-name order. Files without a
/// PE CLI metadata header are recorded as skipped (<c>not-managed</c>) and never fail the scan. In a self-contained
/// desktop game publish, managed .NET runtime assemblies listed as <c>runtime</c> assets of the
/// <c>Microsoft.NETCore.App</c> runtime pack in a <c>*.deps.json</c> manifest are skipped as
/// <c>dotnet-runtime-assembly</c> unless <see cref="PInvokeScanOptions.IncludeRuntimeAssemblies"/> is set.
/// </para>
/// <para>All returned collections are sorted ordinally so identical inputs produce identical reports.</para>
/// </remarks>
public static class PInvokeScanner
{
    /// <summary>Scans a game directory for P/Invoke imports and classifies them under the configured policy.</summary>
    /// <param name="gameDirectory">Directory containing the game's <c>*.dll</c> files (read-only access).</param>
    /// <param name="options">Scan options; defaults are used when <see langword="null"/>.</param>
    /// <returns>The scan report.</returns>
    /// <exception cref="ArgumentException"><paramref name="gameDirectory"/> is blank.</exception>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    public static PInvokeScanReport ScanDirectory(string gameDirectory, PInvokeScanOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        options ??= new PInvokeScanOptions();

        string fullDirectory = Path.GetFullPath(gameDirectory);
        if (!Directory.Exists(fullDirectory))
        {
            throw new DirectoryNotFoundException($"Game directory not found: '{fullDirectory}'.");
        }

        long started = Stopwatch.GetTimestamp();
        DateTimeOffset scannedAtUtc = DateTimeOffset.UtcNow;

        string[] dllFiles = [.. Directory.GetFiles(fullDirectory, "*.dll", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)];
        string[] depsFiles = [.. Directory.GetFiles(fullDirectory, "*.deps.json", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)];

        RuntimeManifestResult runtimeManifest = options.IncludeRuntimeAssemblies
            ? new RuntimeManifestResult(new HashSet<string>(StringComparer.OrdinalIgnoreCase), [])
            : RuntimeAssemblyManifest.Read(depsFiles);
        IReadOnlySet<string> runtimeFileNames = runtimeManifest.RuntimeAssemblyFileNames;

        var assemblies = new List<PInvokeScannedAssembly>();
        var skipped = new List<PInvokeSkippedFile>();
        var imports = new List<PInvokeImport>();
        var fileWarnings = new List<PInvokeWarning>();
        foreach ((string fileName, string message) in runtimeManifest.Problems)
        {
            fileWarnings.Add(new PInvokeWarning(
                PInvokeWarningKind.RuntimeManifest,
                fileName,
                null,
                $"Runtime manifest '{fileName}' could not be used: {message}"));
        }

        foreach (string path in dllFiles)
        {
            string fileName = Path.GetFileName(path);
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add(new PInvokeSkippedFile(fileName, "unreadable"));
                continue;
            }

            if (!PeImageInspector.HasCliMetadata(bytes))
            {
                skipped.Add(new PInvokeSkippedFile(fileName, "not-managed"));
                continue;
            }

            if (runtimeFileNames.Contains(fileName))
            {
                skipped.Add(new PInvokeSkippedFile(fileName, "dotnet-runtime-assembly"));
                continue;
            }

            ScannedAssemblyData data = ReadAssembly(bytes, fileName);
            if (data.Assembly is null)
            {
                skipped.Add(new PInvokeSkippedFile(fileName, "invalid-managed-image"));
                fileWarnings.Add(new PInvokeWarning(
                    PInvokeWarningKind.InvalidManagedImage,
                    fileName,
                    null,
                    $"File has a CLI header but could not be read as a managed assembly: {data.Error}"));
                continue;
            }

            assemblies.Add(data.Assembly);
            imports.AddRange(data.Imports);
        }

        return BuildReport(fullDirectory, dllFiles.Length, scannedAtUtc, started, options.Policy, assemblies, skipped, imports, fileWarnings);
    }

    /// <summary>
    /// Scans an explicit list of assembly paths (no directory enumeration and no runtime-manifest exclusion).
    /// Non-managed files are recorded as skipped and never fail the scan.
    /// </summary>
    /// <param name="assemblyPaths">Assembly file paths to inspect in the given order.</param>
    /// <param name="options">Scan options; defaults are used when <see langword="null"/>.</param>
    /// <returns>The scan report with <see cref="PInvokeScanReport.GameDirectory"/> set to <see langword="null"/>.</returns>
    public static PInvokeScanReport ScanAssemblies(IEnumerable<string> assemblyPaths, PInvokeScanOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);
        options ??= new PInvokeScanOptions();

        long started = Stopwatch.GetTimestamp();
        DateTimeOffset scannedAtUtc = DateTimeOffset.UtcNow;

        string[] paths = [.. assemblyPaths];
        var assemblies = new List<PInvokeScannedAssembly>();
        var skipped = new List<PInvokeSkippedFile>();
        var imports = new List<PInvokeImport>();
        var fileWarnings = new List<PInvokeWarning>();

        foreach (string rawPath in paths)
        {
            string path = Path.GetFullPath(rawPath);
            string fileName = Path.GetFileName(path);
            if (!File.Exists(path))
            {
                skipped.Add(new PInvokeSkippedFile(fileName, "missing"));
                continue;
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add(new PInvokeSkippedFile(fileName, "unreadable"));
                continue;
            }

            if (!PeImageInspector.HasCliMetadata(bytes))
            {
                skipped.Add(new PInvokeSkippedFile(fileName, "not-managed"));
                continue;
            }

            ScannedAssemblyData data = ReadAssembly(bytes, fileName);
            if (data.Assembly is null)
            {
                skipped.Add(new PInvokeSkippedFile(fileName, "invalid-managed-image"));
                fileWarnings.Add(new PInvokeWarning(
                    PInvokeWarningKind.InvalidManagedImage,
                    fileName,
                    null,
                    $"File has a CLI header but could not be read as a managed assembly: {data.Error}"));
                continue;
            }

            assemblies.Add(data.Assembly);
            imports.AddRange(data.Imports);
        }

        return BuildReport(null, paths.Length, scannedAtUtc, started, options.Policy, assemblies, skipped, imports, fileWarnings);
    }

    private static PInvokeScanReport BuildReport(
        string? gameDirectory,
        int dllFiles,
        DateTimeOffset scannedAtUtc,
        long startedTimestamp,
        PInvokePolicy policy,
        IReadOnlyList<PInvokeScannedAssembly> assemblies,
        IReadOnlyList<PInvokeSkippedFile> skipped,
        IReadOnlyList<PInvokeImport> imports,
        IReadOnlyList<PInvokeWarning> fileWarnings)
    {
        PInvokeAnalysis analysis = PInvokeAnalyzer.Analyze(imports, policy, includeRealLibrarySymbols: false);
        IReadOnlyList<PInvokeWarning> warnings = PInvokeAnalyzer.SortWarnings(analysis.Warnings.Concat(fileWarnings));
        PInvokeReportCounts counts = PInvokeReportComposer.CreateCounts(
            dllFiles,
            assemblies.Count,
            skipped.Count,
            PInvokeReportComposer.CountSkipped(skipped, "not-managed"),
            PInvokeReportComposer.CountSkipped(skipped, "dotnet-runtime-assembly"),
            analysis,
            warnings.Count);
        double durationMs = Math.Round(Stopwatch.GetElapsedTime(startedTimestamp).TotalMilliseconds, 3);

        return new PInvokeScanReport(
            gameDirectory,
            scannedAtUtc,
            durationMs,
            policy,
            counts,
            assemblies,
            skipped,
            analysis.Libraries,
            analysis.Collisions,
            warnings,
            analysis.SpecialSymbols);
    }

    private static ScannedAssemblyData ReadAssembly(byte[] bytes, string fileName)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(stream, new ReaderParameters
            {
                ReadingMode = ReadingMode.Deferred,
                ReadSymbols = false,
            });

            var imports = new List<PInvokeImport>();
            var libraries = new HashSet<string>(StringComparer.Ordinal);
            var uniqueSymbols = new HashSet<string>(StringComparer.Ordinal);
            string assemblyName = assembly.Name.Name;

            foreach (ModuleDefinition module in assembly.Modules)
            {
                foreach (TypeDefinition type in module.GetTypes())
                {
                    foreach (MethodDefinition method in type.Methods)
                    {
                        if (!method.HasPInvokeInfo || method.PInvokeInfo is not { } pInvoke)
                        {
                            continue;
                        }

                        string library = pInvoke.Module?.Name ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(library))
                        {
                            continue;
                        }

                        string entryPoint = string.IsNullOrEmpty(pInvoke.EntryPoint) ? method.Name : pInvoke.EntryPoint;
                        var parameterTypes = new List<string>(method.Parameters.Count);
                        foreach (ParameterDefinition parameter in method.Parameters)
                        {
                            parameterTypes.Add(FormatType(parameter.ParameterType));
                        }

                        imports.Add(new PInvokeImport(
                            library,
                            entryPoint,
                            method.Name,
                            assemblyName,
                            type.FullName,
                            FormatType(method.ReturnType),
                            parameterTypes,
                            GetCallingConvention(pInvoke.Attributes),
                            (pInvoke.Attributes & PInvokeAttributes.NoMangle) != 0,
                            (pInvoke.Attributes & PInvokeAttributes.SupportsLastError) != 0));
                        libraries.Add(library);
                        uniqueSymbols.Add(entryPoint);
                    }
                }
            }

            string? targetFramework = null;
            foreach (CustomAttribute attribute in assembly.CustomAttributes)
            {
                if (attribute.AttributeType.Name == "TargetFrameworkAttribute" && attribute.ConstructorArguments.Count > 0)
                {
                    targetFramework = attribute.ConstructorArguments[0].Value as string;
                    break;
                }
            }

            var scannedAssembly = new PInvokeScannedAssembly(
                fileName,
                assemblyName,
                assembly.Name.Version?.ToString() ?? string.Empty,
                targetFramework,
                assembly.MainModule.Mvid.ToString(),
                bytes.LongLength,
                imports.Count,
                uniqueSymbols.Count,
                [.. libraries.OrderBy(name => name, StringComparer.Ordinal)]);

            return new ScannedAssemblyData(scannedAssembly, imports, null);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or ArgumentException or EndOfStreamException or NotSupportedException)
        {
            return new ScannedAssemblyData(null, [], $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static string FormatType(TypeReference type)
    {
        try
        {
            string fullName = type.FullName;
            return string.IsNullOrEmpty(fullName) ? type.Name : fullName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return type.Name;
        }
    }

    private static string GetCallingConvention(PInvokeAttributes attributes) =>
        (attributes & PInvokeAttributes.CallConvMask) switch
        {
            PInvokeAttributes.CallConvCdecl => "Cdecl",
            PInvokeAttributes.CallConvStdCall => "StdCall",
            PInvokeAttributes.CallConvThiscall => "ThisCall",
            PInvokeAttributes.CallConvFastcall => "FastCall",
            PInvokeAttributes.CallConvWinapi => "Winapi",
            _ => "Winapi",
        };

    private sealed record ScannedAssemblyData(
        PInvokeScannedAssembly? Assembly,
        IReadOnlyList<PInvokeImport> Imports,
        string? Error);
}
