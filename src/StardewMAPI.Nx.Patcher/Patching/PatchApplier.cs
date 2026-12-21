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
    private static readonly HashSet<string> SupportedMethodTypes = new(StringComparer.Ordinal)
    {
        "Normal",
        "Getter",
        "Setter",
        "Constructor",
        "StaticConstructor",
    };

    public PatchApplicationReport Apply(PatchApplyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            throw new ArgumentException("OutputDirectory is required.", nameof(options));
        }

        var outputDirectory = Path.GetFullPath(options.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);

        var report = new PatchApplicationReport
        {
            OutputDirectory = outputDirectory,
            ModAssemblies = options.ModAssemblyPaths.Select(p => Path.GetFullPath(p)).ToList(),
            TargetDirectories = options.TargetDirectories.Select(p => Path.GetFullPath(p)).ToList(),
        };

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
        private readonly List<ScannedPatch> _patches = [];
        private readonly Dictionary<string, TargetContext> _targetContexts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _targetPathsByAssembly = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _allTargetPaths = [];
        private readonly Dictionary<string, string> _writtenOutputs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HarmonyScanner _scanner = new();

        public ApplyRun(PatchApplyOptions options, string outputDirectory, PatchApplicationReport report)
        {
            _options = options;
            _outputDirectory = outputDirectory;
            _report = report;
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

                    if (!string.Equals(fullDirectory, _outputDirectory, StringComparison.OrdinalIgnoreCase) &&
                        IsStrictlyUnder(fullPath, _outputDirectory))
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
            AddSearchDirectory(AppContext.BaseDirectory);
            var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
            if (!string.IsNullOrEmpty(runtimeDirectory))
            {
                AddSearchDirectory(runtimeDirectory);
            }

            foreach (var modPath in _options.ModAssemblyPaths)
            {
                var fullPath = Path.GetFullPath(modPath);
                var directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    AddSearchDirectory(directory);
                }
            }

            foreach (var directory in _searchDirectories)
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

        private static bool ValidatePatchMethodBasic(ScannedPatch patch, out string reason, out bool unsupported)
        {
            reason = "";
            unsupported = true;
            var info = patch.Info;
            var method = patch.Method;

            switch (info.PatchKind)
            {
                case PatchKind.Transpiler:
                    reason = "transpiler patches are not supported by the offline patcher prototype (transpiler IL execution is unavailable)";
                    return false;
            }

            if (!method.IsStatic)
            {
                reason = "instance patch methods are not supported (the offline patcher only supports static patch methods; Harmony instantiates non-static patch classes at runtime)";
                return false;
            }

            if (method.HasGenericParameters || IsInGenericType(method.DeclaringType))
            {
                reason = "generic patch methods/types are not supported by the offline patcher prototype";
                return false;
            }

            var returnType = method.ReturnType.FullName;
            if (info.PatchKind == PatchKind.Prefix)
            {
                if (returnType != "System.Void" && returnType != "System.Boolean")
                {
                    reason = $"prefix return type '{returnType}' is not supported (expected void or bool)";
                    return false;
                }
            }
            else if (info.PatchKind == PatchKind.Postfix && returnType != "System.Void")
            {
                reason = $"postfix return type '{returnType}' is not supported (expected void)";
                return false;
            }
            else if (info.PatchKind == PatchKind.Finalizer &&
                     returnType != "System.Void" &&
                     returnType != "System.Exception")
            {
                reason = $"finalizer return type '{returnType}' is not supported (expected void or System.Exception)";
                return false;
            }

            if (!SupportedMethodTypes.Contains(info.TargetMethodType))
            {
                reason = $"Harmony MethodType '{info.TargetMethodType}' is not supported by the offline patcher prototype";
                return false;
            }

            unsupported = false;
            return true;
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

                    nameCandidates = FindNormalMethods(type, requestedName);
                    if (nameCandidates.Count == 0)
                    {
                        reason = $"target method '{type.FullName}::{requestedName}' was not found";
                        return false;
                    }

                    break;

                case "Getter":
                    if (string.IsNullOrEmpty(info.TargetMethodName))
                    {
                        reason = "Getter patch does not specify a target property name";
                        return false;
                    }

                    nameCandidates = FindPropertyAccessors(type, info.TargetMethodName, getter: true);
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

                    nameCandidates = FindPropertyAccessors(type, info.TargetMethodName, getter: false);
                    if (nameCandidates.Count == 0)
                    {
                        reason = $"target property setter '{type.FullName}::{info.TargetMethodName}' was not found";
                        return false;
                    }

                    break;

                case "Constructor":
                    nameCandidates = type.Methods.Where(m => m.IsConstructor && !m.IsStatic).ToList();
                    if (nameCandidates.Count == 0)
                    {
                        reason = $"target type '{type.FullName}' has no instance constructor";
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
            if (info.TargetParameterTypes.Count > 0)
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

            if (candidate.Body.HasExceptionHandlers)
            {
                unsupported = true;
                reason = $"target method '{MethodInjector.FormatMethod(candidate)}' has exception handlers, which the offline patcher prototype does not support";
                return false;
            }

            method = candidate;
            declaringType = candidate.DeclaringType;
            return true;
        }

        private static List<MethodDefinition> FindNormalMethods(TypeDefinition type, string name)
        {
            var found = new List<MethodDefinition>();
            TypeDefinition? current = type;
            int guard = 0;
            while (current is not null && guard++ < 64)
            {
                foreach (var candidate in current.Methods)
                {
                    if (!candidate.IsConstructor && candidate.Name == name)
                    {
                        found.Add(candidate);
                    }
                }

                if (found.Count > 0)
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

        private static List<MethodDefinition> FindPropertyAccessors(TypeDefinition type, string propertyName, bool getter)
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

                if (found.Count > 0)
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

            plans.Sort(ComparePlans);
            var sortedPlans = plans.Select(p => p.Plan).ToList();
            var stateResolution = MethodInjector.ResolveState(sortedPlans);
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

            var activePlans = sortedPlans.Where(p => !rejected.Contains(p)).ToList();
            if (activePlans.Count == 0)
            {
                return;
            }

            var prefixPlans = activePlans
                .Where(p => p.Resolved.Info.PatchKind == PatchKind.Prefix)
                .ToList();
            var postfixPlans = activePlans
                .Where(p => p.Resolved.Info.PatchKind == PatchKind.Postfix)
                .ToList();
            var finalizerPlans = activePlans
                .Where(p => p.Resolved.Info.PatchKind == PatchKind.Finalizer)
                .ToList();

            int returnPoints;
            try
            {
                returnPoints = MethodInjector.Emit(
                    method,
                    context.Module!,
                    prefixPlans,
                    postfixPlans,
                    finalizerPlans,
                    stateResolution.StateType);
            }
            catch (Exception ex)
            {
                context.Failed = true;
                context.FailureReason = ex.Message;
                _report.Errors.Add($"Failed to inject patches into '{MethodInjector.FormatMethod(method)}' in '{context.SourcePath}': {ex.Message}");
                foreach (var item in plans)
                {
                    var entry = item.Resolved.Entry;
                    if (rejected.Contains(item.Plan))
                    {
                        continue;
                    }

                    entry.Reason = $"application failed; target assembly was not written: {ex.Message}";
                    entry.OutputAssemblyPath = null;
                    _report.Skipped.Add(entry);
                }

                return;
            }

            foreach (var plan in activePlans)
            {
                var resolved = plan.Resolved;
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

        private static int ComparePlans(
            (ResolvedPatch Resolved, PatchInjectionPlan Plan) left,
            (ResolvedPatch Resolved, PatchInjectionPlan Plan) right)
        {
            int comparison = right.Resolved.Info.Priority.CompareTo(left.Resolved.Info.Priority);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Resolved.Info.SourceAssembly, right.Resolved.Info.SourceAssembly);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Resolved.Info.SourceType, right.Resolved.Info.SourceType);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Resolved.Info.SourceMethod, right.Resolved.Info.SourceMethod);
            if (comparison != 0)
            {
                return comparison;
            }

            return left.Resolved.Info.PatchKind.CompareTo(right.Resolved.Info.PatchKind);
        }

        private void WriteOutputs()
        {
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

                WriteContext(context);
            }
        }

        private void WriteContext(TargetContext context)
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

            string temporaryPath = destination + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                var directory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                context.Assembly!.Write(temporaryPath, new WriterParameters { WriteSymbols = false });

                // Sanity-read the rewritten file before it replaces/lands at the output path.
                using (var verify = AssemblyDefinition.ReadAssembly(
                           temporaryPath,
                           new ReaderParameters { ReadSymbols = false, InMemory = true }))
                {
                    _ = verify.Name.Name;
                }

                File.Move(temporaryPath, destination, overwrite: true);
                _writtenOutputs[destination] = context.SourcePath;
                _report.TargetAssembliesWritten.Add(destination);
            }
            catch (Exception ex)
            {
                TryDelete(temporaryPath);
                context.Failed = true;
                context.FailureReason = ex.Message;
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

        private static bool IsStrictlyUnder(string filePath, string directory)
        {
            var normalizedDirectory = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                                      Path.DirectorySeparatorChar;
            return filePath.StartsWith(normalizedDirectory, StringComparison.OrdinalIgnoreCase);
        }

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
