using System.Globalization;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Offline Harmony prefix/postfix patch applier prototype.
/// Scans mod assemblies, resolves attribute patches against target assemblies,
/// injects calls into target IL with Mono.Cecil and writes patched copies of
/// modified target assemblies plus a <see cref="PatchApplicationReport"/>.
/// </summary>
public sealed class PatchApplier
{
    public PatchApplicationReport Apply(PatchApplyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            throw new ArgumentException("OutputDirectory is required.", nameof(options));
        }

        var outputDirectory = Path.GetFullPath(options.OutputDirectory);

        var report = new PatchApplicationReport
        {
            OutputDirectory = outputDirectory,
            ModAssemblies = options.ModAssemblyPaths.Select(p => Path.GetFullPath(p)).ToList(),
            TargetDirectories = options.TargetDirectories.Select(p => Path.GetFullPath(p)).ToList(),
            TranspilersEnabled = options.EnableTranspilers,
        };

        // Never allow the output directory to be one of the target directories: patched copies must go to a
        // separate directory so input targets are not overwritten and a second run cannot double-apply.
        // Canonical comparison resolves junctions/symlinks/8.3 aliases (the lexical path alone is bypassable).
        foreach (string targetDirectory in report.TargetDirectories)
        {
            if (CanonicalPath.AreEqual(outputDirectory, targetDirectory))
            {
                report.Errors.Add($"Output directory must differ from target directory '{targetDirectory}'; patched copies are written to a separate output directory and target inputs are never modified.");
                return report;
            }
        }

        Directory.CreateDirectory(outputDirectory);
        using var run = new ApplyRun(options, outputDirectory, report);
        return run.Execute();
    }

    private sealed class ApplyRun : IDisposable
    {
        private readonly PatchApplyOptions _options;
        private readonly string _outputDirectory;
        private readonly PatchApplicationReport _report;
        private readonly HarmonyAwareAssemblyResolver _resolver = new();
        private readonly HashSet<string> _searchDirectories = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<AssemblyDefinition> _modAssemblies = [];
        private readonly Dictionary<AssemblyDefinition, string> _modAssemblyPaths = [];
        private readonly List<ScannedPatch> _patches = [];
        private readonly Dictionary<string, TargetContext> _targetContexts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _targetPathsByAssembly = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _allTargetPaths = [];
        private readonly Dictionary<string, string> _writtenOutputs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HarmonyScanner _scanner = new();
        private readonly PatchForwarders _forwarders = new();
        private readonly TranspilerHostClient? _transpilerHost;
        private readonly ModOwnerResolver _ownerResolver;

        public ApplyRun(PatchApplyOptions options, string outputDirectory, PatchApplicationReport report)
        {
            _options = options;
            _outputDirectory = outputDirectory;
            _report = report;
            _transpilerHost = options.EnableTranspilers
                ? new TranspilerHostClient(options.TranspilerHostPath, options.TranspilerTimeoutSeconds)
                : null;
            _ownerResolver = BuildOwnerResolver(options);
        }

        private static IEnumerable<string> FindManifestsInDirectory(string directory)
        {
            string exact = Path.Combine(directory, "manifest.json");
            if (File.Exists(exact))
            {
                yield return exact;
                yield break;
            }

            List<string> matches;
            try
            {
                matches = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                    .Where(file => string.Equals(Path.GetFileName(file), "manifest.json", StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                yield break;
            }

            foreach (string match in matches)
            {
                yield return match;
            }
        }

        private static ModOwnerResolver BuildOwnerResolver(PatchApplyOptions options)
        {
            if (!string.IsNullOrWhiteSpace(options.ModsDirectory) && Directory.Exists(options.ModsDirectory))
            {
                return ModOwnerResolver.FromModsDirectory(options.ModsDirectory!);
            }

            var manifestPaths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var modPath in options.ModAssemblyPaths)
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(modPath));
                for (int depth = 0; depth < 3 && !string.IsNullOrEmpty(directory); depth++)
                {
                    foreach (var manifest in FindManifestsInDirectory(directory!))
                    {
                        if (seen.Add(Path.GetFullPath(manifest)))
                        {
                            manifestPaths.Add(manifest);
                        }
                    }

                    directory = Path.GetDirectoryName(directory);
                }
            }

            return manifestPaths.Count == 0
                ? ModOwnerResolver.Empty
                : ModOwnerResolver.FromManifestFiles(manifestPaths);
        }

        public PatchApplicationReport Execute()
        {
            DiscoverTargetAssemblies();
            ConfigureResolver();
            LoadModsAndScan();
            ProcessPatches();
            WriteOutputs();
            return _report;
        }

        public void Dispose()
        {
            foreach (var context in _targetContexts.Values)
            {
                try
                {
                    context.Assembly?.Dispose();
                }
                catch (Exception)
                {
                    // Best-effort cleanup only.
                }
            }

            foreach (var assembly in _modAssemblies)
            {
                try
                {
                    assembly.Dispose();
                }
                catch (Exception)
                {
                    // Best-effort cleanup only.
                }
            }

            _resolver.Dispose();
        }

        private void DiscoverTargetAssemblies()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var directory in _options.TargetDirectories)
            {
                var fullDirectory = Path.GetFullPath(directory);
                if (!Directory.Exists(fullDirectory))
                {
                    _report.Errors.Add($"Target directory not found: {fullDirectory}");
                    continue;
                }

                AddSearchDirectory(fullDirectory);
                foreach (var file in Directory.EnumerateFiles(fullDirectory, "*.dll", SearchOption.AllDirectories))
                {
                    var fullPath = Path.GetFullPath(file);
                    if (!seen.Add(fullPath))
                    {
                        continue;
                    }

                    if (!CanonicalPath.AreEqual(fullDirectory, _outputDirectory) &&
                        CanonicalPath.IsStrictlyUnder(fullPath, _outputDirectory))
                    {
                        // Never treat previous patcher output as an input target.
                        continue;
                    }

                    var fileDirectory = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(fileDirectory))
                    {
                        AddSearchDirectory(fileDirectory);
                    }

                    _allTargetPaths.Add(fullPath);
                    var assemblyName = TryGetAssemblySimpleName(fullPath);
                    if (assemblyName is null)
                    {
                        continue;
                    }

                    if (!_targetPathsByAssembly.TryGetValue(assemblyName, out var paths))
                    {
                        paths = [];
                        _targetPathsByAssembly[assemblyName] = paths;
                    }

                    paths.Add(fullPath);
                }
            }

            _allTargetPaths.Sort(StringComparer.OrdinalIgnoreCase);
        }

        private void ConfigureResolver()
        {
            // Prefer target and mod directories over the tool's own directory: the Patcher assembly
            // directory can contain fixture stand-ins (for example a stub StardewModdingAPI.dll in the
            // test runner) that must not shadow the real dependency next to a target or mod.
            foreach (var modPath in _options.ModAssemblyPaths)
            {
                var fullPath = Path.GetFullPath(modPath);
                var directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    AddSearchDirectory(directory);
                }
            }

            var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
            if (!string.IsNullOrEmpty(runtimeDirectory))
            {
                AddSearchDirectory(runtimeDirectory);
            }

            AddSearchDirectory(AppContext.BaseDirectory);

            foreach (var directory in _searchDirectories.ToList())
            {
                _resolver.AddSearchDirectory(directory);
            }
        }

        private void AddSearchDirectory(string directory)
        {
            if (Directory.Exists(directory))
            {
                _searchDirectories.Add(directory);
            }
        }

        private void LoadModsAndScan()
        {
            var readerParameters = new ReaderParameters
            {
                AssemblyResolver = _resolver,
                ReadSymbols = false,
                InMemory = true,
            };

            foreach (var modPath in _options.ModAssemblyPaths)
            {
                var fullPath = Path.GetFullPath(modPath);
                if (!File.Exists(fullPath))
                {
                    _report.Errors.Add($"Mod assembly not found: {fullPath}");
                    continue;
                }

                AssemblyDefinition assembly;
                try
                {
                    assembly = AssemblyDefinition.ReadAssembly(fullPath, readerParameters);
                }
                catch (Exception ex)
                {
                    _report.Errors.Add($"Failed to read mod assembly '{fullPath}': {ex.Message}");
                    continue;
                }

                _modAssemblies.Add(assembly);
                _modAssemblyPaths[assembly] = fullPath;
                _forwarders.SanitizeForwarders(assembly);
                try
                {
                    var scan = _scanner.ScanLoadedAssembly(assembly, fullPath);
                    _patches.AddRange(scan.Patches);
                    _report.DynamicCalls.AddRange(scan.Result.DynamicCalls);
                }
                catch (Exception ex)
                {
                    _report.Errors.Add($"Failed to scan mod assembly '{fullPath}': {ex.Message}");
                }
            }
        }

        private void ProcessPatches()
        {
            var groups = new Dictionary<MethodDefinition, List<(ResolvedPatch Resolved, PatchInjectionPlan Plan)>>();

            foreach (var patch in _patches)
            {
                var entry = new PatchApplicationEntry { Patch = patch.Info };

                if (!ValidatePatchMethodBasic(patch, out var basicReason, out bool basicUnsupported))
                {
                    entry.Reason = basicReason;
                    if (basicUnsupported)
                    {
                        // Record the resolved target signature when the target can still be resolved, so the
                        // exported plan's unsupported entry matches the runtime target string (CheckRuntimePatch
                        // reports Unsupported instead of NotPlanned). The patch is still never injected and never
                        // claims an output assembly.
                        TryResolvePatch(patch, entry, out _, out _, out _);
                        entry.OutputAssemblyPath = null;
                        _report.Unsupported.Add(entry);
                    }
                    else
                    {
                        _report.Skipped.Add(entry);
                    }

                    continue;
                }

                if (!TryResolvePatch(patch, entry, out var resolved, out var resolveReason, out bool resolveUnsupported))
                {
                    entry.Reason = resolveReason;
                    if (resolveUnsupported)
                    {
                        _report.Unsupported.Add(entry);
                    }
                    else
                    {
                        _report.Skipped.Add(entry);
                    }

                    continue;
                }

                if (!MethodInjector.TryCreatePlan(resolved!, out var plan, out var planReason, out bool planUnsupported))
                {
                    entry.Reason = planReason;
                    if (planUnsupported)
                    {
                        _report.Unsupported.Add(entry);
                    }
                    else
                    {
                        _report.Skipped.Add(entry);
                    }

                    continue;
                }

                if (!groups.TryGetValue(resolved!.TargetMethod, out var group))
                {
                    group = [];
                    groups[resolved.TargetMethod] = group;
                }

                group.Add((resolved, plan!));
            }

            foreach (var (method, group) in groups)
            {
                ApplyGroup(method, group);
            }
        }

        private bool ValidatePatchMethodBasic(ScannedPatch patch, out string reason, out bool unsupported)
        {
            reason = "";
            unsupported = true;
            var info = patch.Info;
            var method = patch.Method;

            // SaveSerializer.GetSerializer is called from Game1's static constructor (via
            // SerializableDictionary) before SMAPI loads any mods. Offline pre-application would
            // run the mod prefix before the mod exists/initialises its state (SpaceCore's
            // SaveGamePatcher.SerializerManager is still null), crashing startup. Leave this
            // patch to runtime (the no-JIT facade rejects dynamic patches; the vanilla serializer
            // is used for early static initialisation and JSON saves use SaveJsonCodec).
            if (string.Equals(info.TargetTypeName, "StardewValley.SaveSerialization.SaveSerializer", StringComparison.Ordinal)
                && string.Equals(info.TargetMethodName, "GetSerializer", StringComparison.Ordinal))
            {
                reason = "target SaveSerializer.GetSerializer runs during Game1 static initialization before mods are loaded; offline pre-application would execute the patch with uninitialized mod state (e.g. SpaceCore.SaveGamePatcher.SerializerManager is null)";
                unsupported = false;
                return false;
            }

            switch (info.PatchKind)
            {
                case PatchKind.Transpiler:
                    return ValidateTranspilerPatchMethod(patch, out reason, out unsupported);
            }

            if (!method.IsStatic)
            {
                reason = "instance patch methods are not supported (Harmony requires static patch methods: real Harmony throws ArgumentException 'Patch method … must be static'; use __instance/__state/static fields)";
                return false;
            }

            if (method.HasGenericParameters || IsInGenericType(method.DeclaringType))
            {
                reason = "generic patch methods/types are not supported by the offline patcher prototype";
                return false;
            }

            if (!HarmonyPatchRules.IsSupportedReturnType(info, out reason))
            {
                return false;
            }

            if (!HarmonyPatchRules.SupportedMethodTypes.Contains(info.TargetMethodType))
            {
                reason = $"Harmony MethodType '{info.TargetMethodType}' is not supported by the offline patcher prototype";
                return false;
            }

            unsupported = false;
            return true;
        }

        private bool ValidateTranspilerPatchMethod(ScannedPatch patch, out string reason, out bool unsupported)
        {
            reason = "";
            unsupported = true;
            var info = patch.Info;
            var method = patch.Method;

            if (_transpilerHost is null)
            {
                // Default behavior stays unchanged: transpilers are reported unsupported unless --transpilers is passed.
                reason = "transpiler patches are not supported by the offline patcher prototype (transpiler IL execution is unavailable); pass --transpilers to execute transpilers at build time in the offline host";
                return false;
            }

            if (!method.IsStatic)
            {
                reason = "Harmony requires static patch methods (transpiler '" + info.SourceType + "::" + info.SourceMethod + "' is not static; real Harmony throws ArgumentException 'Patch method … must be static')";
                return false;
            }

            if (method.HasGenericParameters || IsInGenericType(method.DeclaringType))
            {
                reason = "generic transpiler methods/types are not supported by the offline patcher prototype";
                return false;
            }

            if (!method.HasBody)
            {
                reason = "transpiler method has no IL body";
                return false;
            }

            if (!IsCodeInstructionEnumerableType(method.ReturnType, allowObjectOrNonGeneric: true))
            {
                reason = $"transpiler return type '{method.ReturnType.FullName}' is not supported (expected IEnumerable<CodeInstruction>)";
                return false;
            }

            foreach (var parameter in method.Parameters)
            {
                TypeReference parameterType = parameter.ParameterType;
                if (parameterType.FullName == "System.Reflection.Emit.ILGenerator" ||
                    parameterType.FullName is "System.Reflection.MethodBase" or "System.Reflection.MethodInfo" ||
                    IsCodeInstructionEnumerableType(parameterType, allowObjectOrNonGeneric: false))
                {
                    continue;
                }

                reason = $"transpiler parameter '{parameter.Name}' of type '{parameterType.FullName}' is not supported (expected IEnumerable<CodeInstruction>, ILGenerator or MethodBase)";
                return false;
            }

            if (string.IsNullOrWhiteSpace(info.SourceAssemblyPath) || !File.Exists(info.SourceAssemblyPath))
            {
                reason = $"transpiler assembly '{info.SourceAssembly}' is not available on disk for the offline host";
                return false;
            }

            unsupported = false;
            return true;
        }

        private static bool IsCodeInstructionEnumerableType(TypeReference type, bool allowObjectOrNonGeneric)
        {
            if (allowObjectOrNonGeneric && type.FullName is "System.Object" or "System.Collections.IEnumerable")
            {
                return true;
            }

            if (type is not GenericInstanceType generic)
            {
                return false;
            }

            string elementType = generic.ElementType.FullName;
            if (elementType is not (
                "System.Collections.Generic.IEnumerable`1" or
                "System.Collections.Generic.List`1" or
                "System.Collections.Generic.IList`1" or
                "System.Collections.Generic.ICollection`1" or
                "System.Collections.Generic.IReadOnlyList`1" or
                "System.Collections.Generic.IReadOnlyCollection`1"))
            {
                return false;
            }

            return generic.GenericArguments.Count == 1 &&
                   generic.GenericArguments[0].FullName == "HarmonyLib.CodeInstruction";
        }

        private bool TryResolvePatch(
            ScannedPatch patch,
            PatchApplicationEntry entry,
            out ResolvedPatch? resolved,
            out string reason,
            out bool unsupported)
        {
            resolved = null;
            reason = "";
            unsupported = false;
            var info = patch.Info;

            if (string.IsNullOrWhiteSpace(info.TargetTypeName))
            {
                reason = "patch does not specify a target type";
                return false;
            }

            TargetContext context;
            TypeDefinition? targetType;

            if (!string.IsNullOrWhiteSpace(info.TargetAssembly))
            {
                if (!_targetPathsByAssembly.TryGetValue(info.TargetAssembly!, out var paths) || paths.Count == 0)
                {
                    reason = $"target assembly '{info.TargetAssembly}' was not found in the target directories";
                    return false;
                }

                if (paths.Count > 1)
                {
                    reason = $"target assembly '{info.TargetAssembly}' is ambiguous across target directories: {string.Join(", ", paths)}";
                    return false;
                }

                context = GetTargetContext(paths[0]);
                if (context.Module is null)
                {
                    reason = $"failed to load target assembly '{paths[0]}': {context.LoadError}";
                    return false;
                }

                targetType = FindType(context.Module, info.TargetTypeName);
                if (targetType is null)
                {
                    reason = $"target type '{info.TargetTypeName}' was not found in assembly '{info.TargetAssembly}'";
                    return false;
                }
            }
            else
            {
                var matches = new List<(TargetContext Context, TypeDefinition Type)>();
                var loadErrors = new List<string>();
                foreach (var path in _allTargetPaths)
                {
                    var candidateContext = GetTargetContext(path);
                    if (candidateContext.Module is null)
                    {
                        loadErrors.Add($"{Path.GetFileName(path)}: {candidateContext.LoadError}");
                        continue;
                    }

                    var candidateType = FindType(candidateContext.Module, info.TargetTypeName);
                    if (candidateType is not null)
                    {
                        matches.Add((candidateContext, candidateType));
                    }
                }

                if (matches.Count == 0)
                {
                    reason = loadErrors.Count == 0
                        ? $"target type '{info.TargetTypeName}' was not found in any target assembly"
                        : $"target type '{info.TargetTypeName}' was not found in any target assembly (load errors: {string.Join("; ", loadErrors)})";
                    return false;
                }

                if (matches.Count > 1)
                {
                    reason = $"target type '{info.TargetTypeName}' is ambiguous across target assemblies: {string.Join(", ", matches.Select(m => m.Context.SourcePath))}";
                    return false;
                }

                (context, targetType) = matches[0];
            }

            if (context.Failed)
            {
                reason = $"target assembly processing failed earlier: {context.FailureReason}";
                return false;
            }

            if (!TryFindTargetMethod(targetType, info, patch.Method.Name, out var targetMethod, out var declaringType, out reason, out unsupported))
            {
                return false;
            }

            entry.ResolvedTargetType = HarmonyTypeNames.NormalizeTypeName(declaringType!.FullName);
            entry.ResolvedTargetMethod = $"{entry.ResolvedTargetType}::{targetMethod!.Name}({string.Join(",", targetMethod.Parameters.Select(p => HarmonyTypeNames.NormalizeTypeName(p.ParameterType.FullName)))})";
            entry.TargetAssemblyPath = context.SourcePath;
            entry.OutputAssemblyPath = context.OutputPath;

            resolved = new ResolvedPatch
            {
                ScannedPatch = patch,
                Target = context,
                TargetType = declaringType,
                TargetMethod = targetMethod,
                Entry = entry,
            };
            return true;
        }

        private static bool TryFindTargetMethod(
            TypeDefinition type,
            HarmonyPatchInfo info,
            string patchMethodName,
            out MethodDefinition? method,
            out TypeDefinition? declaringType,
            out string reason,
            out bool unsupported)
        {
            method = null;
            declaringType = null;
            reason = "";
            unsupported = false;

            string methodType = info.TargetMethodType;
            string? requestedName = info.TargetMethodName;
            if (methodType == "Normal" && string.IsNullOrEmpty(requestedName))
            {
                requestedName = patchMethodName;
            }

            List<MethodDefinition> nameCandidates;
            switch (methodType)
            {
                case "Normal":
                    if (string.IsNullOrEmpty(requestedName))
                    {
                        reason = "patch does not specify a target method name";
                        return false;
                    }

                    bool filterNormalParameters = info.TargetParameterTypesSpecified || info.TargetParameterTypes.Count > 0;
                    nameCandidates = FindNormalMethods(type, requestedName, info.TargetDeclaredOnly, filterNormalParameters ? info.TargetParameterTypes : null);
                    if (nameCandidates.Count == 0)
                    {
                        reason = filterNormalParameters
                            ? $"no overload of '{type.FullName}::{requestedName}' matches parameter types ({string.Join(", ", info.TargetParameterTypes)})"
                            : $"target method '{type.FullName}::{requestedName}' was not found";
                        return false;
                    }

                    if (!filterNormalParameters && nameCandidates.Count > 1)
                    {
                        // Harmony/AccessTools.Method retries with Type.EmptyTypes on an ambiguous match:
                        // when a parameterless overload exists, it is the deterministic target.
                        List<MethodDefinition> parameterless = nameCandidates.Where(static candidate => candidate.Parameters.Count == 0).ToList();
                        if (parameterless.Count == 1)
                        {
                            nameCandidates = parameterless;
                        }
                    }

                    break;

                case "Getter":
                    if (string.IsNullOrEmpty(info.TargetMethodName))
                    {
                        reason = "Getter patch does not specify a target property name";
                        return false;
                    }

                    nameCandidates = FindPropertyAccessors(type, info.TargetMethodName, getter: true, info.TargetDeclaredOnly);
                    if (nameCandidates.Count == 0)
                    {
                        reason = $"target property getter '{type.FullName}::{info.TargetMethodName}' was not found";
                        return false;
                    }

                    break;

                case "Setter":
                    if (string.IsNullOrEmpty(info.TargetMethodName))
                    {
                        reason = "Setter patch does not specify a target property name";
                        return false;
                    }

                    nameCandidates = FindPropertyAccessors(type, info.TargetMethodName, getter: false, info.TargetDeclaredOnly);
                    if (nameCandidates.Count == 0)
                    {
                        reason = $"target property setter '{type.FullName}::{info.TargetMethodName}' was not found";
                        return false;
                    }

                    break;

                case "Constructor":
                    bool constructorTypesSpecified = info.TargetParameterTypesSpecified || info.TargetParameterTypes.Count > 0;
                    nameCandidates = type.Methods
                        .Where(m => m.IsConstructor && !m.IsStatic && (!constructorTypesSpecified ? m.Parameters.Count == 0 : true))
                        .ToList();
                    if (nameCandidates.Count == 0)
                    {
                        reason = constructorTypesSpecified
                            ? $"target type '{type.FullName}' has no instance constructor"
                            : $"target type '{type.FullName}' has no parameterless constructor";
                        return false;
                    }

                    break;

                case "StaticConstructor":
                    nameCandidates = type.Methods.Where(m => m.IsConstructor && m.IsStatic).ToList();
                    if (nameCandidates.Count == 0)
                    {
                        reason = $"target type '{type.FullName}' has no static constructor";
                        return false;
                    }

                    break;

                default:
                    unsupported = true;
                    reason = $"Harmony MethodType '{methodType}' is not supported by the offline patcher prototype";
                    return false;
            }

            var filtered = nameCandidates;
            if (info.TargetParameterTypesSpecified || info.TargetParameterTypes.Count > 0)
            {
                filtered = nameCandidates
                    .Where(m => ParametersMatch(m, info.TargetParameterTypes))
                    .ToList();
                if (filtered.Count == 0)
                {
                    reason = $"no overload of '{type.FullName}::{requestedName ?? methodType}' matches parameter types ({string.Join(", ", info.TargetParameterTypes)})";
                    return false;
                }
            }

            if (filtered.Count > 1)
            {
                reason = $"target method '{type.FullName}::{requestedName ?? methodType}' is ambiguous ({filtered.Count} candidates); specify parameter types in [HarmonyPatch]";
                return false;
            }

            var candidate = filtered[0];
            if (!candidate.HasBody || candidate.IsAbstract || candidate.IsPInvokeImpl)
            {
                reason = $"target method '{MethodInjector.FormatMethod(candidate)}' has no IL body";
                return false;
            }

            if (candidate.HasGenericParameters || IsInGenericType(candidate.DeclaringType))
            {
                unsupported = true;
                reason = $"target method '{MethodInjector.FormatMethod(candidate)}' is generic; generic targets are not supported by the offline patcher prototype";
                return false;
            }

            if (candidate.ReturnType is ByReferenceType or PointerType or FunctionPointerType or GenericParameter)
            {
                unsupported = true;
                reason = $"target method '{MethodInjector.FormatMethod(candidate)}' has unsupported return type '{candidate.ReturnType.FullName}'";
                return false;
            }

            // Targets with existing exception handlers are supported by the EH-aware injector
            // (MethodInjector.EmitForExceptionHandlers); a ret inside a finally/fault/filter handler is
            // rejected per group by MethodInjector.ValidateTargetForInjection only when postfix/finalizer
            // injection has to rewrite returns, so transpiler-only and prefix-only patches on EH methods
            // still apply.
            method = candidate;
            declaringType = candidate.DeclaringType;
            return true;
        }

        private static List<MethodDefinition> FindNormalMethods(TypeDefinition type, string name, bool declaredOnly = false, IReadOnlyList<string>? expectedParameterTypes = null)
        {
            var found = new List<MethodDefinition>();
            TypeDefinition? current = type;
            int guard = 0;
            while (current is not null && guard++ < 64)
            {
                foreach (var candidate in current.Methods)
                {
                    if (!candidate.IsConstructor
                        && candidate.Name == name
                        && (expectedParameterTypes is null || ParametersMatch(candidate, expectedParameterTypes)))
                    {
                        found.Add(candidate);
                    }
                }

                if (found.Count > 0 || declaredOnly)
                {
                    break;
                }

                var baseReference = current.BaseType;
                if (baseReference is null)
                {
                    break;
                }

                var baseType = TypeCompat.Resolve(baseReference);
                if (baseType is null || baseType.Module != type.Module)
                {
                    // Methods inherited from another assembly are left to that assembly's own target pass.
                    break;
                }

                current = baseType;
            }

            return found;
        }

        private static List<MethodDefinition> FindPropertyAccessors(TypeDefinition type, string propertyName, bool getter, bool declaredOnly = false)
        {
            var found = new List<MethodDefinition>();
            TypeDefinition? current = type;
            int guard = 0;
            while (current is not null && guard++ < 64)
            {
                foreach (var property in current.Properties)
                {
                    if (property.Name != propertyName)
                    {
                        continue;
                    }

                    var accessor = getter ? property.GetMethod : property.SetMethod;
                    if (accessor is not null)
                    {
                        found.Add(accessor);
                    }
                }

                if (found.Count > 0 || declaredOnly)
                {
                    break;
                }

                var baseReference = current.BaseType;
                if (baseReference is null)
                {
                    break;
                }

                var baseType = TypeCompat.Resolve(baseReference);
                if (baseType is null || baseType.Module != type.Module)
                {
                    break;
                }

                current = baseType;
            }

            return found;
        }

        private static bool ParametersMatch(MethodDefinition method, IReadOnlyList<string> expectedParameterTypes)
        {
            if (method.Parameters.Count != expectedParameterTypes.Count)
            {
                return false;
            }

            for (int i = 0; i < expectedParameterTypes.Count; i++)
            {
                string actual = TypeCompat.Normalize(method.Parameters[i].ParameterType.FullName);
                string expected = TypeCompat.Normalize(expectedParameterTypes[i]);
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private void ApplyGroup(MethodDefinition method, List<(ResolvedPatch Resolved, PatchInjectionPlan Plan)> plans)
        {
            var context = plans[0].Resolved.Target;
            if (context.Failed)
            {
                foreach (var item in plans)
                {
                    var entry = item.Resolved.Entry;
                    entry.Reason = $"target assembly processing failed earlier: {context.FailureReason}";
                    entry.OutputAssemblyPath = null;
                    _report.Skipped.Add(entry);
                }

                return;
            }

            // Transpilers run first: the offline host executes the chain on the on-disk target method and the
            // resulting IL replaces the in-memory body; prefix/postfix/finalizer injection then runs on the
            // rewritten body (and on the EH-aware path when the body has exception handlers after import).
            var transpilerPlans = SortKind(plans, PatchKind.Transpiler);
            var prefixPlans = SortKind(plans, PatchKind.Prefix);
            var postfixPlans = SortKind(plans, PatchKind.Postfix);
            var finalizerPlans = SortKind(plans, PatchKind.Finalizer);
            var appliedTranspilers = new List<(ResolvedPatch Resolved, TranspilerRunInfo Run)>();
            var sortedPlans = plans;

            if (transpilerPlans.Count > 0)
            {
                if (ApplyTranspilerChain(method, context, transpilerPlans, out TranspilerRunInfo? runInfo, out string failureReason))
                {
                    if (!context.ModifiedMethods.Contains(method))
                        context.ModifiedMethods.Add(method);
                    foreach (var item in transpilerPlans)
                    {
                        appliedTranspilers.Add((item.Resolved, runInfo!));
                    }
                }
                else
                {
                    // Degraded mode: a failing transpiler chain leaves the original body untouched and is
                    // reported unsupported; other kinds on the same target still apply.
                    foreach (var item in transpilerPlans)
                    {
                        var entry = item.Resolved.Entry;
                        entry.Reason = failureReason;
                        entry.OutputAssemblyPath = null;
                        _report.Unsupported.Add(entry);
                        _report.Warnings.Add(
                            $"transpiler '{item.Resolved.Info.SourceType}:{item.Resolved.Info.SourceMethod}' on " +
                            $"'{method.DeclaringType.FullName}::{method.Name}' was skipped (original method kept): {failureReason}");
                    }
                }
            }

            if (prefixPlans.Count > 0 || postfixPlans.Count > 0 || finalizerPlans.Count > 0)
            {
                ApplyInjectionPlans(
                    method,
                    context,
                    prefixPlans,
                    postfixPlans,
                    finalizerPlans,
                    appliedTranspilers);
            }

            foreach (var (resolved, run) in appliedTranspilers)
            {
                var entry = resolved.Entry;
                entry.OutputAssemblyPath = context.OutputPath;
                entry.Reason = DescribeTranspilerRun(run);
                entry.TranspilerRun = run;
                context.AppliedEntries.Add(entry);
                context.Dirty = true;
                _report.Applied.Add(entry);
            }
        }

        private List<(ResolvedPatch Resolved, PatchInjectionPlan Plan)> SortKind(
            List<(ResolvedPatch Resolved, PatchInjectionPlan Plan)> plans,
            PatchKind kind)
        {
            var filtered = plans.Where(p => p.Resolved.Info.PatchKind == kind).ToList();
            return HarmonyPatchSorter.Sort(filtered, resolved => _ownerResolver.Resolve(resolved.Info.SourceAssembly));
        }

        private void ApplyInjectionPlans(
            MethodDefinition method,
            TargetContext context,
            List<(ResolvedPatch Resolved, PatchInjectionPlan Plan)> prefixEntries,
            List<(ResolvedPatch Resolved, PatchInjectionPlan Plan)> postfixEntries,
            List<(ResolvedPatch Resolved, PatchInjectionPlan Plan)> finalizerEntries,
            List<(ResolvedPatch Resolved, TranspilerRunInfo Run)> appliedTranspilers)
        {
            var stateResolution = MethodInjector.ResolveState(
                prefixEntries.Select(p => p.Plan).ToList(),
                postfixEntries.Select(p => p.Plan).ToList(),
                finalizerEntries.Select(p => p.Plan).ToList());
            var rejected = stateResolution.Rejections
                .Select(r => r.Plan)
                .ToHashSet();

            foreach (var rejection in stateResolution.Rejections)
            {
                var rejectedEntry = rejection.Plan.Resolved.Entry;
                rejectedEntry.Reason = rejection.Reason;
                rejectedEntry.OutputAssemblyPath = null;
                _report.Unsupported.Add(rejectedEntry);
            }

            var activePrefixes = prefixEntries.Where(p => !rejected.Contains(p.Plan)).ToList();
            var activePostfixes = postfixEntries.Where(p => !rejected.Contains(p.Plan)).ToList();
            var activeFinalizers = finalizerEntries.Where(p => !rejected.Contains(p.Plan)).ToList();
            var activeEntries = activePrefixes.Concat(activePostfixes).Concat(activeFinalizers).ToList();

            if (activeEntries.Count > 0 &&
                !MethodInjector.ValidateTargetForInjection(method, activeEntries.Select(p => p.Plan).ToList(), out string validationReason))
            {
                foreach (var item in activeEntries)
                {
                    var entry = item.Resolved.Entry;
                    entry.Reason = validationReason;
                    entry.OutputAssemblyPath = null;
                    _report.Unsupported.Add(entry);
                }

                return;
            }

            if (activeEntries.Count == 0)
            {
                return;
            }

            // Harmony runs void postfixes before pass-through postfixes (AddPostfixes(false) then (true)),
            // preserving each group's priority/before-after order.
            var orderedPostfixes = activePostfixes
                .Where(p => !p.Plan.PassThroughResult)
                .Concat(activePostfixes.Where(p => p.Plan.PassThroughResult))
                .ToList();

            int returnPoints;
            try
            {
                returnPoints = MethodInjector.Emit(
                    method,
                    context.Module!,
                    activePrefixes.Select(p => p.Plan).ToList(),
                    orderedPostfixes.Select(p => p.Plan).ToList(),
                    activeFinalizers.Select(p => p.Plan).ToList(),
                    stateResolution,
                    _forwarders);
            }
            catch (Exception ex)
            {
                context.Failed = true;
                context.FailureReason = ex.Message;
                _report.Errors.Add($"Failed to inject patches into '{MethodInjector.FormatMethod(method)}' in '{context.SourcePath}': {ex.Message}");
                foreach (var (transpilerResolved, _) in appliedTranspilers)
                {
                    var transpilerEntry = transpilerResolved.Entry;
                    transpilerEntry.Reason = $"transpiler ran in memory but prefix/postfix/finalizer injection failed; target assembly was not written: {ex.Message}";
                    transpilerEntry.OutputAssemblyPath = null;
                    _report.Skipped.Add(transpilerEntry);
                }

                appliedTranspilers.Clear();
                foreach (var item in activeEntries)
                {
                    var entry = item.Resolved.Entry;
                    entry.Reason = $"application failed; target assembly was not written: {ex.Message}";
                    entry.OutputAssemblyPath = null;
                    _report.Skipped.Add(entry);
                }

                return;
            }

            if (!context.ModifiedMethods.Contains(method))
                context.ModifiedMethods.Add(method);

            foreach (var (resolved, plan) in activeEntries)
            {
                var entry = resolved.Entry;
                entry.OutputAssemblyPath = context.OutputPath;
                entry.Reason = resolved.Info.PatchKind switch
                {
                    PatchKind.Prefix => plan.PrefixReturnsBool
                        ? "prefix injected at method entry (bool guard skips original when false)"
                        : "prefix injected at method entry",
                    PatchKind.Postfix => $"postfix injected at {returnPoints} return point(s)",
                    PatchKind.Finalizer => "finalizer injected (target body wrapped in try/catch; exception replacement/suppression)",
                    _ => entry.Reason,
                };

                context.AppliedEntries.Add(entry);
                context.Dirty = true;
                _report.Applied.Add(entry);
            }
        }

        private bool ApplyTranspilerChain(
            MethodDefinition method,
            TargetContext context,
            List<(ResolvedPatch Resolved, PatchInjectionPlan Plan)> transpilerPlans,
            out TranspilerRunInfo? runInfo,
            out string failureReason)
        {
            runInfo = null;
            failureReason = "";
            if (_transpilerHost is null)
            {
                failureReason = "transpiler execution is disabled (enable PatchApplyOptions.EnableTranspilers / --transpilers)";
                return false;
            }

            if (context.Module is null)
            {
                failureReason = "target module is not loaded";
                return false;
            }

            var probeDirectories = new List<string>();
            void AddDirectory(string? directory)
            {
                if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                {
                    probeDirectories.Add(Path.GetFullPath(directory!));
                }
            }

            AddDirectory(Path.GetDirectoryName(context.SourcePath));
            foreach (string directory in _options.TargetDirectories)
            {
                AddDirectory(directory);
            }

            foreach (string modPath in _options.ModAssemblyPaths)
            {
                AddDirectory(Path.GetDirectoryName(Path.GetFullPath(modPath)));
            }

            foreach (string probeDirectory in _options.TranspilerProbeDirectories)
            {
                AddDirectory(probeDirectory);
            }

            var job = new TranspilerJob
            {
                TargetAssembly = Path.GetFullPath(context.SourcePath),
                TargetType = HarmonyTypeNames.NormalizeTypeName(method.DeclaringType.FullName),
                TargetMethod = method.Name,
                TargetParameters = method.Parameters.Select(p => HarmonyTypeNames.NormalizeTypeName(p.ParameterType.FullName)).ToList(),
                TargetMetadataToken = method.MetadataToken.ToInt32(),
                ProbeDirectories = probeDirectories.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            };

            for (int i = 0; i < transpilerPlans.Count; i++)
            {
                ResolvedPatch resolved = transpilerPlans[i].Resolved;
                MethodDefinition patchMethod = resolved.ScannedPatch.Method;
                string? assemblyPath = resolved.Info.SourceAssemblyPath;
                if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
                {
                    failureReason = $"transpiler assembly '{resolved.Info.SourceAssembly}' could not be located on disk for the offline host";
                    return false;
                }

                job.Transpilers.Add(new TranspilerJobItem
                {
                    Id = i.ToString(CultureInfo.InvariantCulture),
                    Assembly = Path.GetFullPath(assemblyPath!),
                    Type = HarmonyTypeNames.NormalizeTypeName(patchMethod.DeclaringType.FullName),
                    Method = patchMethod.Name,
                    ParameterTypes = patchMethod.Parameters.Select(p => HarmonyTypeNames.NormalizeTypeName(p.ParameterType.FullName)).ToList(),
                });
            }

            TranspilerHostResult hostResult = _transpilerHost.Run(job);
            if (!hostResult.Success || hostResult.Result is null)
            {
                failureReason = $"transpiler chain failed: {hostResult.Error}";
                return false;
            }

            TranspilerResult result = hostResult.Result;
            if (!string.Equals(result.Schema, TranspilerProtocol.ResultSchema, StringComparison.Ordinal))
            {
                failureReason = $"transpiler host returned unexpected schema '{result.Schema}'";
                return false;
            }

            var resolver = new CecilTypeResolver(context.Module, _resolver, KnownModules);
            TranspilerImportResult import = TranspilerIlImporter.Import(method, context.Module, result, resolver);
            if (!import.Success)
            {
                failureReason = $"transpiler output could not be applied: {import.Error}";
                return false;
            }

            runInfo = new TranspilerRunInfo
            {
                Host = "harmony-" + (result.HarmonyVersion ?? "unknown"),
                HostPath = hostResult.HostPath ?? "",
                HarmonyVersion = result.HarmonyVersion,
                Runtime = result.Runtime,
                InstructionsBefore = result.Steps.Count > 0 ? result.Steps[0].Before : import.Instructions,
                InstructionsAfter = import.Instructions,
                ExceptionHandlers = import.ExceptionHandlers,
                NewLocals = import.NewLocals,
                RepairedConversions = import.RepairedConversions,
                DurationMs = hostResult.DurationMs,
                Steps = result.Steps
                    .Select(step => new TranspilerStepInfo { Transpiler = step.Transpiler, Before = step.Before, After = step.After, ReturnedNull = step.ReturnedNull })
                    .ToList(),
            };
            return true;
        }

        private IReadOnlyList<ModuleDefinition> KnownModules()
        {
            var modules = new List<ModuleDefinition>();
            foreach (var context in _targetContexts.Values)
            {
                if (context.Module is not null)
                {
                    modules.Add(context.Module);
                }
            }

            foreach (var assembly in _modAssemblies)
            {
                modules.Add(assembly.MainModule);
            }

            return modules;
        }

        private static string DescribeTranspilerRun(TranspilerRunInfo run)
        {
            string steps = string.Join(" -> ", run.Steps.Select(step =>
                $"{step.Transpiler} ({step.Before}->{step.After}{(step.ReturnedNull ? ", returned null" : "")})"));
            string repaired = run.RepairedConversions > 0
                ? $"; repaired {run.RepairedConversions} mixed-type numeric conversion(s)"
                : "";
            return $"transpiler chain applied by {run.Host} on .NET {run.Runtime}: {steps}{repaired}; " +
                   $"{run.InstructionsAfter} instruction(s), {run.ExceptionHandlers} exception handler(s), {run.NewLocals} new local(s)";
        }

        private sealed record PendingWrite(string TempPath, string Destination, TargetContext? Context, string? SourcePath = null);

        private void WriteOutputs()
        {
            foreach (var context in _targetContexts.Values)
            {
                if (context.Dirty && context.Module is not null)
                    _forwarders.RedirectNonPublicModCalls(context.Module, _modAssemblies);
            }

            // Stage every target and modified mod copy to a temporary file first; only when all writes and
            // verifications succeeded are the temporary files moved into place (input mods stay untouched).
            var pending = new List<PendingWrite>();
            foreach (var context in _targetContexts.Values.OrderBy(c => c.SourcePath, StringComparer.OrdinalIgnoreCase))
            {
                if (context.Failed)
                {
                    ReclassifyAppliedAsSkipped(context, $"target assembly processing failed; output was not written: {context.FailureReason}");
                    continue;
                }

                if (!context.Dirty || context.Assembly is null || context.Module is null)
                {
                    continue;
                }

                StageWriteContext(context, pending);
            }

            StageModForwarders(pending);

            if (_report.Errors.Count > 0)
            {
                foreach (PendingWrite item in pending)
                {
                    TryDelete(item.TempPath);
                    if (item.Context is not null)
                    {
                        ReclassifyAppliedAsSkipped(item.Context, $"output was not written: another error aborted the write ({string.Join("; ", _report.Errors.Take(2))})");
                    }
                }

                return;
            }

            // Commit patched mod copies first: if a mod copy write fails, no target assembly claiming to call
            // its forwarders has been committed yet and all remaining target entries can be reclassified.
            var commitOrder = pending.OrderBy(static item => item.Context is null ? 0 : 1).ToList();
            for (int i = 0; i < commitOrder.Count; i++)
            {
                PendingWrite item = commitOrder[i];
                try
                {
                    ReplaceFileWithRetry(item.TempPath, item.Destination);
                    if (item.Context is null)
                    {
                        _report.ModAssembliesWritten.Add(item.Destination);
                        if (item.SourcePath is not null)
                        {
                            _report.ModAssemblySources[item.Destination] = item.SourcePath;
                        }
                    }
                    else
                    {
                        _writtenOutputs[item.Destination] = item.Context.SourcePath;
                        _report.TargetAssembliesWritten.Add(item.Destination);
                    }
                }
                catch (Exception ex)
                {
                    _report.Errors.Add($"Failed to write '{item.Destination}': {ex.Message}");
                    for (int j = i; j < commitOrder.Count; j++)
                    {
                        PendingWrite pendingItem = commitOrder[j];
                        TryDelete(pendingItem.TempPath);
                        if (pendingItem.Context is not null)
                        {
                            pendingItem.Context.Failed = true;
                            pendingItem.Context.FailureReason = ex.Message;
                            ReclassifyAppliedAsSkipped(pendingItem.Context, $"output write failed; assembly was not written: {ex.Message}");
                        }
                    }

                    break;
                }
            }
        }

        private void StageModForwarders(List<PendingWrite> pending)
        {
            if (_forwarders.ModifiedAssemblies.Count == 0)
            {
                return;
            }

            string modsDirectory = Path.Combine(_outputDirectory, "mods");
            var usedDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AssemblyDefinition assembly in _forwarders.ModifiedAssemblies)
            {
                if (!_modAssemblyPaths.TryGetValue(assembly, out string? sourcePath))
                {
                    _report.Errors.Add($"Cannot write patch forwarders for mod assembly '{assembly.Name.Name}': source path is unknown.");
                    continue;
                }

                // Patched mod copies (with generated forwarders) go under <output-dir>/mods; the input mod
                // DLLs supplied via --mod are read-only inputs and are never rewritten in place. When
                // --mods-dir is known and the mod lives under it, mirror its relative layout instead of
                // flattening every mod to its file name.
                string relativePath = Path.GetFileName(sourcePath);
                if (!string.IsNullOrWhiteSpace(_options.ModsDirectory))
                {
                    string modsRoot = Path.GetFullPath(_options.ModsDirectory!);
                    string fullSource = Path.GetFullPath(sourcePath);
                    if (CanonicalPath.IsStrictlyUnder(fullSource, modsRoot))
                    {
                        string candidate = Path.GetRelativePath(modsRoot, fullSource);
                        if (!Path.IsPathRooted(candidate) && !candidate.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Contains(".."))
                        {
                            relativePath = candidate;
                        }
                    }
                }

                string destination = Path.Combine(modsDirectory, relativePath);
                if (!usedDestinations.Add(destination) || !CanonicalPath.IsStrictlyUnder(destination, modsDirectory))
                {
                    _report.Errors.Add($"Cannot write patch forwarders for mod assembly '{assembly.Name.Name}': multiple mod inputs map to '{destination}'.");
                    continue;
                }

                string temporaryPath = destination + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    Directory.CreateDirectory(modsDirectory);
                    assembly.Write(temporaryPath, new WriterParameters { WriteSymbols = false });
                    using var verify = AssemblyDefinition.ReadAssembly(
                        temporaryPath,
                        new ReaderParameters { ReadSymbols = false, InMemory = true });
                    TypeDefinition? forwarderType = verify.MainModule.GetType(PatchForwarders.ForwarderNamespace + "." + PatchForwarders.ForwarderTypeName);
                    if (forwarderType is not null)
                    {
                        foreach (MethodDefinition forwarder in forwarderType.Methods.Where(static method => method.HasBody))
                        {
                            IReadOnlyList<string> errors = StardewMAPI.Nx.CecilIl.IlVerifier.Verify(forwarder);
                            IReadOnlyList<StardewMAPI.Nx.CecilIl.IlTypeIssue> typeIssues = StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(forwarder);
                            if (errors.Count > 0 || typeIssues.Count > 0)
                            {
                                throw new InvalidOperationException(
                                    $"forwarder '{forwarder.Name}' failed verification: {string.Join("; ", errors.Concat(typeIssues.Select(issue => issue.Message)))}");
                            }
                        }
                    }

                    pending.Add(new PendingWrite(temporaryPath, destination, Context: null, sourcePath));
                }
                catch (Exception ex)
                {
                    TryDelete(temporaryPath);
                    _report.Errors.Add($"Failed to write patch forwarders into output mod copy '{destination}': {ex.Message}");
                }
            }
        }

        private static void ReplaceFileWithRetry(string temporaryPath, string destination)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    // Source pack files staged with cp -p can carry the read-only attribute; File.Move
                    // overwrite fails with UnauthorizedAccessException on a read-only destination.
                    if (File.Exists(destination))
                    {
                        FileAttributes attributes = File.GetAttributes(destination);
                        if ((attributes & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(destination, attributes & ~FileAttributes.ReadOnly);
                    }

                    File.Move(temporaryPath, destination, overwrite: true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 600)
                {
                    // The destination DLL can still be briefly mapped by analysis tools / load contexts;
                    // wait up to ~60s before failing the apply.
                    Thread.Sleep(100);
                }
            }
        }

        private void StageWriteContext(TargetContext context, List<PendingWrite> pending)
        {
            var destination = context.OutputPath;
            if (_writtenOutputs.TryGetValue(destination, out var otherSource) &&
                !string.Equals(otherSource, context.SourcePath, StringComparison.OrdinalIgnoreCase))
            {
                context.Failed = true;
                context.FailureReason = $"output path collision with '{otherSource}'";
                _report.Errors.Add($"Failed to write patched target assembly '{destination}': output path collision with '{otherSource}'");
                ReclassifyAppliedAsSkipped(context, $"output path collision; assembly was not written: {destination}");
                return;
            }

            if (CanonicalPath.AreEqual(destination, context.SourcePath) || CanonicalPath.IsStrictlyUnder(destination, _outputDirectory) is false)
            {
                context.Failed = true;
                context.FailureReason = $"output path '{destination}' resolves outside the output directory or onto input '{context.SourcePath}'";
                _report.Errors.Add($"Failed to write patched target assembly '{destination}': output path '{destination}' resolves outside the output directory or onto input '{context.SourcePath}'");
                ReclassifyAppliedAsSkipped(context, $"output path resolves onto input or outside output directory; assembly was not written: {destination}");
                return;
            }

            string temporaryPath = destination + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                var directory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                context.Assembly!.Write(temporaryPath, new WriterParameters { WriteSymbols = false });

                // Re-read the rewritten file and verify every modified method (depth + type verifiers)
                // before it can replace/land at the output path.
                using (var verify = AssemblyDefinition.ReadAssembly(
                           temporaryPath,
                           new ReaderParameters { ReadSymbols = false, InMemory = true }))
                {
                    _ = verify.Name.Name;
                    if (context.ModifiedMethods.Count > 0)
                    {
                        var writtenMethods = new Dictionary<string, MethodDefinition>(StringComparer.Ordinal);
                        foreach (TypeDefinition type in verify.MainModule.GetTypes())
                        {
                            foreach (MethodDefinition method in type.Methods)
                            {
                                if (method.HasBody)
                                {
                                    writtenMethods[MethodInjector.FormatMethod(method)] = method;
                                }
                            }
                        }

                        foreach (MethodDefinition modified in context.ModifiedMethods)
                        {
                            string display = MethodInjector.FormatMethod(modified);
                            if (!writtenMethods.TryGetValue(display, out MethodDefinition? written))
                            {
                                throw new InvalidOperationException($"modified method '{display}' was not found in the written assembly");
                            }

                            IReadOnlyList<string> errors = StardewMAPI.Nx.CecilIl.IlVerifier.Verify(written);
                            IReadOnlyList<StardewMAPI.Nx.CecilIl.IlTypeIssue> typeIssues = StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(written);
                            if (errors.Count > 0 || typeIssues.Count > 0)
                            {
                                throw new InvalidOperationException(
                                    $"written method '{display}' failed IL verification: {string.Join("; ", errors.Concat(typeIssues.Select(issue => issue.Message)).Take(4))}");
                            }
                        }
                    }
                }

                _writtenOutputs[destination] = context.SourcePath;
                pending.Add(new PendingWrite(temporaryPath, destination, context));
            }
            catch (Exception ex)
            {
                TryDelete(temporaryPath);
                context.Failed = true;
                context.FailureReason = ex.Message;
                // ponytail: native/mixed-mode targets (e.g. the desktop game's System.Private.Xml.dll)
                // cannot be rewritten by Cecil and are replaced by the runtime BCL on Switch anyway;
                // skip with a warning instead of aborting the whole patch stage.
                if (ex.Message.Contains("mixed-mode", StringComparison.OrdinalIgnoreCase))
                {
                    _report.Warnings.Add($"Skipped patched target '{destination}': mixed-mode/native assembly is not writable and is provided by the runtime: {ex.Message}");
                    ReclassifyAppliedAsSkipped(context, $"target assembly is mixed-mode/native (not writable; provided by the runtime); output not written: {ex.Message}");
                    return;
                }

                _report.Errors.Add($"Failed to write patched target assembly '{destination}': {ex.Message}");
                ReclassifyAppliedAsSkipped(context, $"output write failed; assembly was not written: {ex.Message}");
            }
        }

        private void ReclassifyAppliedAsSkipped(TargetContext context, string reason)
        {
            foreach (var entry in context.AppliedEntries)
            {
                _report.Applied.Remove(entry);
                entry.OutputAssemblyPath = null;
                entry.Reason = reason;
                _report.Skipped.Add(entry);
            }

            context.AppliedEntries.Clear();
        }

        private TargetContext GetTargetContext(string path)
        {
            if (_targetContexts.TryGetValue(path, out var existing))
            {
                return existing;
            }

            var context = new TargetContext
            {
                SourcePath = path,
                OutputPath = Path.Combine(_outputDirectory, Path.GetFileName(path)),
            };
            _targetContexts[path] = context;

            try
            {
                var assembly = AssemblyDefinition.ReadAssembly(
                    path,
                    new ReaderParameters
                    {
                        AssemblyResolver = _resolver,
                        ReadSymbols = false,
                        InMemory = true,
                    });
                context.Assembly = assembly;
                context.Module = assembly.MainModule;
            }
            catch (Exception ex)
            {
                context.LoadError = ex.Message;
            }

            return context;
        }

        private static TypeDefinition? FindType(ModuleDefinition module, string typeName)
        {
            var normalized = NormalizeTypeName(typeName);
            var direct = module.GetType(normalized);
            if (direct is not null)
            {
                return direct;
            }

            foreach (var type in EnumerateTypes(module))
            {
                if (string.Equals(type.FullName.Replace('+', '/'), normalized, StringComparison.Ordinal))
                {
                    return type;
                }
            }

            // AccessTools.TypeByName also matches simple (unqualified) type names, e.g.
            // [HarmonyPatch("GameLocation", "setUpLocationSpecificFlair")].
            if (!normalized.Contains('.', StringComparison.Ordinal) && !normalized.Contains('/', StringComparison.Ordinal))
            {
                TypeDefinition? match = null;
                foreach (var type in EnumerateTypes(module))
                {
                    if (!string.Equals(type.Name, normalized, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (match is not null)
                    {
                        return null; // ambiguous simple name within one assembly
                    }

                    match = type;
                }

                if (match is not null)
                {
                    return match;
                }
            }

            return null;
        }

        private static string NormalizeTypeName(string name)
        {
            var text = name.Trim();
            int depth = 0;
            int split = -1;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '[')
                {
                    depth++;
                }
                else if (c == ']')
                {
                    depth--;
                }
                else if (c == ',' && depth == 0)
                {
                    split = i;
                    break;
                }
            }

            if (split >= 0)
            {
                text = text[..split].Trim();
            }

            return text.Replace('+', '/');
        }

        private static IEnumerable<TypeDefinition> EnumerateTypes(ModuleDefinition module)
        {
            foreach (var type in module.Types)
            {
                foreach (var item in EnumerateTypeAndNested(type))
                {
                    yield return item;
                }
            }
        }

        private static IEnumerable<TypeDefinition> EnumerateTypeAndNested(TypeDefinition type)
        {
            yield return type;
            foreach (var nested in type.NestedTypes)
            {
                foreach (var item in EnumerateTypeAndNested(nested))
                {
                    yield return item;
                }
            }
        }

        private static bool IsInGenericType(TypeDefinition type)
        {
            TypeDefinition? current = type;
            while (current is not null)
            {
                if (current.HasGenericParameters)
                {
                    return true;
                }

                current = current.DeclaringType;
            }

            return false;
        }

        private static string? TryGetAssemblySimpleName(string path)
        {
            try
            {
                return AssemblyName.GetAssemblyName(path).Name;
            }
            catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or IOException)
            {
                return null;
            }
        }

        private static bool IsStrictlyUnder(string filePath, string directory) =>
            CanonicalPath.IsStrictlyUnder(filePath, directory);

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup only.
            }
        }
    }
}
