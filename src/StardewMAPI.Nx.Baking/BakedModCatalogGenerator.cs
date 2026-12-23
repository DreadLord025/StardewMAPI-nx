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

        // 2. Resolve the mod specs (explicit list or discovery + dependency resolution).
        IReadOnlyList<BakedModSpec> specs = BakedModSetResolver.Resolve(options, diagnostics);
        if (HasErrors(diagnostics))
            return Failed(diagnostics);

        cancellationToken.ThrowIfCancellationRequested();

        // 3. Validate each spec, resolve entry types with Cecil and hash the entry DLLs.
        string[] hostDirectories = AssignHostDirectories(specs, hostModsPath, options.ModRoots, diagnostics);
        List<BakedResolvedMod> resolvedMods = ResolveMods(specs, hostDirectories, smapiPath, options.PublicizeEntryTypes, BuildEntrySearchDirs(specs, options, additionalReferences), new Dictionary<string, List<(string TypeName, string MethodName)>>(), diagnostics, cancellationToken);
        if (HasErrors(diagnostics))
            return Failed(diagnostics);

        // 4. Validate and normalize the optional Harmony patch plan.
        HarmonyPlanValidationResult planResult = HarmonyPlanValidator.Process(options.PatchPlanPath, diagnostics);
        if (!planResult.Success || HasErrors(diagnostics))
            return Failed(diagnostics);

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
        if (proxyResult.Failed || HasErrors(diagnostics))
            return Failed(diagnostics);

        cancellationToken.ThrowIfCancellationRequested();

        // 6. Emit the executable bootstrap entry point and embedded Switch host sources when enabled.
        BootstrapStepResult bootstrapResult = BootstrapIntegration.Run(options, renderedNamespace!, renderedClassName!, diagnostics);
        if (bootstrapResult.Failed || HasErrors(diagnostics))
            return Failed(diagnostics);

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
        };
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
        bool publicizeEntryTypes,
        IReadOnlyList<string> entrySearchDirs,
        Dictionary<string, List<(string TypeName, string MethodName)>> appliedPatchMethods,
        List<BakingDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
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
            else if (!seenIds.Add(uniqueId))
                diagnostics.Add(Error("DUPLICATE_MOD_ID", $"Duplicate UniqueID '{uniqueId}'; each mod may appear only once in the catalog.", modId));

            string name = spec.Name?.Trim() ?? string.Empty;
            if (name.Length == 0)
                diagnostics.Add(Error("MOD_INVALID", $"Mod '{uniqueId}' has no Name.", modId));

            // SMAPI does not require Author (several real mods omit it, e.g. VisitMountVapius); allow an empty author.
            string author = spec.Author?.Trim() ?? string.Empty;

            string? version = ValidateVersion(spec.Version, $"Mod '{uniqueId}' Version", modId, required: true, diagnostics);
            string? minimumApiVersion = ValidateVersion(spec.MinimumApiVersion, $"Mod '{uniqueId}' MinimumApiVersion", modId, required: false, diagnostics);
            string? minimumGameVersion = ValidateVersion(spec.MinimumGameVersion, $"Mod '{uniqueId}' MinimumGameVersion", modId, required: false, diagnostics);

            string? contentPackFor = NullIfWhiteSpace(spec.ContentPackFor);
            if (contentPackFor is not null && ContainsWhitespaceOrComma(contentPackFor))
                diagnostics.Add(Error("MOD_INVALID", $"Mod '{uniqueId}' ContentPackFor '{contentPackFor}' can't contain whitespace or commas.", modId));
            string? contentPackMinVersion = ValidateVersion(spec.ContentPackForMinimumVersion, $"Mod '{uniqueId}' ContentPackFor.MinimumVersion", modId, required: false, diagnostics);

            string? entryDll = NullIfWhiteSpace(spec.EntryDll);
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

                string? dependencyMinVersion = ValidateVersion(dependency.MinimumVersion, $"Mod '{uniqueId}' dependency '{dependencyId}' MinimumVersion", modId, required: false, diagnostics);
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

            if (!File.Exists(fullEntryDllPath))
            {
                diagnostics.Add(Error(
                    "ENTRY_DLL_NOT_FOUND",
                    $"Mod '{uniqueId}' EntryDll '{entryDll}' was not found at '{fullEntryDllPath}'.",
                    modId));
                continue;
            }

            string hash;
            try
            {
                hash = ComputeSha256(fullEntryDllPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                diagnostics.Add(Error(
                    "ENTRY_DLL_READ_FAILED",
                    $"Could not read entry DLL '{fullEntryDllPath}' for mod '{uniqueId}': {ex.Message}",
                    modId));
                continue;
            }

            List<(string TypeName, string MethodName)>? modPatchMethods = null;
            if (appliedPatchMethods.Count > 0 && uniqueId.Length > 0)
                appliedPatchMethods.TryGetValue(uniqueId, out modPatchMethods);
            EntryTypeResolution entryResolution = publicizeEntryTypes
                ? EntryTypeResolver.PublicizeIfNeeded(fullEntryDllPath, explicitEntryType, smapiAssemblyPath, modId ?? uniqueId, entrySearchDirs, modPatchMethods)
                : EntryTypeResolver.Resolve(fullEntryDllPath, explicitEntryType, smapiAssemblyPath, modId ?? uniqueId, entrySearchDirs);
            if (!entryResolution.Success)
            {
                diagnostics.Add(entryResolution.Error!);
                continue;
            }

            // The emitted project and catalog reference an entry assembly by its simple name
            // (typeof(global::Namespace.ModEntry)), so two mods cannot share one assembly name:
            // both catalog entries would bind to the first DLL's entry type.
            string assemblyName = entryResolution.AssemblyName ?? string.Empty;
            if (assemblyName.Length > 0 && assemblyNameOwners.TryGetValue(assemblyName, out var claimed))
            {
                diagnostics.Add(Error(
                    "DUPLICATE_ASSEMBLY_NAME",
                    $"Mod '{uniqueId}' entry assembly '{assemblyName}' ('{fullEntryDllPath}') has the same assembly name as mod '{claimed.UniqueId}' ('{claimed.Path}'); the baked catalog can reference only one assembly per simple name.",
                    modId));
                continue;
            }

            if (assemblyName.Length > 0)
                assemblyNameOwners[assemblyName] = (uniqueId, fullEntryDllPath);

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
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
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

    private static string? ValidateVersion(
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

        if (parsed.Revision != 0)
        {
            diagnostics.Add(Warning(
                "MOD_NONSTANDARD_VERSION",
                $"{context} '{text}' has four numeric parts; the fourth part cannot be represented by StardewModdingAPI.SemanticVersion and will be dropped.",
                modId));
        }

        return parsed.ToString();
    }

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
