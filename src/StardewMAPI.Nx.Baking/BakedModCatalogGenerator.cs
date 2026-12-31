using System.Security.Cryptography;
using StardewMAPI.Nx.Baking.Internal;
using StardewMAPI.Nx.Core;

namespace StardewMAPI.Nx.Baking;

/// <summary>
/// Generates the deterministic <c>BakedModCatalog.g.cs</c> source and catalog manifest for a resolved mod set
/// (in memory; use <see cref="BakedCatalogBuilder"/> to write files and optionally compile).
/// </summary>
public static class BakedModCatalogGenerator
{
    /// <summary>Generate the baked catalog source and manifest.</summary>
    /// <param name="options">The baking options.</param>
    /// <param name="cancellationToken">A token to cancel between mods.</param>
    /// <returns>The generation result; on failure <see cref="BakedCatalogGenerationResult.Success"/> is <c>false</c> and <see cref="BakedCatalogGenerationResult.Diagnostics"/> explains why.</returns>
    public static BakedCatalogGenerationResult Generate(BakingOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var diagnostics = new List<BakingDiagnostic>();

        // 1. Option validation.
        string? renderedNamespace = CSharpText.RenderNamespace(options.Namespace);
        if (renderedNamespace is null)
            diagnostics.Add(Error("INVALID_NAMESPACE", $"Namespace '{options.Namespace}' is not a valid C# namespace."));

        string? renderedClassName = CSharpText.RenderIdentifier(options.CatalogClassName);
        if (renderedClassName is null)
            diagnostics.Add(Error("INVALID_CATALOG_CLASS", $"Catalog class name '{options.CatalogClassName}' is not a valid C# identifier."));

        if (!CSharpText.IsValidProjectName(options.ProjectName))
            diagnostics.Add(Error("INVALID_PROJECT_NAME", $"Project name '{options.ProjectName}' is not valid; use letters, digits, '.', '_' or '-'."));
        if (!CSharpText.IsValidToken(options.TargetFramework))
            diagnostics.Add(Error("INVALID_TARGET_FRAMEWORK", $"Target framework '{options.TargetFramework}' is not valid."));
        if (!CSharpText.IsValidToken(options.Configuration))
            diagnostics.Add(Error("INVALID_CONFIGURATION", $"Configuration '{options.Configuration}' is not valid."));

        string? smapiPath = null;
        if (!string.IsNullOrWhiteSpace(options.SmapiAssemblyPath))
        {
            smapiPath = TryGetFullPath(options.SmapiAssemblyPath);
            if (smapiPath is null)
                diagnostics.Add(Error("SMAPI_ASSEMBLY_INVALID_PATH", $"StardewModdingAPI.dll path '{options.SmapiAssemblyPath}' is invalid."));
            else if (!File.Exists(smapiPath))
                diagnostics.Add(Error("SMAPI_ASSEMBLY_NOT_FOUND", $"StardewModdingAPI.dll was not found at '{smapiPath}'."));
        }
        else if (options.Compile)
        {
            diagnostics.Add(Error("SMAPI_ASSEMBLY_REQUIRED", "Compile requires a StardewModdingAPI.dll reference path (SmapiAssemblyPath / --smapi-dll)."));
        }
        else
        {
            diagnostics.Add(Warning("SMAPI_REFERENCE_OMITTED", "No StardewModdingAPI.dll reference path was specified; the emitted project will not reference SMAPI and cannot be compiled as-is."));
        }

        var additionalReferences = new List<string>();
        foreach (string reference in options.AdditionalReferences)
        {
            string? fullPath = TryGetFullPath(reference);
            if (fullPath is null)
                diagnostics.Add(Error("REFERENCE_INVALID_PATH", $"Reference path '{reference}' is invalid."));
            else if (!File.Exists(fullPath))
                diagnostics.Add(Error("REFERENCE_NOT_FOUND", $"Reference assembly was not found at '{fullPath}'."));
            else
                additionalReferences.Add(fullPath);
        }

        string hostModsPath = CSharpText.NormalizeHostPath(options.HostModsPath);
        if (hostModsPath.Length == 0)
            diagnostics.Add(Error("INVALID_HOST_MODS_PATH", "HostModsPath must be a non-empty host path (for example '/switch/StardewMAPI-nx/Mods')."));

        var proxyRegistrations = new List<(string InterfaceType, string ProxyType)>();
        foreach (BakedProxyRegistration registration in options.ProxyRegistrations)
        {
            string? interfaceType = CSharpText.RenderFullName(registration.InterfaceType);
            string? proxyType = CSharpText.RenderFullName(registration.ProxyType);
            if (interfaceType is null || proxyType is null)
            {
                diagnostics.Add(Error(
                    "INVALID_PROXY_REGISTRATION",
                    $"Proxy registration '{registration.InterfaceType}' -> '{registration.ProxyType}' contains an invalid type name."));
                continue;
            }

            proxyRegistrations.Add((interfaceType, proxyType));
        }

        if (HasErrors(diagnostics))
            return Failed(diagnostics);

        bool lenient = options.SkipInvalidMods;

        // 2. Resolve the mod specs (explicit list or discovery + dependency resolution).
        BakedModSetResolution set = BakedModSetResolver.Resolve(options, diagnostics, lenient);
        if (set.Fatal || (!lenient && HasErrors(diagnostics)))
            return Failed(diagnostics);
        IReadOnlyList<BakedModSpec> specs = set.Specs;

        cancellationToken.ThrowIfCancellationRequested();

        // 3. Validate each spec, resolve entry types with Cecil and hash the entry DLLs. Publicized DLLs are
        // tracked so that any later fatal error restores the original source mod bytes.
        var publicizedFiles = new List<(string Path, byte[] Original)>();
        string[] hostDirectories = AssignHostDirectories(specs, hostModsPath, options.ModRoots, diagnostics);
        try
        {
        List<BakedResolvedMod> resolvedMods = ResolveMods(specs, hostDirectories, smapiPath, options, BuildEntrySearchDirs(specs, options, additionalReferences), new Dictionary<string, List<(string TypeName, string MethodName)>>(), publicizedFiles, diagnostics, cancellationToken);
        if (!lenient && HasErrors(diagnostics))
        {
            RestorePublicized(publicizedFiles);
            return Failed(diagnostics);
        }

        if (lenient)
            resolvedMods = PruneDependentsOfSkippedMods(specs, resolvedMods, publicizedFiles, diagnostics);

        DetectDllNameCollisions(resolvedMods, diagnostics);
        if (!lenient && HasErrors(diagnostics))
        {
            RestorePublicized(publicizedFiles);
            return Failed(diagnostics);
        }

        // 4. Validate and normalize the optional Harmony patch plan.
        HarmonyPlanValidationResult planResult = HarmonyPlanValidator.Process(options.PatchPlanPath, diagnostics);
        if (!planResult.Success || (!lenient && HasErrors(diagnostics)))
        {
            RestorePublicized(publicizedFiles);
            return Failed(diagnostics);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 5. Scan and generate GetApi<T> interface proxies when enabled.
        ApiProxyStepResult proxyResult = ApiProxyIntegration.Run(
            options,
            resolvedMods,
            smapiPath,
            renderedNamespace!,
            renderedClassName!,
            diagnostics,
            cancellationToken);
        if (proxyResult.Failed || (!lenient && HasErrors(diagnostics)))
        {
            RestorePublicized(publicizedFiles);
            return Failed(diagnostics);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 6. Emit the executable bootstrap entry point and embedded Switch host sources when enabled.
        BootstrapStepResult bootstrapResult = BootstrapIntegration.Run(options, renderedNamespace!, renderedClassName!, diagnostics);
        if (bootstrapResult.Failed || (!lenient && HasErrors(diagnostics)))
        {
            RestorePublicized(publicizedFiles);
            return Failed(diagnostics);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 7. Build the manifest and source text.
        string projectFileName = BakedCatalogProjectBuilder.GetProjectFileName(options);
        var generatedFiles = new List<string>
        {
            BakedCatalogFiles.CatalogSourceFileName,
        };
        if (proxyResult.Source is not null)
        {
            generatedFiles.Add(BakedCatalogFiles.ApiProxySourceFileName);
            generatedFiles.Add(ApiProxyIntegration.ReportFileName);
        }

        generatedFiles.AddRange(bootstrapResult.Sources.Select(source => source.FileName));
        generatedFiles.Add(projectFileName);
        bool hasPatchPlan = planResult.HasPlan && planResult.NormalizedJson is not null;
        if (hasPatchPlan)
            generatedFiles.Add(BakedCatalogFiles.PatchPlanFileName);
        generatedFiles.Add(BakedCatalogFiles.ManifestFileName);

        BakedCatalogBootstrapRecord? bootstrapRecord = null;
        if (bootstrapResult.Sources.Count > 0)
        {
            string entryType = $"{renderedNamespace!.Replace("@", string.Empty, StringComparison.Ordinal)}.{bootstrapResult.BootstrapClassName!.TrimStart('@')}";
            bootstrapRecord = new BakedCatalogBootstrapRecord
            {
                EntryType = entryType,
                EntryPoint = BootstrapIntegration.EntryPointName,
                DefaultAssembly = "/" + options.ProjectName.Trim() + ".dll",
                EntrySourceFile = BootstrapIntegration.EntrySourceFileName,
                HostSources = BootstrapIntegration.HostSourceFileNames,
            };
        }

        var manifest = new BakedCatalogManifest
        {
            Schema = BakedCatalogManifest.CurrentSchema,
            Namespace = renderedNamespace!,
            CatalogClass = renderedClassName!,
            Mods = resolvedMods.Select(CreateModRecord).ToArray(),
            PatchPlanPath = hasPatchPlan ? BakedCatalogFiles.PatchPlanFileName : null,
            PatchPlanEntryCount = planResult.HasPlan ? planResult.EntryCount : 0,
            ApiProxies = proxyResult.Summary,
            Bootstrap = bootstrapRecord,
            GeneratedFiles = generatedFiles,
        };

        string source = BakedCatalogSourceWriter.Write(
            renderedNamespace!,
            renderedClassName!,
            resolvedMods,
            options.EnableProxyProvider,
            options.EnableHarmonyPlanProvider,
            proxyRegistrations,
            proxyResult.RegistryTypeName,
            planResult.NormalizedJson);

        return new BakedCatalogGenerationResult
        {
            Success = true,
            Diagnostics = diagnostics,
            Source = source,
            Manifest = manifest,
            PatchPlanJson = planResult.NormalizedJson,
            ResolvedMods = resolvedMods,
            ApiProxySource = proxyResult.Source,
            ApiProxyGeneration = proxyResult.Generation,
            ApiProxyReferences = proxyResult.References,
            BootstrapSources = bootstrapResult.Sources,
            PublicizedFiles = publicizedFiles,
        };
        }
        catch (Exception)
        {
            RestorePublicized(publicizedFiles);
            throw;
        }
    }

    /// <summary>
    /// Assembly search directories for entry-type resolution and publicizing: the game directory, MonoGame and
    /// reference directories, and every mod folder (some mods derive their entry class from a base class in a
    /// different mod assembly, e.g. BiggerBackpack : StardewHack.HackWithConfig).
    /// </summary>
    private static List<string> BuildEntrySearchDirs(IReadOnlyList<BakedModSpec> specs, BakingOptions options, IReadOnlyList<string> additionalReferences)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return;
            try
            {
                string full = Path.GetFullPath(directory);
                if (Directory.Exists(full) && seen.Add(full)) dirs.Add(full);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException) { }
        }

        Add(options.GameDirectory);
        if (options.MonoGameAssemblyPath is not null) Add(Path.GetDirectoryName(options.MonoGameAssemblyPath));
        foreach (string reference in additionalReferences) Add(Path.GetDirectoryName(reference));
        foreach (BakedModSpec spec in specs)
        {
            Add(spec.Directory);
            if (spec.EntryDllPath is not null) Add(Path.GetDirectoryName(spec.EntryDllPath));
            if (spec.Directory is null || !Directory.Exists(spec.Directory)) continue;
            try
            {
                foreach (string dll in Directory.EnumerateFiles(spec.Directory, "*.dll", SearchOption.AllDirectories))
                    Add(Path.GetDirectoryName(dll));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        return dirs;
    }

    private static string GetRelativeModPath(string? modDirectory, IReadOnlyList<string> modRoots)
    {
        if (string.IsNullOrWhiteSpace(modDirectory) || modRoots.Count == 0)
            return string.Empty;
        string full;
        try
        {
            full = Path.GetFullPath(modDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }

        StringComparison comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string? best = null;
        foreach (string root in modRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            string rootFull;
            try
            {
                rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!full.StartsWith(rootFull + Path.DirectorySeparatorChar, comparison))
                continue;
            string candidate = full.Substring(rootFull.Length + 1).Replace('\\', '/').Trim('/');
            if (candidate.Length == 0)
                continue;
            if (best is null || candidate.Length < best.Length)
                best = candidate;
        }

        return best ?? string.Empty;
    }

    private static List<BakedResolvedMod> ResolveMods(
        IReadOnlyList<BakedModSpec> specs,
        IReadOnlyList<string> hostDirectories,
        string? smapiAssemblyPath,
        BakingOptions options,
        IReadOnlyList<string> entrySearchDirs,
        Dictionary<string, List<(string TypeName, string MethodName)>> appliedPatchMethods,
        List<(string Path, byte[] Original)> publicizedFiles,
        List<BakingDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        bool publicizeEntryTypes = options.PublicizeEntryTypes;
        SemanticVersion? hostApiVersion = ParseHostVersion(options.HostApiVersion);
        SemanticVersion? hostGameVersion = ParseHostVersion(options.HostGameVersion);
        var resolved = new List<BakedResolvedMod>(specs.Count);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assemblyNameOwners = new Dictionary<string, (string UniqueId, string Path)>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < specs.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BakedModSpec spec = specs[i];
            string uniqueId = spec.UniqueID?.Trim() ?? string.Empty;
            string? modId = uniqueId.Length > 0 ? uniqueId : null;
            int errorsBefore = CountErrors(diagnostics);

            if (uniqueId.Length == 0)
                diagnostics.Add(Error("MOD_INVALID", $"Mod at index {i} has no UniqueID."));
            else if (ContainsWhitespaceOrComma(uniqueId))
                diagnostics.Add(Error("MOD_INVALID", $"UniqueID '{uniqueId}' can't contain whitespace or commas.", modId));
            else if (!IsValidSlug(uniqueId))
                diagnostics.Add(Error("MOD_INVALID", $"UniqueID '{uniqueId}' is invalid (IDs must only contain letters, numbers, underscores, periods, or hyphens).", modId));
            else if (!seenIds.Add(uniqueId))
                diagnostics.Add(Error("DUPLICATE_MOD_ID", $"Duplicate UniqueID '{uniqueId}'; each mod may appear only once in the catalog.", modId));

            string name = spec.Name?.Trim() ?? string.Empty;
            if (name.Length == 0)
                diagnostics.Add(Error("MOD_INVALID", $"Mod '{uniqueId}' has no Name.", modId));

            // SMAPI does not require Author (several real mods omit it, e.g. VisitMountVapius); allow an empty author.
            string author = spec.Author?.Trim() ?? string.Empty;

            SemanticVersion? versionParsed = ValidateVersion(spec.Version, $"Mod '{uniqueId}' Version", modId, required: true, diagnostics);
            string? version = versionParsed?.ToString();
            SemanticVersion? minimumApiParsed = ValidateVersion(spec.MinimumApiVersion, $"Mod '{uniqueId}' MinimumApiVersion", modId, required: false, diagnostics);
            string? minimumApiVersion = minimumApiParsed?.ToString();
            SemanticVersion? minimumGameParsed = ValidateVersion(spec.MinimumGameVersion, $"Mod '{uniqueId}' MinimumGameVersion", modId, required: false, diagnostics);
            string? minimumGameVersion = minimumGameParsed?.ToString();

            // Mirror ModResolver.ValidateManifests: mods requiring a newer SMAPI or game are rejected at runtime.
            if (minimumApiParsed is { } minApi && hostApiVersion is { } hostApi && minApi.CompareTo(hostApi) > 0)
            {
                diagnostics.Add(Error(
                    "MOD_INCOMPATIBLE",
                    $"Mod '{uniqueId}' requires SMAPI {minApi} or later, but the baked host API version is {hostApi}.",
                    modId));
            }

            if (minimumGameParsed is { } minGame && hostGameVersion is { } hostGame && minGame.CompareTo(hostGame) > 0)
            {
                diagnostics.Add(Error(
                    "MOD_INCOMPATIBLE",
                    $"Mod '{uniqueId}' requires Stardew Valley {minGame} or later, but the baked host game version is {hostGame}.",
                    modId));
            }

            string? contentPackFor = NullIfWhiteSpace(spec.ContentPackFor);
            if (contentPackFor is not null && ContainsWhitespaceOrComma(contentPackFor))
                diagnostics.Add(Error("MOD_INVALID", $"Mod '{uniqueId}' ContentPackFor '{contentPackFor}' can't contain whitespace or commas.", modId));
            else if (contentPackFor is not null && !IsValidSlug(contentPackFor))
                diagnostics.Add(Error("MOD_INVALID", $"Mod '{uniqueId}' ContentPackFor '{contentPackFor}' is invalid (IDs must only contain letters, numbers, underscores, periods, or hyphens).", modId));
            string? contentPackMinVersion = ValidateVersion(spec.ContentPackForMinimumVersion, $"Mod '{uniqueId}' ContentPackFor.MinimumVersion", modId, required: false, diagnostics)?.ToString();

            string? entryDll = NullIfWhiteSpace(spec.EntryDll);
            if (entryDll is not null && !IsValidEntryDllFileName(entryDll))
                diagnostics.Add(Error("MOD_INVALID", $"Mod '{uniqueId}' EntryDll '{entryDll}' must be a file name inside the mod folder (no directory separators or invalid filename characters).", modId));
            string? explicitEntryType = NullIfWhiteSpace(spec.EntryType);
            string? entryDllPath = NullIfWhiteSpace(spec.EntryDllPath);

            var dependencies = new List<BakedModDependency>(spec.Dependencies.Count);
            for (int d = 0; d < spec.Dependencies.Count; d++)
            {
                BakedModDependency dependency = spec.Dependencies[d];
                string dependencyId = dependency.UniqueID?.Trim() ?? string.Empty;
                if (dependencyId.Length == 0)
                {
                    diagnostics.Add(Error("MOD_INVALID", $"Mod '{uniqueId}' dependency[{d}] has no UniqueID.", modId));
                    continue;
                }

                if (ContainsWhitespaceOrComma(dependencyId))
                {
                    diagnostics.Add(Error("MOD_INVALID", $"Mod '{uniqueId}' dependency[{d}] UniqueID '{dependencyId}' can't contain whitespace or commas.", modId));
                    continue;
                }

                if (!IsValidSlug(dependencyId))
                {
                    diagnostics.Add(Error("MOD_INVALID", $"Mod '{uniqueId}' dependency[{d}] UniqueID '{dependencyId}' is invalid (IDs must only contain letters, numbers, underscores, periods, or hyphens).", modId));
                    continue;
                }

                string? dependencyMinVersion = ValidateVersion(dependency.MinimumVersion, $"Mod '{uniqueId}' dependency '{dependencyId}' MinimumVersion", modId, required: false, diagnostics)?.ToString();
                dependencies.Add(new BakedModDependency(dependencyId, dependencyMinVersion, dependency.IsRequired));
            }

            string[] updateKeys = spec.UpdateKeys
                .Where(key => !string.IsNullOrWhiteSpace(key))
                .Select(key => key.Trim())
                .ToArray();

            if (contentPackFor is null && entryDll is null && entryDllPath is null)
                diagnostics.Add(Error("MOD_INVALID", $"Mod '{uniqueId}' must specify either EntryDll (assembly mod) or ContentPackFor (content pack).", modId));
            else if (contentPackFor is not null && (entryDll is not null || entryDllPath is not null))
                diagnostics.Add(Error("MOD_INVALID", $"Mod '{uniqueId}' cannot specify both EntryDll and ContentPackFor.", modId));

            if (CountErrors(diagnostics) > errorsBefore)
                continue;

            BakedModSpec normalizedSpec = spec with
            {
                UniqueID = uniqueId,
                Name = name,
                Author = author,
                Version = version ?? string.Empty,
                Description = NullIfWhiteSpace(spec.Description),
                Directory = NullIfWhiteSpace(spec.Directory),
                EntryDll = contentPackFor is null ? entryDll : null,
                EntryDllPath = entryDllPath,
                EntryType = explicitEntryType,
                MinimumApiVersion = minimumApiVersion,
                MinimumGameVersion = minimumGameVersion,
                ContentPackFor = contentPackFor,
                ContentPackForMinimumVersion = contentPackMinVersion,
                Dependencies = dependencies,
                UpdateKeys = updateKeys,
                HostDirectory = hostDirectories[i],
            };

            if (contentPackFor is not null)
            {
                if (explicitEntryType is not null)
                {
                    diagnostics.Add(Warning(
                        "CONTENT_PACK_ENTRY_TYPE_IGNORED",
                        $"Content pack '{uniqueId}' specifies EntryType '{explicitEntryType}', which is ignored.",
                        modId));
                }

                resolved.Add(new BakedResolvedMod
                {
                    Spec = normalizedSpec,
                    HostDirectory = hostDirectories[i],
                });
                continue;
            }

            // Assembly mod: locate the entry DLL.
            if (entryDll is null)
            {
                entryDll = CSharpText.GetLeafName(entryDllPath);
                normalizedSpec = normalizedSpec with { EntryDll = entryDll };
            }

            string? fullEntryDllPath = ResolveEntryDllPath(normalizedSpec, entryDll!, uniqueId, modId, diagnostics);
            if (fullEntryDllPath is null)
                continue;

            // Switch/SD paths are case-insensitive: resolve the real on-disk path even on case-sensitive hosts.
            string? existingEntryDllPath = PathUtilities.ResolveExistingPath(fullEntryDllPath);
            if (existingEntryDllPath is null)
            {
                diagnostics.Add(Error(
                    "ENTRY_DLL_NOT_FOUND",
                    $"Mod '{uniqueId}' EntryDll '{entryDll}' was not found at '{fullEntryDllPath}'.",
                    modId));
                continue;
            }

            fullEntryDllPath = existingEntryDllPath;

            // The emitted project and catalog reference an entry assembly by its simple name
            // (typeof(global::Namespace.ModEntry)), so two mods cannot share one assembly name:
            // both catalog entries would bind to the first DLL's entry type. Check this before
            // publicizing in place so a duplicate mod never mutates its source DLL.
            string? preAssemblyName = EntryTypeResolver.TryGetAssemblySimpleName(fullEntryDllPath);
            if (!string.IsNullOrEmpty(preAssemblyName) && assemblyNameOwners.TryGetValue(preAssemblyName, out var claimed))
            {
                diagnostics.Add(Error(
                    "DUPLICATE_ASSEMBLY_NAME",
                    $"Mod '{uniqueId}' entry assembly '{preAssemblyName}' ('{fullEntryDllPath}') has the same assembly name as mod '{claimed.UniqueId}' ('{claimed.Path}'); the baked catalog can reference only one assembly per simple name.",
                    modId));
                continue;
            }

            List<(string TypeName, string MethodName)>? modPatchMethods = null;
            if (appliedPatchMethods.Count > 0 && uniqueId.Length > 0)
                appliedPatchMethods.TryGetValue(uniqueId, out modPatchMethods);
            byte[]? originalBytes = null;
            EntryTypeResolution entryResolution = publicizeEntryTypes
                ? EntryTypeResolver.PublicizeIfNeeded(fullEntryDllPath, explicitEntryType, smapiAssemblyPath, modId ?? uniqueId, out originalBytes, entrySearchDirs, modPatchMethods)
                : EntryTypeResolver.Resolve(fullEntryDllPath, explicitEntryType, smapiAssemblyPath, modId ?? uniqueId, entrySearchDirs);
            if (originalBytes is not null)
            {
                if (entryResolution.Success)
                    publicizedFiles.Add((fullEntryDllPath, originalBytes));
                else
                    RestoreBytes(fullEntryDllPath, originalBytes);
            }
            if (!entryResolution.Success)
            {
                diagnostics.Add(entryResolution.Error!);
                continue;
            }

            string assemblyName = entryResolution.AssemblyName ?? string.Empty;
            if (preAssemblyName is null && assemblyName.Length > 0 && assemblyNameOwners.TryGetValue(assemblyName, out claimed))
            {
                RestoreAndForget(fullEntryDllPath, publicizedFiles);
                diagnostics.Add(Error(
                    "DUPLICATE_ASSEMBLY_NAME",
                    $"Mod '{uniqueId}' entry assembly '{assemblyName}' ('{fullEntryDllPath}') has the same assembly name as mod '{claimed.UniqueId}' ('{claimed.Path}'); the baked catalog can reference only one assembly per simple name.",
                    modId));
                continue;
            }

            if (assemblyName.Length > 0)
                assemblyNameOwners[assemblyName] = (uniqueId, fullEntryDllPath);

            // Hash the bytes that are actually compiled/AOTed (after any in-place publicize rewrite).
            string hash;
            try
            {
                hash = ComputeSha256(fullEntryDllPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                RestoreAndForget(fullEntryDllPath, publicizedFiles);
                diagnostics.Add(Error(
                    "ENTRY_DLL_READ_FAILED",
                    $"Could not read entry DLL '{fullEntryDllPath}' for mod '{uniqueId}': {ex.Message}",
                    modId));
                continue;
            }

            normalizedSpec = normalizedSpec with { EntryDllPath = fullEntryDllPath };
            resolved.Add(new BakedResolvedMod
            {
                Spec = normalizedSpec,
                HostDirectory = hostDirectories[i],
                EntryDllPath = fullEntryDllPath,
                EntryType = entryResolution.EntryType,
                AssemblyName = entryResolution.AssemblyName,
                Hash = hash,
            });
        }

        return resolved;
    }

    private static string[] AssignHostDirectories(IReadOnlyList<BakedModSpec> specs, string hostModsPath, IReadOnlyList<string> modRoots, List<BakingDiagnostic> diagnostics)
    {
        var initial = new string[specs.Count];
        for (int i = 0; i < specs.Count; i++)
        {
            BakedModSpec spec = specs[i];
            string fallbackLeaf = CSharpText.SanitizeFileComponent(spec.UniqueID, $"mod-{i + 1}");
            if (!string.IsNullOrWhiteSpace(spec.HostDirectory))
            {
                string explicitPath = CSharpText.NormalizeHostPath(spec.HostDirectory);
                if (explicitPath.Length == 0)
                {
                    diagnostics.Add(Error("INVALID_HOST_DIRECTORY", $"Mod '{spec.UniqueID}' has an empty HostDirectory.", NullIfWhiteSpace(spec.UniqueID)));
                    explicitPath = hostModsPath + "/" + fallbackLeaf;
                }

                initial[i] = explicitPath;
                continue;
            }

            // The launcher mirrors the romfs Mods tree verbatim to the SD card, so a mod nested under
            // grouping folders lives at <hostModsPath>/<relative path from mod root>, not at its leaf
            // name. Keep the relative path so DirectoryPath resolves to the real SD folder.
            string relativePath = GetRelativeModPath(spec.Directory, modRoots);
            if (relativePath.Length > 0)
            {
                initial[i] = hostModsPath + "/" + relativePath;
                continue;
            }

            string leaf = CSharpText.SanitizeFileComponent(CSharpText.GetLeafName(spec.Directory), fallbackLeaf);
            initial[i] = hostModsPath + "/" + leaf;
        }

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string directory in initial)
            counts[directory] = counts.TryGetValue(directory, out int count) ? count + 1 : 1;

        var assigned = new string[specs.Count];
        for (int i = 0; i < specs.Count; i++)
        {
            BakedModSpec spec = specs[i];
            string directory = initial[i];
            if (counts[directory] == 1)
            {
                assigned[i] = directory;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(spec.HostDirectory))
            {
                diagnostics.Add(Error("HOST_DIRECTORY_COLLISION", $"Host directory '{directory}' is assigned to more than one mod.", NullIfWhiteSpace(spec.UniqueID)));
                assigned[i] = directory;
                continue;
            }

            string uniqueLeaf = CSharpText.SanitizeFileComponent(spec.UniqueID, $"mod-{i + 1}");
            assigned[i] = hostModsPath + "/" + uniqueLeaf;
            diagnostics.Add(Warning(
                "HOST_DIRECTORY_COLLISION",
                $"Mod folder name collides with another mod; using host directory '{assigned[i]}' for '{spec.UniqueID}'.",
                NullIfWhiteSpace(spec.UniqueID)));
        }

        // Final pass: guarantee every mod gets a distinct host directory.
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < specs.Count; i++)
        {
            string directory = assigned[i];
            if (seen.TryGetValue(directory, out int count))
            {
                int suffix = count + 1;
                string adjusted;
                do
                {
                    adjusted = $"{directory}-{suffix}";
                    suffix++;
                }
                while (seen.ContainsKey(adjusted));

                seen[directory] = count + 1;
                seen[adjusted] = 1;
                assigned[i] = adjusted;
                diagnostics.Add(Warning(
                    "HOST_DIRECTORY_COLLISION",
                    $"Host directory '{directory}' collides with another mod; using '{adjusted}'.",
                    NullIfWhiteSpace(specs[i].UniqueID)));
            }
            else
            {
                seen[directory] = 1;
            }
        }

        return assigned;
    }

    private static string? ResolveEntryDllPath(
        BakedModSpec spec,
        string entryDll,
        string uniqueId,
        string? modId,
        List<BakingDiagnostic> diagnostics)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(spec.EntryDllPath))
            {
                string provided = spec.EntryDllPath.Trim();
                if (!Path.IsPathFullyQualified(provided) && !string.IsNullOrWhiteSpace(spec.Directory))
                    provided = Path.Combine(spec.Directory, provided);
                return Path.GetFullPath(provided);
            }

            if (string.IsNullOrWhiteSpace(spec.Directory))
            {
                diagnostics.Add(Error(
                    "MOD_DIRECTORY_REQUIRED",
                    $"Mod '{uniqueId}' has no Directory and no EntryDllPath; cannot locate EntryDll '{entryDll}'.",
                    modId));
                return null;
            }

            string directory = Path.GetFullPath(spec.Directory);
            string fullPath = Path.GetFullPath(Path.Combine(directory, entryDll));
            string prefix = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            // Mod trees are SD/FAT style case-insensitive on the Switch host; match that on every build host.
            StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            if (!fullPath.StartsWith(prefix, comparison))
            {
                diagnostics.Add(Error(
                    "ENTRY_DLL_OUTSIDE_MOD",
                    $"Mod '{uniqueId}' EntryDll '{entryDll}' resolves outside the mod directory.",
                    modId));
                return null;
            }

            return fullPath;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            diagnostics.Add(Error("ENTRY_DLL_INVALID_PATH", $"Mod '{uniqueId}' EntryDll path is invalid: {ex.Message}", modId));
            return null;
        }
    }

    private static BakedCatalogModRecord CreateModRecord(BakedResolvedMod mod) => new()
    {
        UniqueID = mod.Spec.UniqueID,
        Name = mod.Spec.Name,
        Version = mod.Spec.Version,
        Directory = mod.Spec.Directory ?? string.Empty,
        HostDirectory = mod.HostDirectory,
        IsContentPack = mod.IsContentPack,
        EntryType = mod.EntryType,
        AssemblyName = mod.AssemblyName,
        EntryDll = mod.IsContentPack ? null : mod.Spec.EntryDll,
        Hash = mod.Hash,
        ContentPackFor = mod.Spec.ContentPackFor,
    };

    private static SemanticVersion? ValidateVersion(
        string? rawValue,
        string context,
        string? modId,
        bool required,
        List<BakingDiagnostic> diagnostics)
    {
        string? text = NullIfWhiteSpace(rawValue);
        if (text is null)
        {
            if (required)
                diagnostics.Add(Error("MOD_INVALID_VERSION", $"{context} is required.", modId));
            return null;
        }

        if (!SemanticVersion.TryParse(text, out SemanticVersion parsed))
        {
            diagnostics.Add(Error("MOD_INVALID_VERSION", $"{context} '{text}' is not a valid semantic version.", modId));
            return null;
        }

        // SMAPI's ManifestValidator treats a 0.0.0 version (including 0.0 / 0.0.0.0 normalized) as missing.
        if (required && parsed.ToString() == "0.0.0")
        {
            diagnostics.Add(Error("MOD_INVALID_VERSION", $"{context} '{text}' is treated as missing by SMAPI (0.0.0 is not a valid version).", modId));
            return null;
        }

        if (parsed.Revision != 0)
        {
            diagnostics.Add(Warning(
                "MOD_NONSTANDARD_VERSION",
                $"{context} '{text}' has four numeric parts; the fourth part cannot be represented by StardewModdingAPI.SemanticVersion and will be dropped.",
                modId));
        }

        return parsed;
    }

    private static SemanticVersion? ParseHostVersion(string? value)
    {
        string? text = NullIfWhiteSpace(value);
        return text is not null && SemanticVersion.TryParse(text, out SemanticVersion parsed) ? parsed : null;
    }

    private static bool IsValidSlug(string value)
    {
        foreach (char ch in value)
        {
            if (!char.IsLetterOrDigit(ch) && ch is not ('_' or '.' or '-'))
                return false;
        }

        return value.Length > 0;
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

    /// <summary>
    /// Lenient-mode dependency propagation after per-mod resolution: when a mod is dropped during
    /// ResolveMods (version incompatibility, entry resolution failure, duplicate assembly, unreadable DLL),
    /// drop every surviving mod that transitively requires it (explicit required dependencies and
    /// ContentPackFor) with a diagnostic instead of emitting a catalog with unresolved required deps.
    /// </summary>
    private static List<BakedResolvedMod> PruneDependentsOfSkippedMods(
        IReadOnlyList<BakedModSpec> specs,
        List<BakedResolvedMod> resolved,
        List<(string Path, byte[] Original)> publicizedFiles,
        List<BakingDiagnostic> diagnostics)
    {
        var survivingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (BakedResolvedMod mod in resolved)
            survivingIds.Add(mod.Spec.UniqueID);

        var droppedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (BakedModSpec spec in specs)
        {
            string id = spec.UniqueID?.Trim() ?? string.Empty;
            if (id.Length > 0 && !survivingIds.Contains(id))
                droppedIds.Add(id);
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = resolved.Count - 1; i >= 0; i--)
            {
                BakedResolvedMod mod = resolved[i];
                string? missingDependency = null;
                foreach (BakedModDependency dependency in mod.Spec.Dependencies)
                {
                    if (!dependency.IsRequired)
                        continue;
                    string id = dependency.UniqueID?.Trim() ?? string.Empty;
                    if (id.Length > 0 && droppedIds.Contains(id))
                    {
                        missingDependency = id;
                        break;
                    }
                }

                if (missingDependency is null && !string.IsNullOrWhiteSpace(mod.Spec.ContentPackFor))
                {
                    string id = mod.Spec.ContentPackFor.Trim();
                    if (droppedIds.Contains(id))
                        missingDependency = id;
                }

                if (missingDependency is null)
                    continue;

                resolved.RemoveAt(i);
                droppedIds.Add(mod.Spec.UniqueID);
                if (mod.EntryDllPath is not null)
                    RestoreAndForget(mod.EntryDllPath, publicizedFiles);
                diagnostics.Add(Warning(
                    "MOD_DEPENDENCY_SKIPPED",
                    $"Mod '{mod.Spec.UniqueID}' was skipped because its required dependency '{missingDependency}' was skipped.",
                    NullIfWhiteSpace(mod.Spec.UniqueID)));
                changed = true;
            }
        }

        return resolved;
    }

    internal static void RestorePublicized(IReadOnlyList<(string Path, byte[] Original)> publicizedFiles)
    {
        foreach ((string path, byte[] original) in publicizedFiles)
            RestoreBytes(path, original);
    }

    private static void RestoreBytes(string path, byte[] original)
    {
        try
        {
            File.WriteAllBytes(path, original);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Best effort rollback; the original bytes were captured before the in-place rewrite.
        }
    }

    private static void RestoreAndForget(string path, List<(string Path, byte[] Original)> publicizedFiles)
    {
        for (int i = publicizedFiles.Count - 1; i >= 0; i--)
        {
            if (!PathComparerEquals(publicizedFiles[i].Path, path))
                continue;
            RestoreBytes(publicizedFiles[i].Path, publicizedFiles[i].Original);
            publicizedFiles.RemoveAt(i);
        }
    }

    /// <summary>
    /// stage_bake copies mod DLLs into a single aot-inputs directory keyed by file name; two different mods
    /// shipping DLLs with the same file name would silently lose one assembly from AOT. Report the collision
    /// early with both mods named so the build fails loudly (or the diagnostic is surfaced in lenient mode).
    /// </summary>
    private static void DetectDllNameCollisions(IReadOnlyList<BakedResolvedMod> resolvedMods, List<BakingDiagnostic> diagnostics)
    {
        var owners = new Dictionary<string, (string UniqueId, string Path)>(StringComparer.OrdinalIgnoreCase);
        foreach (BakedResolvedMod mod in resolvedMods)
        {
            if (mod.IsContentPack || string.IsNullOrWhiteSpace(mod.Spec.Directory))
                continue;

            string directory;
            try
            {
                directory = Path.GetFullPath(mod.Spec.Directory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!Directory.Exists(directory))
                continue;

            IEnumerable<string> dlls;
            try
            {
                dlls = Directory.EnumerateFiles(directory, "*.dll", SearchOption.AllDirectories)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string dll in dlls)
            {
                string fullPath = Path.GetFullPath(dll);
                string fileName = Path.GetFileName(fullPath);
                if (owners.TryGetValue(fileName, out var owner))
                {
                    if (PathComparerEquals(owner.Path, fullPath) || string.Equals(owner.UniqueId, mod.Spec.UniqueID, StringComparison.OrdinalIgnoreCase))
                        continue;
                    diagnostics.Add(Error(
                        "MOD_DLL_NAME_COLLISION",
                        $"Mods '{owner.UniqueId}' ('{owner.Path}') and '{mod.Spec.UniqueID}' ('{fullPath}') both ship a DLL named '{fileName}'; the AOT input folder is keyed by file name and would drop one assembly. Rename one of the DLLs so every assembly has a unique file name.",
                        mod.Spec.UniqueID));
                    continue;
                }

                owners[fileName] = (mod.Spec.UniqueID, fullPath);
            }
        }
    }

    private static bool PathComparerEquals(string left, string right)
        => string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string ComputeSha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }

    private static bool ContainsWhitespaceOrComma(string value)
    {
        foreach (char ch in value)
        {
            if (char.IsWhiteSpace(ch) || ch == ',')
                return true;
        }

        return false;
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

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool HasErrors(IReadOnlyList<BakingDiagnostic> diagnostics)
        => diagnostics.Any(diagnostic => diagnostic.Severity == BakingSeverity.Error);

    private static int CountErrors(List<BakingDiagnostic> diagnostics)
        => diagnostics.Count(diagnostic => diagnostic.Severity == BakingSeverity.Error);

    private static BakedCatalogGenerationResult Failed(List<BakingDiagnostic> diagnostics)
        => new() { Success = false, Diagnostics = diagnostics.ToArray() };

    private static BakingDiagnostic Error(string code, string message, string? modId = null) => new()
    {
        Severity = BakingSeverity.Error,
        Code = code,
        Message = message,
        ModId = modId,
    };

    private static BakingDiagnostic Warning(string code, string message, string? modId = null) => new()
    {
        Severity = BakingSeverity.Warning,
        Code = code,
        Message = message,
        ModId = modId,
    };
}
