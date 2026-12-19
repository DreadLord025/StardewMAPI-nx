using System.Diagnostics;
using System.Security.Cryptography;
using Mono.Cecil;
using StardewMAPI.Nx.GamePatcher.Patching;
using StardewMAPI.Nx.GamePatcher.Patching.Passes;

namespace StardewMAPI.Nx.GamePatcher;

/// <summary>
/// Offline Mono.Cecil IL patcher for the desktop Stardew Valley game assembly (1.6.15.x). Scans which patch
/// passes apply to an exact assembly and applies them to a copy in an output directory; the input assembly
/// and game directory are never modified.
/// </summary>
public static class GamePatcher
{
    /// <summary>File name of the desktop game assembly inside a Stardew Valley install directory.</summary>
    public const string DefaultGameAssemblyFileName = "Stardew Valley.dll";

    private const string ScanOperation = "scan";
    private const string ApplyOperation = "apply";

    private static readonly IGamePatchPass[] PassImplementations =
    [
        new DisableLocalMultiplayerInitPass(),
        new DisableDeepClonerPass(),
        new DisableKeyboardDispatcherPass(),
        new DisableProcessKillPass(),
        new StubSdkPass(),
        new DisableClipboardPass(),
        new SwitchControllerGlyphsPass(),
        new NoopScreenshotPass(),
    ];

    /// <summary>Gets the built-in pass definitions in the order they are applied.</summary>
    public static IReadOnlyList<GamePatchDefinition> Passes { get; } =
        Array.AsReadOnly(PassImplementations.Select(pass => pass.Definition).ToArray());

    /// <summary>
    /// Reports, for every built-in pass, whether it is available on this exact assembly. The assembly is read
    /// into memory only and is never written or modified.
    /// </summary>
    /// <param name="assemblyPath">Path to the game assembly to inspect.</param>
    /// <returns>A scan report; <see cref="GamePatchReport.Errors"/> is non-empty if the assembly could not be read.</returns>
    public static GamePatchReport Scan(string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        string path = Path.GetFullPath(assemblyPath);
        var warnings = new List<string>();
        var errors = new List<string>();
        if (!File.Exists(path))
        {
            errors.Add($"Assembly not found: {path}");
            return new GamePatchReport(ScanOperation, null, [], warnings, errors, null);
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            using AssemblyDefinition assembly = AssemblyReader.Read(bytes, path);
            GameAssemblyInfo game = CreateAssemblyInfo(path, assembly, bytes.LongLength, ComputeSha256(bytes));
            var results = new List<GamePatchResult>(PassImplementations.Length);
            foreach (IGamePatchPass pass in PassImplementations)
            {
                GamePatchResult result;
                try
                {
                    result = pass.Execute(new GamePatchExecution(assembly, pass.Definition));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    warnings.Add($"Pass '{pass.Definition.Id}' failed during scan: {ex.Message}");
                    result = new GamePatchResult(
                        pass.Definition.Id,
                        pass.Definition.Title,
                        GamePatchStatus.Unsupported,
                        $"Pass failed during scan: {ex.Message}",
                        [],
                        []);
                }

                if (result.Status == GamePatchStatus.Applied)
                {
                    result = result with { Status = GamePatchStatus.Available };
                }

                results.Add(result);
            }

            return new GamePatchReport(ScanOperation, game, results, warnings, errors, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            errors.Add($"Failed to read assembly '{path}': {ex.Message}");
            return new GamePatchReport(ScanOperation, null, [], warnings, errors, null);
        }
    }

    /// <summary>
    /// Copies <paramref name="inputAssembly"/> to <paramref name="outputDirectory"/>, applies the selected passes
    /// (all passes by default) and verifies the written assembly. The patched assembly is written to a temporary
    /// file in the output directory, re-read with Cecil and only then moved over the final output path, so a
    /// failure never leaves a partial or broken output and never touches the input assembly.
    /// </summary>
    /// <param name="inputAssembly">Path to the input game assembly (for example <c>Stardew Valley.dll</c>).</param>
    /// <param name="outputDirectory">Directory that receives the patched assembly; must differ from the input directory.</param>
    /// <param name="options">Optional pass selection; <see langword="null"/> applies every pass.</param>
    /// <returns>An apply report; when <see cref="GamePatchReport.Errors"/> is non-empty no output was written or replaced.</returns>
    public static GamePatchReport Apply(string inputAssembly, string outputDirectory, GamePatcherApplyOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputAssembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        options ??= GamePatcherApplyOptions.All;

        string inputPath = Path.GetFullPath(inputAssembly);
        string outputDir = Path.GetFullPath(outputDirectory);
        var warnings = new List<string>();
        var errors = new List<string>();
        var results = new List<GamePatchResult>();

        List<IGamePatchPass> selected = SelectPasses(options.PassIds, errors);
        if (errors.Count > 0)
        {
            return new GamePatchReport(ApplyOperation, null, results, warnings, errors, null);
        }

        if (Directory.Exists(inputPath))
        {
            errors.Add($"Input assembly path '{inputPath}' is a directory; specify the assembly file.");
        }
        else if (!File.Exists(inputPath))
        {
            errors.Add($"Input assembly not found: {inputPath}");
        }

        string inputDirectory = Path.GetDirectoryName(inputPath) ?? string.Empty;
        if (PathsEqual(outputDir, inputDirectory))
        {
            errors.Add("Output directory must differ from the input assembly directory; the game/input directory is never modified.");
        }

        if (errors.Count > 0)
        {
            return new GamePatchReport(ApplyOperation, null, results, warnings, errors, null);
        }

        GameAssemblyInfo? gameInfo = null;
        try
        {
            byte[] inputBytes = File.ReadAllBytes(inputPath);
            string inputSha256 = ComputeSha256(inputBytes);
            using AssemblyDefinition assembly = AssemblyReader.Read(inputBytes, inputPath);
            gameInfo = CreateAssemblyInfo(inputPath, assembly, inputBytes.LongLength, inputSha256);

            foreach (IGamePatchPass pass in selected)
            {
                GamePatchResult result;
                try
                {
                    result = pass.Execute(new GamePatchExecution(assembly, pass.Definition));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    errors.Add($"Pass '{pass.Definition.Id}' failed: {ex.Message}");
                    results.Add(new GamePatchResult(
                        pass.Definition.Id,
                        pass.Definition.Title,
                        GamePatchStatus.Unsupported,
                        $"Pass failed: {ex.Message}",
                        [],
                        []));
                    break;
                }

                if (result.Status != GamePatchStatus.Applied && result.Changes.Count > 0)
                {
                    errors.Add($"Pass '{pass.Definition.Id}' reported {result.Status} after committing edits; aborting to avoid a partial patch.");
                    results.Add(result);
                    break;
                }

                if (result.Status == GamePatchStatus.Applied && result.Changes.Count == 0)
                {
                    errors.Add($"Pass '{pass.Definition.Id}' reported Applied without any edits; aborting.");
                    results.Add(result);
                    break;
                }

                results.Add(result);
            }

            if (errors.Count > 0)
            {
                return new GamePatchReport(ApplyOperation, gameInfo, results, warnings, errors, null);
            }

            bool anyApplied = results.Any(result => result.Status == GamePatchStatus.Applied);
            string outputPath = Path.Combine(outputDir, Path.GetFileName(inputPath));
            Directory.CreateDirectory(outputDir);
            string tempPath = Path.Combine(outputDir, $".{Path.GetFileName(inputPath)}.{Guid.NewGuid():N}.tmp");
            bool tempExists = false;
            try
            {
                if (anyApplied)
                {
                    using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        assembly.Write(stream, new WriterParameters { WriteSymbols = false });
                    }
                }
                else
                {
                    using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(inputBytes);
                    }
                }

                tempExists = true;

                string? outputMvid = VerifyOutputAssembly(tempPath, results, errors);
                if (errors.Count > 0 || outputMvid is null)
                {
                    return new GamePatchReport(ApplyOperation, gameInfo, results, warnings, errors, null);
                }

                byte[] outputBytes = File.ReadAllBytes(tempPath);
                File.Move(tempPath, outputPath, overwrite: true);
                tempExists = false;

                var output = new GamePatchOutput(
                    AssemblyPath: outputPath,
                    FileSizeBytes: outputBytes.LongLength,
                    Sha256: ComputeSha256(outputBytes),
                    ModuleVersionId: outputMvid,
                    Verified: true);
                return new GamePatchReport(ApplyOperation, gameInfo, results, warnings, errors, output);
            }
            finally
            {
                if (tempExists)
                {
                    TryDeleteFile(tempPath);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or NotSupportedException)
        {
            errors.Add($"Apply failed: {ex.Message}");
            return new GamePatchReport(ApplyOperation, gameInfo, results, warnings, errors, null);
        }
    }

    private static List<IGamePatchPass> SelectPasses(IReadOnlyList<string>? passIds, List<string> errors)
    {
        if (passIds is null || passIds.Count == 0)
        {
            return [.. PassImplementations];
        }

        var requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string rawId in passIds)
        {
            if (string.IsNullOrWhiteSpace(rawId))
            {
                errors.Add("Pass id must not be empty.");
                continue;
            }

            string id = rawId.Trim();
            if (!PassImplementations.Any(pass => string.Equals(pass.Definition.Id, id, StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add($"Unknown pass id '{rawId}'. Known passes: {string.Join(", ", PassImplementations.Select(pass => pass.Definition.Id))}.");
            }
            else
            {
                requested.Add(id);
            }
        }

        if (errors.Count > 0)
        {
            return [];
        }

        return PassImplementations
            .Where(pass => requested.Contains(pass.Definition.Id))
            .ToList();
    }

    private static GameAssemblyInfo CreateAssemblyInfo(string path, AssemblyDefinition assembly, long fileSizeBytes, string sha256)
    {
        string? fileVersion = null;
        try
        {
            FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(versionInfo.FileVersion))
            {
                fileVersion = versionInfo.FileVersion;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // File version is informational only; metadata already carries the assembly version.
        }

        return new GameAssemblyInfo(
            AssemblyPath: path,
            AssemblyName: assembly.Name.Name,
            AssemblyVersion: assembly.Name.Version?.ToString() ?? string.Empty,
            FileVersion: fileVersion,
            ModuleVersionId: assembly.MainModule.Mvid.ToString("D"),
            TargetFramework: ReadTargetFramework(assembly),
            FileSizeBytes: fileSizeBytes,
            Sha256: sha256);
    }

    private static string? ReadTargetFramework(AssemblyDefinition assembly)
    {
        foreach (CustomAttribute attribute in assembly.CustomAttributes)
        {
            if (attribute.AttributeType.FullName == "System.Runtime.Versioning.TargetFrameworkAttribute"
                && attribute.ConstructorArguments.Count == 1
                && attribute.ConstructorArguments[0].Value is string targetFramework)
            {
                return targetFramework;
            }
        }

        return null;
    }

    private static string? VerifyOutputAssembly(string tempPath, IReadOnlyList<GamePatchResult> results, List<string> errors)
    {
        try
        {
            using AssemblyDefinition written = AssemblyReader.Read(tempPath);
            var methodsByName = new Dictionary<string, MethodDefinition>(StringComparer.Ordinal);
            foreach (TypeDefinition type in written.MainModule.GetTypes())
            {
                foreach (MethodDefinition method in type.Methods)
                {
                    if (method.HasBody)
                    {
                        methodsByName[IlFormatting.MethodDisplayName(method)] = method;
                    }
                }
            }

            foreach (GamePatchResult result in results)
            {
                if (result.Status != GamePatchStatus.Applied)
                {
                    continue;
                }

                foreach (GamePatchChange change in result.Changes)
                {
                    // Cecil rebuilds metadata tables when writing, so method tokens may be reassigned;
                    // the declaring type + method name + parameter types are stable across the rewrite.
                    if (!methodsByName.TryGetValue(change.Method, out MethodDefinition? method))
                    {
                        errors.Add($"Output verification failed: method '{change.Method}' was not found in the written assembly.");
                        continue;
                    }

                    foreach (string verificationError in IlVerifier.Verify(method))
                    {
                        errors.Add($"Output verification failed for '{change.Method}': {verificationError}");
                    }

                    string persistedHash = IlFormatting.HashBody(method);
                    if (!string.Equals(persistedHash, change.AfterHash, StringComparison.Ordinal))
                    {
                        errors.Add($"Output verification failed for '{change.Method}': re-read IL does not match the verified edit. Expected: {change.After} | Actual: {IlFormatting.Summarize(IlFormatting.FormatBody(method), 8)}");
                    }
                }
            }

            return written.MainModule.Mvid.ToString("D");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or NotSupportedException)
        {
            errors.Add($"Output verification failed: the written assembly could not be re-read: {ex.Message}");
            return null;
        }
    }

    private static string ComputeSha256(byte[] bytes)
    {
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    private static bool PathsEqual(string left, string right)
    {
        string a = Path.TrimEndingDirectorySeparator(left);
        string b = Path.TrimEndingDirectorySeparator(right);
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(a, b, comparison);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temporary output file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of the temporary output file.
        }
    }
}
