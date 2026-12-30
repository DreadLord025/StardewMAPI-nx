using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using StardewMAPI.Nx.Proxies;

namespace StardewMAPI.Nx.Baking.Internal;

/// <summary>The outcome of the GetApi proxy step of catalog generation.</summary>
internal sealed record ApiProxyStepResult
{
    /// <summary>Whether the step failed with at least one error diagnostic.</summary>
    public bool Failed { get; init; }

    /// <summary>The generated <c>GeneratedApiProxies.g.cs</c> source text, or <c>null</c> when no proxies were generated.</summary>
    public string? Source { get; init; }

    /// <summary>The proxy scan/generation result when the step ran, otherwise <c>null</c>.</summary>
    public ApiProxyGenerationResult? Generation { get; init; }

    /// <summary>The summary recorded in <c>baked-catalog.json</c> when proxies were generated, otherwise <c>null</c>.</summary>
    public BakedCatalogApiProxySummary? Summary { get; init; }

    /// <summary>The absolute paths of additional assembly references required by the generated proxies.</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>The global-qualified full name of the generated proxy registry class when proxies were generated, otherwise <c>null</c>.</summary>
    public string? RegistryTypeName { get; init; }
}

/// <summary>
/// Runs the <see cref="ApiProxyScanner"/> over the baked assembly mods (plus the no-JIT SMAPI assembly), generates
/// <c>GeneratedApiProxies.g.cs</c>, maps proxy diagnostics to <c>API_PROXY_*</c> baking diagnostics and resolves the
/// extra assembly references the emitted project needs for the generated proxies.
/// </summary>
internal static class ApiProxyIntegration
{
    /// <summary>The fixed registry class name emitted by <see cref="ApiProxyGenerator"/>.</summary>
    public const string RegistryClassName = "GeneratedApiProxyRegistry";

    /// <summary>The manifest-relative path of the proxy generation report written next to the proxy source.</summary>
    public const string ReportFileName = "api-proxies.json";

    private static readonly (string FileName, string Include)[] GameAssemblies =
    [
        ("Stardew Valley.dll", "Stardew Valley"),
        ("StardewValley.GameData.dll", "StardewValley.GameData"),
        ("xTile.dll", "xTile"),
        ("BmFont.dll", "BmFont"),
    ];

    private const string MonoGameFileName = "MonoGame.Framework.dll";

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Run the proxy scan and generation step.</summary>
    /// <param name="options">The baking options.</param>
    /// <param name="resolvedMods">The resolved mods in bake-time load order.</param>
    /// <param name="smapiAssemblyPath">The resolved full path of the no-JIT <c>StardewModdingAPI.dll</c>, or <c>null</c>.</param>
    /// <param name="renderedNamespace">The rendered C# namespace of the generated catalog.</param>
    /// <param name="renderedCatalogClassName">The rendered C# class name of the generated catalog.</param>
    /// <param name="diagnostics">The diagnostic sink receiving mapped <c>API_PROXY_*</c> diagnostics.</param>
    /// <param name="cancellationToken">A token to cancel scanning and generation.</param>
    /// <returns>The proxy step result.</returns>
    public static ApiProxyStepResult Run(
        BakingOptions options,
        IReadOnlyList<BakedResolvedMod> resolvedMods,
        string? smapiAssemblyPath,
        string renderedNamespace,
        string renderedCatalogClassName,
        List<BakingDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        if (!options.EnableApiProxies)
            return new ApiProxyStepResult();

        if (!options.EnableProxyProvider)
        {
            diagnostics.Add(Warning(
                "API_PROXY_PROVIDER_DISABLED",
                "EnableApiProxies requires EnableProxyProvider; API proxies were skipped."));
            return new ApiProxyStepResult();
        }

        if (smapiAssemblyPath is null)
        {
            diagnostics.Add(Warning(
                "API_PROXIES_SMAPI_REQUIRED",
                "GetApi<T> proxy generation requires the no-JIT StardewModdingAPI.dll path (SmapiAssemblyPath / --smapi-dll); API proxies were skipped."));
            return new ApiProxyStepResult();
        }

        // 1. Game / MonoGame option validation.
        string? gameDirectory = null;
        if (!string.IsNullOrWhiteSpace(options.GameDirectory))
        {
            string? fullPath = TryGetFullPath(options.GameDirectory);
            if (fullPath is null)
            {
                diagnostics.Add(Error("API_PROXY_GAME_DIRECTORY_INVALID", $"Game directory '{options.GameDirectory}' is invalid."));
                return new ApiProxyStepResult { Failed = true };
            }

            if (!Directory.Exists(fullPath))
            {
                diagnostics.Add(Warning(
                    "API_PROXY_GAME_DIRECTORY_NOT_FOUND",
                    $"Game directory was not found at '{fullPath}'; game assemblies will not be referenced."));
            }
            else
            {
                gameDirectory = fullPath;
            }
        }

        string? monoGameAssemblyPath = null;
        if (!string.IsNullOrWhiteSpace(options.MonoGameAssemblyPath))
        {
            monoGameAssemblyPath = TryGetFullPath(options.MonoGameAssemblyPath);
            if (monoGameAssemblyPath is null)
            {
                diagnostics.Add(Error("API_PROXY_MONOGAME_INVALID_PATH", $"MonoGame assembly path '{options.MonoGameAssemblyPath}' is invalid."));
                return new ApiProxyStepResult { Failed = true };
            }

            if (!File.Exists(monoGameAssemblyPath))
            {
                diagnostics.Add(Error("API_PROXY_MONOGAME_NOT_FOUND", $"MonoGame assembly was not found at '{monoGameAssemblyPath}'."));
                return new ApiProxyStepResult { Failed = true };
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 2. Scan every assembly mod entry DLL, the managed secondary DLLs shipped beside a mod entry DLL, and the
        //    no-JIT SMAPI DLL (which has its own GetApi<T> call sites).
        var inputPaths = new List<string>();
        var inputPathSet = new HashSet<string>(PathComparer);
        var inputAssemblyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        inputAssemblyNames.Add(Path.GetFileNameWithoutExtension(smapiAssemblyPath));

        void AddInputPath(string path)
        {
            string fullPath = Path.GetFullPath(path);
            if (inputPathSet.Add(fullPath))
                inputPaths.Add(fullPath);
        }

        var entryDllPaths = new HashSet<string>(PathComparer);
        foreach (BakedResolvedMod mod in resolvedMods)
        {
            if (!mod.IsContentPack && !string.IsNullOrWhiteSpace(mod.EntryDllPath))
            {
                string entryPath = Path.GetFullPath(mod.EntryDllPath!);
                entryDllPaths.Add(entryPath);
                AddInputPath(entryPath);
                inputAssemblyNames.Add(Path.GetFileNameWithoutExtension(entryPath));
            }
        }

        bool lenient = options.SkipInvalidMods;

        // Mods can ship shared/library DLLs next to or under their entry DLL folder (e.g. lib/Extra.dll);
        // GetApi<T> calls in those need proxies too. The AOT pipeline compiles every DLL under the mod folder,
        // so scan them recursively (excluding nested mod roots, dot-folders and reparse points).
        var modDirectories = new HashSet<string>(PathComparer);
        foreach (BakedResolvedMod mod in resolvedMods)
        {
            if (mod.IsContentPack)
                continue;
            string? root = !string.IsNullOrWhiteSpace(mod.Spec.Directory) ? TryGetFullPath(mod.Spec.Directory) : null;
            root ??= !string.IsNullOrWhiteSpace(mod.EntryDllPath) ? TryGetFullPath(Path.GetDirectoryName(mod.EntryDllPath)) : null;
            if (root is not null)
                modDirectories.Add(root);
        }

        var secondaryDirectories = new HashSet<string>(PathComparer);
        foreach (BakedResolvedMod mod in resolvedMods)
        {
            if (mod.IsContentPack || string.IsNullOrWhiteSpace(mod.EntryDllPath))
                continue;
            string? directory = !string.IsNullOrWhiteSpace(mod.EntryDllPath) ? TryGetFullPath(Path.GetDirectoryName(mod.EntryDllPath)) : null;
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                continue;

            string[] files = EnumerateDllFilesRecursive(directory, modDirectories).ToArray();
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                string fullPath = Path.GetFullPath(file);
                if (entryDllPaths.Contains(fullPath) || inputPathSet.Contains(fullPath))
                    continue;
                if (!IsManagedAssembly(fullPath))
                    continue;
                string simpleName;
                try
                {
                    simpleName = AssemblyName.GetAssemblyName(fullPath).Name ?? string.Empty;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or FileLoadException)
                {
                    continue;
                }

                if (simpleName.Length == 0 || !inputAssemblyNames.Add(simpleName))
                    continue;
                AddInputPath(fullPath);
                secondaryDirectories.Add(Path.GetDirectoryName(fullPath)!);
            }
        }

        AddInputPath(smapiAssemblyPath);

        var searchDirectories = new List<string>(options.ProxySearchDirectories);
        if (gameDirectory is not null)
            searchDirectories.Add(gameDirectory);
        if (monoGameAssemblyPath is not null && Path.GetDirectoryName(monoGameAssemblyPath) is { Length: > 0 } monoGameDirectory)
            searchDirectories.Add(monoGameDirectory);

        ApiScanResult scan = ApiProxyScanner.Scan(
            inputPaths,
            new ApiScanOptions
            {
                SearchDirectories = searchDirectories,
                Namespace = options.Namespace,
                RegistryClassName = RegistryClassName,
            },
            cancellationToken);

        ApiProxyGenerationResult generation = ApiProxyGenerator.Generate(scan, allowPartial: lenient);
        foreach (ProxyDiagnostic proxyDiagnostic in generation.Diagnostics)
            diagnostics.Add(MapDiagnostic(proxyDiagnostic, resolvedMods, lenient));

        if (!generation.Success || generation.Source is null)
            return new ApiProxyStepResult { Failed = true, Generation = generation };

        if (scan.Plan.Interfaces.Count == 0)
            return new ApiProxyStepResult { Generation = generation };

        string registryTypeName = scan.Plan.Namespace + "." + scan.Plan.RegistryClassName;
        if (string.Equals(CSharpText.CanonicalNamespace(scan.Plan.Namespace), CSharpText.CanonicalNamespace(renderedNamespace), StringComparison.Ordinal)
            && string.Equals(CSharpText.CanonicalIdentifier(scan.Plan.RegistryClassName), CSharpText.CanonicalIdentifier(renderedCatalogClassName), StringComparison.Ordinal))
        {
            if (lenient)
            {
                diagnostics.Add(Warning(
                    "API_PROXY_CLASS_NAME_CONFLICT",
                    $"The generated proxy registry class '{registryTypeName}' collides with the generated catalog class name '{renderedCatalogClassName}'; API proxies were skipped."));
                return new ApiProxyStepResult { Generation = generation };
            }

            diagnostics.Add(Error(
                "API_PROXY_CLASS_NAME_CONFLICT",
                $"The generated proxy registry class '{registryTypeName}' collides with the generated catalog class name '{renderedCatalogClassName}'. Use a different Namespace/CatalogClassName."));
            return new ApiProxyStepResult { Failed = true, Generation = generation };
        }

        // 3. Resolve game assembly references (all known game DLLs present are referenced; missing ones are only
        //    an error when the generated source actually mentions their types).
        var references = new List<string>();
        var seenPaths = new HashSet<string>(PathComparer);
        var availableGameAssemblies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void AddReferencePath(string path)
        {
            string fullPath = Path.GetFullPath(path);
            if (seenPaths.Add(fullPath))
                references.Add(fullPath);
        }

        if (gameDirectory is not null)
        {
            foreach ((string fileName, string _) in GameAssemblies)
            {
                string candidate = Path.Combine(gameDirectory, fileName);
                if (!File.Exists(candidate))
                    continue;

                availableGameAssemblies[fileName] = candidate;
                AddReferencePath(candidate);
            }
        }

        if (monoGameAssemblyPath is not null)
        {
            availableGameAssemblies[MonoGameFileName] = monoGameAssemblyPath;
            AddReferencePath(monoGameAssemblyPath);
        }
        else if (gameDirectory is not null)
        {
            string candidate = Path.Combine(gameDirectory, MonoGameFileName);
            if (File.Exists(candidate))
            {
                availableGameAssemblies[MonoGameFileName] = candidate;
                AddReferencePath(candidate);
            }
        }

        string planTypeText = CollectPlanTypeText(scan.Plan);
        List<string> missingGameAssemblies = FindMissingGameAssemblies(planTypeText, availableGameAssemblies);
        if (missingGameAssemblies.Count > 0)
        {
            string names = string.Join(", ", missingGameAssemblies);
            const string hint = "Provide GameDirectory / --game-dir <dir> (with the Stardew Valley assemblies) and/or MonoGameAssemblyPath / --monogame-dll <path>.";
            if (options.Compile && !lenient)
            {
                diagnostics.Add(Error(
                    "API_PROXY_GAME_REFERENCES_MISSING",
                    $"The generated API proxies reference game assemblies that were not found: {names}. {hint}"));
                return new ApiProxyStepResult { Failed = true, Generation = generation };
            }

            diagnostics.Add(Warning(
                "API_PROXY_GAME_REFERENCES_MISSING",
                $"The generated API proxies reference game assemblies that were not found: {names}; API proxies were skipped. {hint}"));
            return new ApiProxyStepResult { Generation = generation };
        }

        // 4. Resolve assemblies declaring proxied interfaces that are not already referenced.
        var knownIncludes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFileNameWithoutExtension(smapiAssemblyPath),
        };
        foreach (BakedResolvedMod mod in resolvedMods)
        {
            if (!string.IsNullOrWhiteSpace(mod.AssemblyName))
                knownIncludes.Add(mod.AssemblyName!);
        }

        foreach (string reference in options.AdditionalReferences)
        {
            if (!string.IsNullOrWhiteSpace(reference))
                knownIncludes.Add(Path.GetFileNameWithoutExtension(reference.Trim()));
        }

        foreach (string gamePath in references)
            knownIncludes.Add(Path.GetFileNameWithoutExtension(gamePath));

        var candidateDirectories = new List<string>();
        var seenDirectories = new HashSet<string>(PathComparer);

        void AddCandidateDirectory(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                return;

            string? fullDirectory = TryGetFullPath(directory);
            if (fullDirectory is not null && Directory.Exists(fullDirectory) && seenDirectories.Add(fullDirectory))
                candidateDirectories.Add(fullDirectory);
        }

        foreach (BakedResolvedMod mod in resolvedMods)
        {
            if (!mod.IsContentPack && !string.IsNullOrWhiteSpace(mod.EntryDllPath))
                AddCandidateDirectory(Path.GetDirectoryName(mod.EntryDllPath));
        }

        AddCandidateDirectory(Path.GetDirectoryName(smapiAssemblyPath));
        AddCandidateDirectory(gameDirectory);
        AddCandidateDirectory(monoGameAssemblyPath is null ? null : Path.GetDirectoryName(monoGameAssemblyPath));
        foreach (string secondaryDirectory in secondaryDirectories)
            AddCandidateDirectory(secondaryDirectory);
        foreach (string rawDirectory in options.ProxySearchDirectories)
            AddCandidateDirectory(rawDirectory);

        foreach (ApiProxyPlanEntry entry in scan.Plan.Interfaces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string declaringAssembly = entry.DeclaringAssembly;
            if (string.IsNullOrWhiteSpace(declaringAssembly) || knownIncludes.Contains(declaringAssembly))
                continue;

            string? assemblyPath = FindAssemblyPath(declaringAssembly, candidateDirectories, options.AdditionalReferences);
            if (assemblyPath is null)
            {
                if (lenient)
                {
                    diagnostics.Add(Warning(
                        "API_PROXY_REFERENCE_NOT_FOUND",
                        $"Couldn't locate the assembly '{declaringAssembly}' that declares proxied interface '{entry.InterfaceFullName}'; API proxies were skipped. Add its directory with --search-dir / ProxySearchDirectories so the emitted project can reference it."));
                    return new ApiProxyStepResult { Generation = generation };
                }

                diagnostics.Add(Error(
                    "API_PROXY_REFERENCE_NOT_FOUND",
                    $"Couldn't locate the assembly '{declaringAssembly}' that declares proxied interface '{entry.InterfaceFullName}'. Add its directory with --search-dir / ProxySearchDirectories so the emitted project can reference it."));
                return new ApiProxyStepResult { Failed = true, Generation = generation };
            }

            knownIncludes.Add(declaringAssembly);
            AddReferencePath(assemblyPath);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 5. Build the manifest summary with a deterministic hash of the generated proxy source.
        string sourceHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(generation.Source)));
        var summary = new BakedCatalogApiProxySummary
        {
            SourceFile = BakedCatalogFiles.ApiProxySourceFileName,
            ReportFile = ReportFileName,
            Namespace = scan.Plan.Namespace,
            RegistryClass = scan.Plan.RegistryClassName,
            RequestCount = scan.Report.Requests.Count,
            SourceHash = sourceHash,
            Interfaces = scan.Plan.Interfaces
                .Select(entry => new BakedCatalogApiProxyRecord
                {
                    Interface = entry.InterfaceFullName,
                    InterfaceType = entry.InterfaceType,
                    ProxyType = entry.ProxyFullName,
                    DeclaringAssembly = entry.DeclaringAssembly,
                    RequestedBy = entry.RequestedBy,
                    RequestedUniqueIds = entry.RequestedUniqueIds,
                    MemberCount = entry.Members.Count,
                })
                .ToArray(),
        };

        return new ApiProxyStepResult
        {
            Source = generation.Source,
            Generation = generation,
            Summary = summary,
            References = references,
            RegistryTypeName = registryTypeName,
        };
    }

    private static string CollectPlanTypeText(ApiProxyPlan plan)
    {
        var builder = new StringBuilder();
        foreach (ApiProxyPlanEntry entry in plan.Interfaces)
        {
            builder.Append(entry.InterfaceType).Append('\n');
            foreach (ApiMemberPlan member in entry.Members)
            {
                builder.Append(member.DeclaringInterface).Append('\n');
                builder.Append(member.ReturnType).Append('\n');
                foreach (ApiParameterPlan parameter in member.Parameters)
                    builder.Append(parameter.Type).Append('\n');
            }
        }

        return builder.ToString();
    }

    private static List<string> FindMissingGameAssemblies(string planTypeText, Dictionary<string, string> available)
    {
        var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool needsGameData = planTypeText.Contains("global::StardewValley.GameData.", StringComparison.Ordinal);
        bool needsStardewValley = planTypeText
            .Replace("global::StardewValley.GameData.", string.Empty, StringComparison.Ordinal)
            .Contains("global::StardewValley.", StringComparison.Ordinal);
        bool needsMonoGame = planTypeText.Contains("global::Microsoft.Xna.Framework", StringComparison.Ordinal);
        bool needsXTile = planTypeText.Contains("global::xTile.", StringComparison.Ordinal);
        bool needsBmFont = planTypeText.Contains("global::BmFont.", StringComparison.Ordinal);

        if (needsStardewValley)
        {
            required.Add("Stardew Valley.dll");
            required.Add("StardewValley.GameData.dll");
            required.Add(MonoGameFileName);
        }

        if (needsGameData)
            required.Add("StardewValley.GameData.dll");
        if (needsMonoGame)
            required.Add(MonoGameFileName);
        if (needsXTile)
            required.Add("xTile.dll");
        if (needsBmFont)
            required.Add("BmFont.dll");

        return required
            .Where(name => !available.ContainsKey(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    private static IEnumerable<string> EnumerateDllFilesRecursive(string root, HashSet<string> modDirectories)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*.dll", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string file in files)
                yield return file;

            string[] subdirectories;
            try
            {
                subdirectories = Directory.GetDirectories(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            Array.Sort(subdirectories, StringComparer.OrdinalIgnoreCase);
            for (int i = subdirectories.Length - 1; i >= 0; i--)
            {
                string child = subdirectories[i];
                string name = Path.GetFileName(child);
                if (name.StartsWith('.'))
                    continue;
                string? fullChild = TryGetFullPath(child);
                if (fullChild is null || modDirectories.Contains(fullChild))
                    continue;
                try
                {
                    if ((File.GetAttributes(fullChild) & FileAttributes.ReparsePoint) != 0)
                        continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                pending.Push(fullChild);
            }
        }
    }

    private static bool IsManagedAssembly(string path)
    {
        try
        {
            _ = AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or FileLoadException)
        {
            return false;
        }
    }

    private static string? FindAssemblyPath(
        string assemblyName,
        IReadOnlyList<string> directories,
        IReadOnlyList<string> additionalReferences)
    {
        foreach (string directory in directories)
        {
            foreach (string extension in new[] { ".dll", ".exe" })
            {
                string candidate = Path.Combine(directory, assemblyName + extension);
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
        }

        foreach (string rawReference in additionalReferences)
        {
            string? fullPath = TryGetFullPath(rawReference);
            if (fullPath is null || !File.Exists(fullPath))
                continue;
            if (string.Equals(Path.GetFileNameWithoutExtension(fullPath), assemblyName, StringComparison.OrdinalIgnoreCase))
                return fullPath;
        }

        // Fallback for assemblies whose file name differs from their simple assembly name.
        foreach (string directory in directories)
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*.dll", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                try
                {
                    if (string.Equals(AssemblyName.GetAssemblyName(file).Name, assemblyName, StringComparison.OrdinalIgnoreCase))
                        return Path.GetFullPath(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or FileLoadException)
                {
                    // Not a loadable .NET assembly.
                }
            }
        }

        return null;
    }

    private static BakingDiagnostic MapDiagnostic(ProxyDiagnostic diagnostic, IReadOnlyList<BakedResolvedMod> mods, bool downgradeErrors = false)
    {
        string? modId = null;
        if (!string.IsNullOrWhiteSpace(diagnostic.Assembly))
        {
            foreach (BakedResolvedMod mod in mods)
            {
                if (string.Equals(mod.AssemblyName, diagnostic.Assembly, StringComparison.OrdinalIgnoreCase))
                {
                    modId = mod.Spec.UniqueID;
                    break;
                }
            }
        }

        BakingSeverity severity = diagnostic.Severity switch
        {
            ProxySeverity.Info => BakingSeverity.Info,
            ProxySeverity.Warning => BakingSeverity.Warning,
            _ => BakingSeverity.Error,
        };
        if (downgradeErrors && severity == BakingSeverity.Error)
            severity = BakingSeverity.Warning;

        return new BakingDiagnostic
        {
            Severity = severity,
            Code = "API_PROXY_" + diagnostic.Code,
            Message = diagnostic.Interface is not null ? $"[{diagnostic.Interface}] {diagnostic.Message}" : diagnostic.Message,
            ModId = modId,
        };
    }

    private static string? TryGetFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static BakingDiagnostic Error(string code, string message) => new()
    {
        Severity = BakingSeverity.Error,
        Code = code,
        Message = message,
    };

    private static BakingDiagnostic Warning(string code, string message) => new()
    {
        Severity = BakingSeverity.Warning,
        Code = code,
        Message = message,
    };
}
