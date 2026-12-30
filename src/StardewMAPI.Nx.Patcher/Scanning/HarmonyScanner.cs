using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.Patcher;

/// <summary>A patch method discovered in a mod assembly, kept with its Cecil handle for the applier.</summary>
internal sealed class ScannedPatch
{
    public required HarmonyPatchInfo Info { get; init; }

    public required MethodDefinition Method { get; init; }

    public required AssemblyDefinition Assembly { get; init; }
}

internal sealed class AssemblyScanInternal
{
    public required AssemblyScanResult Result { get; init; }

    public List<ScannedPatch> Patches { get; } = [];
}

/// <summary>
/// Static scanner for Harmony attribute patches (<c>[HarmonyPatch]</c>,
/// <c>[HarmonyPrefix]</c>, <c>[HarmonyPostfix]</c>, <c>[HarmonyTranspiler]</c>,
/// <c>[HarmonyFinalizer]</c>, <c>[HarmonyPatchCategory]</c>, <c>[HarmonyPriority]</c>)
/// and dynamic <c>HarmonyLib.Harmony.Patch/PatchAll/Unpatch*</c> calls.
/// Attributes are matched by full type name, so mods built against any Harmony
/// reference assembly (or a compatible shim) are recognised.
/// </summary>
public sealed class HarmonyScanner
{
    public const string HarmonyPatchAttribute = "HarmonyLib.HarmonyPatch";
    public const string HarmonyPatchCategoryAttribute = "HarmonyLib.HarmonyPatchCategory";
    public const string HarmonyPriorityAttribute = "HarmonyLib.HarmonyPriority";
    public const int DefaultPriority = 400;

    public const string HarmonyBeforeAttribute = "HarmonyLib.HarmonyBefore";
    public const string HarmonyAfterAttribute = "HarmonyLib.HarmonyAfter";

    // HarmonyLib.AttributePatch.GetPatchType checks roles in this fixed order and returns the first role
    // whose name equals the method name or whose "HarmonyLib.Harmony<Role>" attribute is present.
    private static readonly (string Name, PatchKind Kind, string Attribute)[] ConventionRoles =
    [
        ("Prefix", PatchKind.Prefix, "HarmonyLib.HarmonyPrefix"),
        ("Postfix", PatchKind.Postfix, "HarmonyLib.HarmonyPostfix"),
        ("Transpiler", PatchKind.Transpiler, "HarmonyLib.HarmonyTranspiler"),
        ("Finalizer", PatchKind.Finalizer, "HarmonyLib.HarmonyFinalizer"),
    ];

    private static readonly HashSet<string> DynamicApiNames = new(StringComparer.Ordinal)
    {
        "Patch",
        "ReversePatch",
        "PatchAll",
        "PatchAllUncategorized",
        "PatchCategory",
        "Unpatch",
        "UnpatchAll",
        "UnpatchSelf",
        "UnpatchCategory",
    };

    private static readonly string[] MethodTypeNames =
    [
        "Normal",
        "Getter",
        "Setter",
        "Constructor",
        "StaticConstructor",
        "Enumerator",
        "Async",
    ];

    /// <summary>Scans a single mod assembly from disk.</summary>
    public AssemblyScanResult ScanAssembly(string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        var fullPath = Path.GetFullPath(assemblyPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Mod assembly not found: {fullPath}", fullPath);
        }

        using var resolver = new HarmonyAwareAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(fullPath)!);
        AddRuntimeSearchDirectories(resolver);

        using var assembly = AssemblyDefinition.ReadAssembly(
            fullPath,
            new ReaderParameters
            {
                AssemblyResolver = resolver,
                ReadSymbols = false,
                InMemory = true,
            });

        return ScanLoadedAssembly(assembly, fullPath).Result;
    }

    /// <summary>Scans several mod assemblies from disk.</summary>
    public PatchScanResult Scan(IEnumerable<string> assemblyPaths)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);
        var result = new PatchScanResult();
        foreach (var path in assemblyPaths)
        {
            result.Assemblies.Add(ScanAssembly(path));
        }

        return result;
    }

    /// <summary>Scans a loaded assembly. The caller keeps ownership of <paramref name="assembly"/>.</summary>
    internal AssemblyScanInternal ScanLoadedAssembly(AssemblyDefinition assembly, string? assemblyPath)
    {
        var module = assembly.MainModule;
        var assemblyName = assembly.Name.Name;
        var result = new AssemblyScanResult
        {
            AssemblyPath = assemblyPath ?? "",
            AssemblyName = assemblyName,
        };
        var scan = new AssemblyScanInternal { Result = result };
        var evaluation = HarmonySiteEvaluator.Evaluate(assembly, assemblyPath);

        foreach (var type in module.Types)
        {
            if (type.FullName == "<Module>")
            {
                continue;
            }

            ScanType(type, assembly, assemblyName, assemblyPath, scan, evaluation);
        }

        // Dynamic Harmony.Patch/ReversePatch/PatchProcessor sites resolved to concrete patch methods are added
        // exactly like attribute patches (with discovery: "dynamic") so the plan builder and applier treat them
        // identically.
        foreach (var resolved in evaluation.ResolvedPatches
                     .OrderBy(patch => patch.Info.SourceType, StringComparer.Ordinal)
                     .ThenBy(patch => patch.Info.SourceMethod, StringComparer.Ordinal)
                     .ThenBy(patch => patch.Info.PatchKind)
                     .ThenBy(patch => patch.Info.TargetTypeName, StringComparer.Ordinal)
                     .ThenBy(patch => patch.Info.TargetMethodName, StringComparer.Ordinal))
        {
            result.Patches.Add(resolved.Info);
            scan.Patches.Add(new ScannedPatch
            {
                Info = resolved.Info,
                Method = resolved.Method,
                Assembly = assembly,
            });
        }

        return scan;
    }

    private static void ScanType(
        TypeDefinition type,
        AssemblyDefinition assembly,
        string assemblyName,
        string? assemblyPath,
        AssemblyScanInternal scan,
        HarmonyScanEvaluation evaluation)
    {
        var result = scan.Result;
        var typeAttributes = type.CustomAttributes;
        var typePatchSpecs = ParsePatchAttributes(typeAttributes, result.Warnings, type);
        var typeHasPatchAttribute = typeAttributes.Any(a => a.AttributeType.FullName == HarmonyPatchAttribute);
        // Harmony's PatchClassProcessor only inspects a class when it carries class-level Harmony
        // attributes (HarmonyAttribute subclasses; [HarmonyPatch] in practice).
        var typeHasHarmonyAttribute = typeAttributes.Any(a =>
            a.AttributeType.FullName == HarmonyPatchAttribute ||
            a.AttributeType.FullName.StartsWith("HarmonyLib.Harmony", StringComparison.Ordinal));
        var typeCategory = ReadCategory(typeAttributes);
        var typePriority = ReadPriority(typeAttributes);
        var typeBefore = ReadNameArray(typeAttributes, HarmonyBeforeAttribute);
        var typeAfter = ReadNameArray(typeAttributes, HarmonyAfterAttribute);
        var foundPatchMethod = false;
        bool skipPatches = false;
        List<HarmonySiteEvaluator.TargetSpec> classTargets = [];

        if (typeHasHarmonyAttribute)
        {
            var prepareMethod = FindMetaMethod(type, "Prepare", "HarmonyLib.HarmonyPrepare");
            if (prepareMethod is not null &&
                HarmonySiteEvaluator.EvaluatePrepareResult(assembly, assemblyPath, prepareMethod) == false)
            {
                skipPatches = true;
            }

            if (!typePatchSpecs.Any(spec => spec.DeclaringType is not null || spec.TypeName is not null || spec.MethodName is not null))
            {
                var targetMethod = FindMetaMethod(type, "TargetMethod", "HarmonyLib.HarmonyTargetMethod");
                var targetMethods = FindMetaMethod(type, "TargetMethods", "HarmonyLib.HarmonyTargetMethods");
                foreach (var metaMethod in new[] { targetMethod, targetMethods })
                {
                    if (metaMethod is null)
                    {
                        continue;
                    }

                    var resolved = HarmonySiteEvaluator.EvaluateAttributeTargets(assembly, assemblyPath, metaMethod, out string? targetReason);
                    if (resolved.Count > 0)
                    {
                        classTargets.AddRange(resolved);
                    }
                    else if (!string.IsNullOrEmpty(targetReason))
                    {
                        result.Warnings.Add($"{metaMethod.Name}() on patch class {type.FullName} could not be resolved statically: {targetReason}");
                    }
                }
            }
        }

        foreach (var method in type.Methods)
        {
            ScanDynamicCalls(type, method, assemblyName, assemblyPath, scan, evaluation);

            var (kinds, hasRoleAttribute) = GetPatchKinds(method, typeHasHarmonyAttribute);
            if (kinds.Count == 0 || skipPatches)
            {
                continue;
            }

            foundPatchMethod = true;
            var methodPatchSpecs = ParsePatchAttributes(method.CustomAttributes, result.Warnings, type);
            var merged = MergeSpecs(typePatchSpecs, methodPatchSpecs, result.Warnings, type);
            var category = ReadCategory(method.CustomAttributes) ?? typeCategory;
            var priority = MergePriority(typePriority, ReadPriority(method.CustomAttributes));
            var before = ReadNameArray(method.CustomAttributes, HarmonyBeforeAttribute) ?? typeBefore;
            var after = ReadNameArray(method.CustomAttributes, HarmonyAfterAttribute) ?? typeAfter;
            bool mergedHasTarget = merged.DeclaringType is not null ||
                                   merged.TypeName is not null ||
                                   merged.MethodName is not null ||
                                   merged.MethodType is not null ||
                                   merged.ArgumentTypes is not null;
            var targets = new List<HarmonySiteEvaluator.TargetSpec?>();
            if (!mergedHasTarget && classTargets.Count > 0)
            {
                foreach (var classTarget in classTargets)
                {
                    targets.Add(classTarget);
                }
            }
            else
            {
                targets.Add(null);
            }

            foreach (var kind in kinds)
            {
                foreach (var classTarget in targets)
                {
                    var info = BuildPatchInfo(
                        assemblyName,
                        assemblyPath,
                        type,
                        method,
                        kind,
                        priority,
                        category,
                        merged,
                        classTarget);
                    info.HasRoleAttribute = hasRoleAttribute;
                    info.Before = [.. before ?? []];
                    info.After = [.. after ?? []];

                    if (info.TargetTypeName is null)
                    {
                        result.Warnings.Add(
                            $"Patch method {type.FullName}::{method.Name} ({kind}) has no HarmonyPatch target type metadata.");
                    }

                    result.Patches.Add(info);
                    scan.Patches.Add(new ScannedPatch
                    {
                        Info = info,
                        Method = method,
                        Assembly = assembly,
                    });
                }
            }
        }

        if (typeHasPatchAttribute && !foundPatchMethod && !skipPatches)
        {
            result.Warnings.Add(
                $"Type {type.FullName} has [HarmonyPatch] metadata but no HarmonyPrefix/Postfix/Transpiler/Finalizer method (attribute or conventional name).");
        }

        foreach (var nested in type.NestedTypes)
        {
            ScanType(nested, assembly, assemblyName, assemblyPath, scan, evaluation);
        }
    }

    private static void ScanDynamicCalls(
        TypeDefinition type,
        MethodDefinition method,
        string assemblyName,
        string? assemblyPath,
        AssemblyScanInternal scan,
        HarmonyScanEvaluation evaluation)
    {
        if (!method.HasBody)
        {
            return;
        }

        var instructions = method.Body.Instructions;
        for (int i = 0; i < instructions.Count; i++)
        {
            var instruction = instructions[i];
            if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt))
            {
                continue;
            }

            var called = instruction.Operand switch
            {
                GenericInstanceMethod generic => generic.ElementMethod,
                MethodReference reference => reference,
                _ => null,
            };

            if (called is null)
            {
                continue;
            }

            string declaringType = called.DeclaringType?.FullName ?? "";
            string api;
            if (declaringType == "HarmonyLib.Harmony" && DynamicApiNames.Contains(called.Name))
            {
                api = called.Name;
            }
            else if (declaringType == "HarmonyLib.PatchProcessor" && called.Name == "Patch")
            {
                api = "PatchProcessor.Patch";
            }
            else
            {
                continue;
            }

            EvaluatedSite? evaluated = null;
            if (evaluation.SitesByMethod.TryGetValue(method, out var byOffset))
            {
                byOffset.TryGetValue(instruction.Offset, out evaluated);
            }

            var info = new HarmonyDynamicCallInfo
            {
                SourceAssembly = assemblyName,
                SourceAssemblyPath = assemblyPath,
                SourceType = type.FullName,
                SourceMethod = method.Name,
                Api = api,
                MethodSignature = called.FullName,
                Offset = instruction.Offset,
                Instruction = IlFormatting.FormatInstruction(instruction),
                TargetHint = FindTargetHint(instructions, i),
                Supported = evaluated?.Supported ?? false,
                Resolved = evaluated?.Resolved ?? false,
                OwnerId = evaluated?.OwnerId,
                ResolvedTarget = evaluated?.Target,
                ResolvedPatchCount = evaluated?.Patches.Count ?? 0,
                Reason = evaluated?.Reason ?? DescribeDynamicApi(api),
            };
            scan.Result.DynamicCalls.Add(info);
        }
    }

    private static string? FindTargetHint(IList<Instruction> instructions, int callIndex)
    {
        string? stringHint = null;
        string? tokenHint = null;
        int lowerBound = Math.Max(0, callIndex - 16);
        for (int i = callIndex - 1; i >= lowerBound; i--)
        {
            var instruction = instructions[i];
            if (stringHint is null && instruction.OpCode.Code == Code.Ldstr && instruction.Operand is string text)
            {
                stringHint = text;
            }
            else if (tokenHint is null && instruction.OpCode.Code == Code.Ldtoken && instruction.Operand is not null)
            {
                tokenHint = instruction.Operand switch
                {
                    MethodReference mr => (mr.DeclaringType?.FullName ?? "?") + "::" + mr.Name,
                    FieldReference fr => (fr.DeclaringType?.FullName ?? "?") + "::" + fr.Name,
                    TypeReference tr => tr.FullName,
                    _ => instruction.Operand.ToString(),
                };
            }

            if (stringHint is not null && tokenHint is not null)
            {
                break;
            }
        }

        return stringHint ?? tokenHint;
    }

    private static string DescribeDynamicApi(string api) => api switch
    {
        "Patch" =>
            "dynamic Harmony.Patch call could not be statically resolved to target/method constants; it is not applied offline",
        "ReversePatch" =>
            "Harmony.ReversePatch is not supported offline (no reverse-patch IL copy)",
        "PatchProcessor.Patch" =>
            "dynamic PatchProcessor.Patch call could not be statically resolved to target/method constants; it is not applied offline",
        "PatchAll" or "PatchAllUncategorized" or "PatchCategory" =>
            "Harmony.PatchAll is not executed in the no-JIT build; attribute patches in this assembly are collected by the scanner and can be applied offline",
        _ when api.StartsWith("Unpatch", StringComparison.Ordinal) =>
            "runtime Harmony.Unpatch calls have no offline equivalent in the prototype",
        _ => "dynamic Harmony API call is not applied offline",
    };

    private static MethodDefinition? FindMetaMethod(TypeDefinition type, string name, string attributeName)
    {
        MethodDefinition? byName = null;
        foreach (var method in type.Methods)
        {
            if (!method.IsStatic)
            {
                continue;
            }

            if (method.CustomAttributes.Any(a => a.AttributeType.FullName == attributeName))
            {
                return method;
            }

            if (method.Name == name && byName is null)
            {
                byName = method;
            }
        }

        return byName;
    }

    private static (List<PatchKind> Kinds, bool HasRoleAttribute) GetPatchKinds(MethodDefinition method, bool typeHasHarmonyAttribute)
    {
        foreach (var (name, kind, attributeName) in ConventionRoles)
        {
            bool hasAttribute = method.CustomAttributes.Any(a => a.AttributeType.FullName == attributeName);
            bool nameMatches = string.Equals(method.Name, name, StringComparison.Ordinal);

            // Mirrors HarmonyLib.AttributePatch.GetPatchType: fixed role order; a conventional method
            // name only counts inside a class that carries class-level Harmony attributes.
            if ((nameMatches && typeHasHarmonyAttribute) || hasAttribute)
            {
                return ([kind], hasAttribute);
            }
        }

        return (new List<PatchKind>(), true);
    }

    private sealed class PatchSpec
    {
        public TypeReference? DeclaringType { get; set; }

        public string? TypeName { get; set; }

        public string? MethodName { get; set; }

        public int? MethodType { get; set; }

        public List<string>? ArgumentTypes { get; set; }

        public bool HasArgumentVariations { get; set; }
    }

    private static List<PatchSpec> ParsePatchAttributes(
        IEnumerable<CustomAttribute> attributes,
        List<string> warnings,
        TypeDefinition declaringType)
    {
        var specs = new List<PatchSpec>();
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeType.FullName != HarmonyPatchAttribute)
            {
                continue;
            }

            var spec = ParsePatchAttribute(attribute, warnings, declaringType);
            if (spec is not null)
            {
                specs.Add(spec);
            }
        }

        return specs;
    }

    private static PatchSpec? ParsePatchAttribute(
        CustomAttribute attribute,
        List<string> warnings,
        TypeDefinition declaringType)
    {
        var constructor = attribute.Constructor;
        var parameterTypes = constructor.Parameters.Select(p => p.ParameterType.FullName).ToList();
        var args = attribute.ConstructorArguments;
        if (args.Count == 0)
        {
            // [HarmonyPatch] with no arguments merges with other HarmonyPatch attributes.
            return new PatchSpec();
        }

        var spec = new PatchSpec();
        int index = 0;

        if (parameterTypes.Count > 0)
        {
            var first = parameterTypes[0];
            if (first == "System.Type")
            {
                if (args[0].Value is TypeReference declaringRef)
                {
                    spec.DeclaringType = declaringRef;
                }
                else if (args[0].Value is string declaringString)
                {
                    spec.TypeName = declaringString;
                }
                else
                {
                    warnings.Add(
                        $"Unrecognised declaringType argument in [HarmonyPatch] on {declaringType.FullName}.");
                }

                index = 1;
            }
            else if (first == "System.Type[]")
            {
                spec.ArgumentTypes = ReadTypeArray(args[0]);
                return spec;
            }
            else if (first == "System.String")
            {
                // HarmonyPatch(string methodName) always sets the target method name; the only
                // string/string form is HarmonyPatch(string typeName, string methodName[, MethodType]).
                if (parameterTypes.Count > 1 && parameterTypes[1] == "System.String")
                {
                    spec.TypeName = args[0].Value as string;
                    if (args.Count > 1)
                    {
                        spec.MethodName = args[1].Value as string;
                    }

                    if (args.Count > 2 && TryGetInt(args[2].Value, out var methodTypeFromTypeName))
                    {
                        spec.MethodType = methodTypeFromTypeName;
                    }

                    return spec;
                }

                spec.MethodName = args[0].Value as string;

                if (args.Count > 1 && parameterTypes.Count > 1)
                {
                    if (parameterTypes[1] == "System.Type[]")
                    {
                        spec.ArgumentTypes = ReadTypeArray(args[1]);
                    }
                    else if (parameterTypes[1] == "HarmonyLib.MethodType" && TryGetInt(args[1].Value, out var singleStringMethodType))
                    {
                        spec.MethodType = singleStringMethodType;
                    }
                    else if (parameterTypes[1] == "HarmonyLib.ArgumentType[]")
                    {
                        spec.HasArgumentVariations = true;
                    }
                }

                return spec;
            }
            else if (first == "HarmonyLib.MethodType")
            {
                if (TryGetInt(args[0].Value, out var methodType))
                {
                    spec.MethodType = methodType;
                }

                index = 1;
            }
        }

        for (; index < args.Count && index < parameterTypes.Count; index++)
        {
            var parameterType = parameterTypes[index];
            var value = args[index].Value;
            switch (parameterType)
            {
                case "System.String":
                    spec.MethodName = value as string;
                    break;
                case "System.Type[]":
                    spec.ArgumentTypes = ReadTypeArray(args[index]);
                    break;
                case "HarmonyLib.MethodType":
                    if (TryGetInt(value, out var parsedMethodType))
                    {
                        spec.MethodType = parsedMethodType;
                    }

                    break;
                case "HarmonyLib.ArgumentType[]":
                    spec.HasArgumentVariations = true;
                    break;
            }
        }

        return spec;
    }

    private static PatchSpec MergeSpecs(
        List<PatchSpec> typeSpecs,
        List<PatchSpec> methodSpecs,
        List<string> warnings,
        TypeDefinition declaringType)
    {
        var merged = new PatchSpec();
        foreach (var spec in typeSpecs.Concat(methodSpecs))
        {
            if (spec.DeclaringType is not null)
            {
                merged.DeclaringType = spec.DeclaringType;
                merged.TypeName = null;
            }
            else if (spec.TypeName is not null)
            {
                merged.TypeName = spec.TypeName;
                merged.DeclaringType = null;
            }

            if (spec.MethodName is not null)
            {
                merged.MethodName = spec.MethodName;
            }

            if (spec.MethodType is not null)
            {
                merged.MethodType = spec.MethodType;
            }

            if (spec.ArgumentTypes is not null)
            {
                merged.ArgumentTypes = spec.ArgumentTypes;
            }

            if (spec.HasArgumentVariations)
            {
                merged.HasArgumentVariations = true;
            }
        }

        if (merged.HasArgumentVariations)
        {
            warnings.Add(
                $"[HarmonyPatch] on {declaringType.FullName} uses argumentVariations; these are ignored by the prototype.");
        }

        return merged;
    }

    private static HarmonyPatchInfo BuildPatchInfo(
        string assemblyName,
        string? assemblyPath,
        TypeDefinition type,
        MethodDefinition method,
        PatchKind kind,
        int priority,
        string? category,
        PatchSpec spec,
        HarmonySiteEvaluator.TargetSpec? classTarget = null)
    {
        var info = new HarmonyPatchInfo
        {
            SourceAssembly = assemblyName,
            SourceAssemblyPath = assemblyPath,
            SourceType = type.FullName,
            SourceMethod = method.Name,
            PatchMethodIsStatic = method.IsStatic,
            PatchMethodIsGeneric = method.HasGenericParameters,
            SourceTypeIsGeneric = IsInGenericType(type),
            PatchKind = kind,
            Priority = priority,
            Category = category,
            PatchReturnType = method.ReturnType.FullName,
            PatchParameterTypes = method.Parameters.Select(p => p.ParameterType.FullName).ToList(),
            ParameterNames = method.Parameters.Select(p => p.Name).ToList(),
            ArgumentNames = method.Parameters
                .Select(p => p.Name)
                .Where(name => name.StartsWith("__", StringComparison.Ordinal))
                .ToList(),
            TargetMethodName = spec.MethodName,
            TargetMethodType = FormatMethodType(spec.MethodType ?? 0),
            TargetParameterTypes = spec.ArgumentTypes is null ? [] : [.. spec.ArgumentTypes],
            TargetParameterTypesSpecified = spec.ArgumentTypes is not null,
            OriginalInstructions = method.HasBody ? IlFormatting.DumpInstructions(method.Body) : [],
        };

        if (spec.DeclaringType is not null)
        {
            info.TargetTypeName = spec.DeclaringType.FullName;
            info.TargetAssembly = GetAssemblySimpleName(spec.DeclaringType);
            info.TargetAssemblyQualifiedName = info.TargetAssembly is null
                ? info.TargetTypeName
                : info.TargetTypeName + ", " + info.TargetAssembly;
        }
        else if (spec.TypeName is not null)
        {
            var (typeName, assemblySimpleName) = ParseTypeNameString(spec.TypeName);
            info.TargetTypeName = typeName;
            info.TargetAssembly = assemblySimpleName;
            info.TargetAssemblyQualifiedName = assemblySimpleName is null ? null : spec.TypeName;
        }

        if (classTarget is not null && info.TargetTypeName is null)
        {
            info.TargetTypeName = classTarget.Type.Name;
            info.TargetAssembly = classTarget.Type.Assembly;
            info.TargetAssemblyQualifiedName = classTarget.Type.Assembly is null
                ? classTarget.Type.Name
                : classTarget.Type.Name + ", " + classTarget.Type.Assembly;
            info.TargetMethodName = classTarget.MethodName;
            info.TargetMethodType = classTarget.MethodType;
            info.TargetParameterTypes = classTarget.ParameterTypes is null ? [] : [.. classTarget.ParameterTypes];
            info.TargetParameterTypesSpecified = classTarget.ParameterTypes is not null;
            info.TargetDeclaredOnly = classTarget.DeclaredOnly;
        }

        return info;
    }

    private static string? GetAssemblySimpleName(TypeReference type)
    {
        TypeReference current = type;
        while (current is TypeSpecification specification)
        {
            current = specification.ElementType;
        }

        if (current is TypeDefinition definition)
        {
            return definition.Module.Assembly?.Name.Name;
        }

        return current.Scope switch
        {
            AssemblyNameReference reference => reference.Name,
            ModuleDefinition module => module.Assembly?.Name.Name,
            _ => null,
        };
    }

    private static (string TypeName, string? AssemblyName) ParseTypeNameString(string raw)
    {
        var text = raw.Trim();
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

        if (split < 0)
        {
            return (text, null);
        }

        var typePart = text[..split].Trim();
        var rest = text[(split + 1)..].Trim();
        int nextComma = rest.IndexOf(',');
        var assemblyPart = (nextComma >= 0 ? rest[..nextComma] : rest).Trim();
        return (typePart, assemblyPart.Length == 0 ? null : assemblyPart);
    }

    internal static string? ReadCategory(IEnumerable<CustomAttribute> attributes)
    {
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeType.FullName == HarmonyPatchCategoryAttribute &&
                attribute.ConstructorArguments.Count > 0)
            {
                return attribute.ConstructorArguments[0].Value as string;
            }
        }

        return null;
    }

    internal static int? ReadPriority(IEnumerable<CustomAttribute> attributes)
    {
        int? result = null;
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeType.FullName == HarmonyPriorityAttribute &&
                attribute.ConstructorArguments.Count > 0 &&
                TryGetInt(attribute.ConstructorArguments[0].Value, out var value))
            {
                // HarmonyMethod.Merge(List) keeps the last non-null attribute value.
                result = value;
            }
        }

        return result;
    }

    /// <summary>
    /// HarmonyMethodExtensions.Merge applies the method-level priority over the class-level one, but
    /// HarmonyMethod.Merge takes the larger of two present priorities (and the present one when only one is set).
    /// </summary>
    private static int MergePriority(int? typePriority, int? methodPriority)
    {
        if (typePriority is { } type && methodPriority is { } method)
        {
            return Math.Max(type, method);
        }

        return methodPriority ?? typePriority ?? DefaultPriority;
    }

    /// <summary>Reads [HarmonyBefore]/[HarmonyAfter] owner IDs; returns null when no such attribute is present.</summary>
    internal static List<string>? ReadNameArray(IEnumerable<CustomAttribute> attributes, string attributeName)
    {
        List<string>? result = null;
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeType.FullName != attributeName || attribute.ConstructorArguments.Count == 0)
            {
                continue;
            }

            var names = new List<string>();
            if (attribute.ConstructorArguments[0].Value is CustomAttributeArgument[] items)
            {
                foreach (var item in items)
                {
                    if (item.Value is string text && text.Length > 0)
                    {
                        names.Add(text);
                    }
                }
            }

            // Last attribute wins (HarmonyMethod.Merge(List) overwrites with each non-null value).
            result = names;
        }

        return result;
    }

    private static List<string>? ReadTypeArray(CustomAttributeArgument argument)
    {
        if (argument.Value is not CustomAttributeArgument[] items)
        {
            return null;
        }

        var result = new List<string>(items.Length);
        foreach (var item in items)
        {
            switch (item.Value)
            {
                case TypeReference reference:
                    result.Add(reference.FullName);
                    break;
                case string text:
                    result.Add(text);
                    break;
                case null:
                    result.Add("");
                    break;
                default:
                    result.Add(Convert.ToString(item.Value, CultureInfo.InvariantCulture) ?? "");
                    break;
            }
        }

        return result;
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

    private static bool TryGetInt(object? value, out int result)
    {
        switch (value)
        {
            case int i:
                result = i;
                return true;
            case byte b:
                result = b;
                return true;
            case sbyte sb:
                result = sb;
                return true;
            case short s:
                result = s;
                return true;
            case ushort us:
                result = us;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                result = (int)l;
                return true;
            default:
                result = 0;
                return false;
        }
    }

    private static string FormatMethodType(int value) =>
        value >= 0 && value < MethodTypeNames.Length
            ? MethodTypeNames[value]
            : value.ToString(CultureInfo.InvariantCulture);

    private static void AddRuntimeSearchDirectories(DefaultAssemblyResolver resolver)
    {
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        if (!string.IsNullOrEmpty(runtimeDirectory))
        {
            resolver.AddSearchDirectory(runtimeDirectory);
        }
    }
}
