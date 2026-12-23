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

internal sealed record HarmonyTargetInfo(string? TargetType, string? TargetMethod, IReadOnlyList<string> ArgumentTypes)
{
    public static HarmonyTargetInfo Empty { get; } = new(null, null, []);

    public static HarmonyTargetInfo Merge(HarmonyTargetInfo preferred, HarmonyTargetInfo fallback) => new(
        preferred.TargetType ?? fallback.TargetType,
        preferred.TargetMethod ?? fallback.TargetMethod,
        preferred.ArgumentTypes.Count > 0 ? preferred.ArgumentTypes : fallback.ArgumentTypes);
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

                var target = HarmonyTargetInfo.Merge(methodTarget, classTarget);
                var isGeneric = method.HasGenericParameters || type.HasGenericParameters;
                var parameterNames = method.Parameters.Select(parameter => parameter.Name ?? string.Empty).ToArray();
                var parameterTypes = method.Parameters.Select(parameter => parameter.ParameterType.FullName).ToArray();
                foreach (var kind in kinds.Distinct())
                {
                    patches.Add(new HarmonyPatchInfo
                    {
                        PatchType = type.FullName,
                        PatchMethod = method.Name,
                        TargetType = target.TargetType,
                        TargetMethod = target.TargetMethod,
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

    private static HarmonyTargetInfo ParseTarget(CustomAttribute attribute)
    {
        string? targetType = null;
        string? targetMethod = null;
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

        return new HarmonyTargetInfo(targetType, targetMethod, argumentTypes);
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
