using Mono.Cecil;

namespace StardewMAPI.Nx.Analyzer.Internal;

internal static class CecilHelpers
{
    public const string SmapiModFullName = "StardewModdingAPI.Mod";
    public const string SwitchSmapiModFullName = "SwitchSMAPI.Framework.Mod";
    public const string HarmonyAttributeFullName = "HarmonyLib.HarmonyAttribute";

    public static TypeReference GetElementTypeReference(TypeReference type) => type switch
    {
        GenericInstanceType generic => GetElementTypeReference(generic.ElementType),
        ArrayType array => GetElementTypeReference(array.ElementType),
        ByReferenceType byReference => GetElementTypeReference(byReference.ElementType),
        PointerType pointer => GetElementTypeReference(pointer.ElementType),
        _ => type,
    };

    public static string GetTypeFullName(TypeReference type) => GetElementTypeReference(type).FullName;

    public static bool IsModBaseName(string fullName) =>
        fullName is SmapiModFullName or SwitchSmapiModFullName;

    public static bool InheritsFromMod(TypeDefinition type, CancellationToken cancellationToken)
    {
        var current = type.BaseType;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (current is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullName = GetTypeFullName(current);
            if (IsModBaseName(fullName))
            {
                return true;
            }

            if (!seen.Add(fullName))
            {
                return false;
            }

            var resolved = TryResolve(current);
            if (resolved is null)
            {
                return false;
            }

            current = resolved.BaseType;
        }

        return false;
    }

    public static TypeDefinition? TryResolve(TypeReference? type)
    {
        if (type is null)
        {
            return null;
        }

        try
        {
            return type.Resolve();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    public static IReadOnlyList<string> GetTypeChainNames(TypeReference type, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        TypeReference? current = type;

        while (current is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullName = GetTypeFullName(current);
            if (!seen.Add(fullName))
            {
                break;
            }

            names.Add(fullName);
            var resolved = TryResolve(current);
            current = resolved?.BaseType;
        }

        return names;
    }

    public static bool IsEffectivelyPublic(TypeDefinition type)
    {
        if (type.IsNested)
        {
            return type.IsNestedPublic && type.DeclaringType is not null && IsEffectivelyPublic(type.DeclaringType);
        }

        return type.IsPublic;
    }

    public static IEnumerable<TypeDefinition> EnumerateTypes(ModuleDefinition module)
    {
        foreach (var type in module.Types)
        {
            foreach (var item in EnumerateTypeAndNested(type))
            {
                yield return item;
            }
        }
    }

    public static IEnumerable<TypeDefinition> EnumerateTypeHierarchy(TypeDefinition type, CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        TypeDefinition? current = type;

        while (current is not null && seen.Add(current.FullName))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return current;
            current = current.BaseType is null ? null : TryResolve(current.BaseType);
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
}
