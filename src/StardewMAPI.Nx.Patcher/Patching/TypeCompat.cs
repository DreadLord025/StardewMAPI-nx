using Mono.Cecil;

namespace StardewMAPI.Nx.Patcher;

/// <summary>Type compatibility checks used while binding patch parameters to target IL stack values.</summary>
internal static class TypeCompat
{
    public static string Normalize(string name) => name.Replace('+', '/');

    public static bool IsSameType(TypeReference a, TypeReference b) =>
        string.Equals(Normalize(a.FullName), Normalize(b.FullName), StringComparison.Ordinal);

    public static TypeDefinition? Resolve(TypeReference type)
    {
        try
        {
            return type is TypeDefinition definition ? definition : type.Resolve();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Returns true when a value of type <paramref name="source"/> can be passed where <paramref name="destination"/> is expected.</summary>
    public static bool IsAssignable(TypeReference source, TypeReference destination)
    {
        if (IsSameType(source, destination))
        {
            return true;
        }

        if (destination.FullName == "System.Object")
        {
            var sourceDefinition = Resolve(source);
            return sourceDefinition is not null && !sourceDefinition.IsValueType;
        }

        var destinationDefinition = Resolve(destination);
        if (destinationDefinition is null)
        {
            return false;
        }

        string destinationName = Normalize(destination.FullName);
        var current = Resolve(source);
        int guard = 0;
        while (current is not null && guard++ < 64)
        {
            if (string.Equals(Normalize(current.FullName), destinationName, StringComparison.Ordinal))
            {
                return true;
            }

            var baseReference = current.BaseType;
            if (baseReference is null)
            {
                break;
            }

            if (string.Equals(Normalize(baseReference.FullName), destinationName, StringComparison.Ordinal))
            {
                return true;
            }

            current = Resolve(baseReference);
        }

        return false;
    }

    public static bool IsInstanceCompatible(TypeDefinition targetType, TypeReference patchParameterType)
    {
        if (targetType.IsValueType)
        {
            return patchParameterType is ByReferenceType byReference &&
                   IsSameType(byReference.ElementType, targetType);
        }

        if (patchParameterType is ByReferenceType or PointerType or FunctionPointerType)
        {
            return false;
        }

        return IsAssignable(targetType, patchParameterType);
    }

    public static bool IsArgumentCompatible(TypeReference targetParameterType, TypeReference patchParameterType)
    {
        if (targetParameterType is ByReferenceType targetByRef)
        {
            return patchParameterType is ByReferenceType patchByRef &&
                   IsSameType(targetByRef.ElementType, patchByRef.ElementType);
        }

        if (targetParameterType is PointerType or FunctionPointerType or GenericParameter)
        {
            return IsSameType(targetParameterType, patchParameterType);
        }

        if (patchParameterType is ByReferenceType patchByRefOnValue)
        {
            // ref/out binding for a by-value target parameter: the patch receives the address of the argument slot.
            return IsSameType(targetParameterType, patchByRefOnValue.ElementType);
        }

        if (patchParameterType is PointerType or FunctionPointerType)
        {
            return false;
        }

        return IsAssignable(targetParameterType, patchParameterType);
    }

    public static bool IsResultCompatible(TypeReference targetReturnType, TypeReference patchParameterType)
    {
        if (patchParameterType is ByReferenceType byReference)
        {
            return IsSameType(byReference.ElementType, targetReturnType);
        }

        if (patchParameterType is PointerType or FunctionPointerType)
        {
            return false;
        }

        return IsAssignable(targetReturnType, patchParameterType);
    }

    public static bool IsFieldCompatible(TypeReference fieldType, TypeReference patchParameterType, bool fieldIsInitOnly)
    {
        if (patchParameterType is ByReferenceType byReference)
        {
            return !fieldIsInitOnly && IsSameType(byReference.ElementType, fieldType);
        }

        if (patchParameterType is PointerType or FunctionPointerType)
        {
            return IsSameType(fieldType, patchParameterType);
        }

        return IsAssignable(fieldType, patchParameterType);
    }
}
