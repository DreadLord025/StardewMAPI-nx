using Mono.Cecil;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Internal;

internal enum HarmonyAttributeRole
{
    None,
    PatchTarget,
    Prefix,
    Postfix,
    Transpiler,
    Finalizer,
    ReversePatch,
    OtherHarmonyAttribute,
}

internal readonly record struct HarmonyAttributeClassification(HarmonyAttributeRole Role, bool IsHarmonyAttribute);

internal sealed record HarmonyTargetInfo(string? TargetType, string? TargetMethod, IReadOnlyList<string> ArgumentTypes, string? MethodType = null)
{
    public static HarmonyTargetInfo Empty { get; } = new(null, null, [], null);

    public static HarmonyTargetInfo Merge(HarmonyTargetInfo preferred, HarmonyTargetInfo fallback) => new(
        preferred.TargetType ?? fallback.TargetType,
        preferred.TargetMethod ?? fallback.TargetMethod,
        preferred.ArgumentTypes.Count > 0 ? preferred.ArgumentTypes : fallback.ArgumentTypes,
        preferred.MethodType ?? fallback.MethodType);
}

internal static class HarmonyScanner
{
    public static IReadOnlyList<HarmonyPatchInfo> Scan(ModuleDefinition module, CancellationToken cancellationToken)
    {
        var patches = new List<HarmonyPatchInfo>();

        foreach (var type in CecilHelpers.EnumerateTypes(module))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var classTarget = HarmonyTargetInfo.Empty;
            var classKinds = new List<HarmonyPatchKind>();
            var classHasHarmonyAttribute = false;

            foreach (var attribute in type.CustomAttributes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var classification = ClassifyAttribute(attribute.AttributeType, cancellationToken);
                if (classification.IsHarmonyAttribute)
                {
                    classHasHarmonyAttribute = true;
                }

                switch (classification.Role)
                {
                    case HarmonyAttributeRole.PatchTarget:
                        classTarget = HarmonyTargetInfo.Merge(classTarget, ParseTarget(attribute));
                        break;
                    case HarmonyAttributeRole.Prefix:
                        classKinds.Add(HarmonyPatchKind.Prefix);
                        break;
                    case HarmonyAttributeRole.Postfix:
                        classKinds.Add(HarmonyPatchKind.Postfix);
                        break;
                    case HarmonyAttributeRole.Transpiler:
                        classKinds.Add(HarmonyPatchKind.Transpiler);
                        break;
                    case HarmonyAttributeRole.Finalizer:
                        classKinds.Add(HarmonyPatchKind.Finalizer);
                        break;
                    case HarmonyAttributeRole.ReversePatch:
                        classKinds.Add(HarmonyPatchKind.ReversePatch);
                        break;
                }
            }

            var classTargets = new List<HarmonyTargetInfo>();
            if (classTarget.TargetType is not null || classTarget.TargetMethod is not null)
            {
                classTargets.Add(classTarget);
            }
            else
            {
                classTargets.AddRange(ScanMetaTargets(type, cancellationToken));
                if (classTargets.Count == 0)
                {
                    classTargets.Add(HarmonyTargetInfo.Empty);
                }
            }

            foreach (var method in type.Methods)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var methodTarget = HarmonyTargetInfo.Empty;
                var kinds = new List<HarmonyPatchKind>(classKinds);

                foreach (var attribute in method.CustomAttributes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var classification = ClassifyAttribute(attribute.AttributeType, cancellationToken);
                    switch (classification.Role)
                    {
                        case HarmonyAttributeRole.PatchTarget:
                            methodTarget = HarmonyTargetInfo.Merge(methodTarget, ParseTarget(attribute));
                            break;
                        case HarmonyAttributeRole.Prefix:
                            kinds.Add(HarmonyPatchKind.Prefix);
                            break;
                        case HarmonyAttributeRole.Postfix:
                            kinds.Add(HarmonyPatchKind.Postfix);
                            break;
                        case HarmonyAttributeRole.Transpiler:
                            kinds.Add(HarmonyPatchKind.Transpiler);
                            break;
                        case HarmonyAttributeRole.Finalizer:
                            kinds.Add(HarmonyPatchKind.Finalizer);
                            break;
                        case HarmonyAttributeRole.ReversePatch:
                            kinds.Add(HarmonyPatchKind.ReversePatch);
                            break;
                    }
                }

                var hasRoleAttribute = kinds.Count > 0;
                if (!hasRoleAttribute
                    && classHasHarmonyAttribute
                    && GetConventionKind(method.Name) is { } conventionKind)
                {
                    kinds.Add(conventionKind);
                }

                if (kinds.Count == 0)
                {
                    continue;
                }

                var isGeneric = method.HasGenericParameters || type.HasGenericParameters;
                var parameterNames = method.Parameters.Select(parameter => parameter.Name ?? string.Empty).ToArray();
                var parameterTypes = method.Parameters.Select(parameter => parameter.ParameterType.FullName).ToArray();
                foreach (var classTargetItem in classTargets)
                {
                    var target = HarmonyTargetInfo.Merge(methodTarget, classTargetItem);
                    foreach (var kind in kinds.Distinct())
                    {
                        patches.Add(new HarmonyPatchInfo
                        {
                            PatchType = type.FullName,
                            PatchMethod = method.Name,
                            TargetType = target.TargetType,
                            TargetMethod = target.TargetMethod,
                            TargetMethodType = target.MethodType ?? "Normal",
                            ArgumentTypes = target.ArgumentTypes,
                            Kind = kind,
                            IsStatic = method.IsStatic,
                            ReturnType = method.ReturnType.FullName,
                            ParameterNames = parameterNames,
                            ParameterTypes = parameterTypes,
                            IsGeneric = isGeneric,
                            HasRoleAttribute = hasRoleAttribute,
                        });
                    }
                }
            }
        }

        return [.. patches
            .OrderBy(patch => patch.PatchType, StringComparer.Ordinal)
            .ThenBy(patch => patch.PatchMethod, StringComparer.Ordinal)
            .ThenBy(patch => patch.Kind)
            .ThenBy(patch => patch.TargetType, StringComparer.Ordinal)
            .ThenBy(patch => patch.TargetMethod, StringComparer.Ordinal)];
    }

    internal static HarmonyAttributeClassification ClassifyAttribute(TypeReference attributeType, CancellationToken cancellationToken)
    {
        var chain = CecilHelpers.GetTypeChainNames(attributeType, cancellationToken);
        var isHarmonyAttribute = false;
        var isHarmonyPatch = false;

        foreach (var name in chain)
        {
            if (MatchesSimpleName(name, "HarmonyPrefix"))
            {
                return new(HarmonyAttributeRole.Prefix, true);
            }

            if (MatchesSimpleName(name, "HarmonyPostfix"))
            {
                return new(HarmonyAttributeRole.Postfix, true);
            }

            if (MatchesSimpleName(name, "HarmonyTranspiler"))
            {
                return new(HarmonyAttributeRole.Transpiler, true);
            }

            if (MatchesSimpleName(name, "HarmonyFinalizer"))
            {
                return new(HarmonyAttributeRole.Finalizer, true);
            }

            if (MatchesSimpleName(name, "HarmonyReversePatch"))
            {
                return new(HarmonyAttributeRole.ReversePatch, true);
            }

            if (MatchesSimpleName(name, "HarmonyPatch"))
            {
                isHarmonyPatch = true;
            }
            else if (MatchesSimpleName(name, "HarmonyAttribute"))
            {
                isHarmonyAttribute = true;
            }
        }

        if (isHarmonyPatch)
        {
            return new(HarmonyAttributeRole.PatchTarget, true);
        }

        return isHarmonyAttribute
            ? new(HarmonyAttributeRole.OtherHarmonyAttribute, true)
            : new(HarmonyAttributeRole.None, false);
    }

    private static bool MatchesSimpleName(string fullName, string simpleName) =>
        fullName.Equals($"HarmonyLib.{simpleName}", StringComparison.Ordinal)
        || fullName.Equals($"HarmonyLib.{simpleName}Attribute", StringComparison.Ordinal);

    private static HarmonyPatchKind? GetConventionKind(string methodName) => methodName switch
    {
        "Prefix" => HarmonyPatchKind.Prefix,
        "Postfix" => HarmonyPatchKind.Postfix,
        "Transpiler" => HarmonyPatchKind.Transpiler,
        "Finalizer" => HarmonyPatchKind.Finalizer,
        _ => null,
    };

    private static List<HarmonyTargetInfo> ScanMetaTargets(TypeDefinition type, CancellationToken cancellationToken)
    {
        var results = new List<HarmonyTargetInfo>();
        foreach (var method in type.Methods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!method.IsStatic
                || !method.HasBody
                || method.Parameters.Count != 0
                || method.Name is not ("TargetMethod" or "TargetMethods"))
            {
                continue;
            }

            ScanMetaTargetBody(method, results, cancellationToken);
            foreach (TypeDefinition nested in method.DeclaringType.NestedTypes)
            {
                if (!nested.Name.Contains(method.Name, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (MethodDefinition nestedMethod in nested.Methods)
                {
                    if (nestedMethod.HasBody && nestedMethod.Name == "MoveNext")
                    {
                        ScanMetaTargetBody(nestedMethod, results, cancellationToken);
                    }
                }
            }
        }

        return results
            .GroupBy(target => (target.TargetType, target.TargetMethod, string.Join(",", target.ArgumentTypes)))
            .Select(group => group.First())
            .ToList();
    }

    private static void ScanMetaTargetBody(MethodDefinition method, List<HarmonyTargetInfo> results, CancellationToken cancellationToken)
    {
        TypeReference? lastType = null;
        string? lastString = null;
        foreach (var instruction in method.Body.Instructions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (instruction.Operand)
            {
                case TypeReference tokenType when instruction.OpCode.Code == Mono.Cecil.Cil.Code.Ldtoken:
                    lastType = tokenType;
                    lastString = null;
                    break;
                case MethodReference tokenMethod when instruction.OpCode.Code == Mono.Cecil.Cil.Code.Ldtoken:
                    AddMetaTarget(results, tokenMethod.DeclaringType, tokenMethod.Name);
                    lastType = null;
                    lastString = null;
                    break;
                case string literal when instruction.OpCode.Code == Mono.Cecil.Cil.Code.Ldstr:
                    lastString = literal;
                    break;
                case MethodReference called:
                    string declaring = called.DeclaringType.FullName.Replace('+', '/');
                    if (declaring == "System.Type"
                        && called.Name is "GetMethod" or "GetProperty")
                    {
                        if (lastType is not null && !string.IsNullOrEmpty(lastString))
                        {
                            AddMetaTarget(results, lastType, lastString);
                        }
                    }
                    else if (declaring == "HarmonyLib.AccessTools"
                        && called.Name is "Method" or "DeclaredMethod" or "PropertyGetter" or "DeclaredPropertyGetter")
                    {
                        if (lastType is not null && !string.IsNullOrEmpty(lastString))
                        {
                            AddMetaTarget(results, lastType, lastString);
                        }
                    }
                    else if (declaring == "System.Reflection.MethodBase"
                        && called.Name == "GetMethodFromHandle"
                        && lastType is not null
                        && !string.IsNullOrEmpty(lastString))
                    {
                        AddMetaTarget(results, lastType, lastString);
                    }

                    break;
            }
        }
    }

    private static void AddMetaTarget(List<HarmonyTargetInfo> results, TypeReference type, string methodName)
    {
        var typeName = CecilHelpers.GetTypeFullName(type);
        if (!string.IsNullOrWhiteSpace(typeName) && !string.IsNullOrWhiteSpace(methodName))
        {
            results.Add(new HarmonyTargetInfo(typeName, methodName, [], null));
        }
    }

    private static HarmonyTargetInfo ParseTarget(CustomAttribute attribute)
    {
        string? targetType = null;
        string? targetMethod = null;
        string? methodType = null;
        var argumentTypes = new List<string>();
        var arguments = attribute.ConstructorArguments;
        var parameters = attribute.Constructor?.Parameters;

        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            var parameterType = parameters is not null && index < parameters.Count ? parameters[index].ParameterType : null;
            var typeName = parameterType is not null
                ? parameterType.FullName
                : argument.Type.FullName;

            // HarmonyPatch(string typeName, string methodName[, MethodType]) is the only two-string
            // constructor: argument 0 is the target type name and argument 1 is the target method name.
            if (typeName == "System.String"
                && parameters is not null
                && index == 0
                && parameters.Count >= 2
                && parameters[1].ParameterType.FullName == "System.String")
            {
                if (argument.Value is string typeString)
                {
                    int comma = typeString.IndexOf(',');
                    targetType = (comma >= 0 ? typeString[..comma] : typeString).Trim();
                }

                if (arguments.Count > 1 && arguments[1].Value is string methodString)
                {
                    targetMethod = methodString;
                }

                index++;
                continue;
            }

            if (typeName == "HarmonyLib.MethodType" || argument.Type.FullName == "HarmonyLib.MethodType")
            {
                if (argument.Value is not null)
                {
                    try
                    {
                        int raw = Convert.ToInt32(argument.Value, System.Globalization.CultureInfo.InvariantCulture);
                        methodType = raw switch
                        {
                            0 => "Normal",
                            1 => "Getter",
                            2 => "Setter",
                            3 => "Constructor",
                            4 => "StaticConstructor",
                            5 => "Enumerator",
                            6 => "Async",
                            _ => raw.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        };
                    }
                    catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
                    {
                        methodType = argument.Value.ToString();
                    }
                }

                continue;
            }

            switch (typeName)
            {
                case "System.Type":
                    if (argument.Value is TypeReference typeReference)
                    {
                        targetType ??= CecilHelpers.GetTypeFullName(typeReference);
                    }

                    break;
                case "System.String":
                    if (argument.Value is string methodName)
                    {
                        targetMethod ??= methodName;
                    }

                    break;
                case "System.Type[]":
                    AddTypeArray(argument.Value, argumentTypes);
                    break;
                default:
                    if (argument.Value is TypeReference fallbackType)
                    {
                        targetType ??= CecilHelpers.GetTypeFullName(fallbackType);
                    }
                    else if (argument.Value is string fallbackString)
                    {
                        targetMethod ??= fallbackString;
                    }

                    break;
            }
        }

        return new HarmonyTargetInfo(targetType, targetMethod, argumentTypes, methodType);
    }

    private static void AddTypeArray(object? value, List<string> argumentTypes)
    {
        if (value is not IEnumerable<CustomAttributeArgument> items)
        {
            return;
        }

        foreach (var item in items)
        {
            if (item.Value is TypeReference typeReference)
            {
                argumentTypes.Add(CecilHelpers.GetTypeFullName(typeReference));
            }
        }
    }
}
