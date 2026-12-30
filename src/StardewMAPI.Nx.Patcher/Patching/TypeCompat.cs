using Mono.Cecil;

namespace StardewMAPI.Nx.Patcher;

/// <summary>Type compatibility checks used while binding patch parameters to target IL stack values.</summary>
internal static class TypeCompat
{
    public static string Normalize(string name) => name.Replace('+', '/');

    public static bool IsSameType(TypeReference a, TypeReference b) =>
        string.Equals(Normalize(a.FullName), Normalize(b.FullName), StringComparison.Ordinal);

    public static bool IsValueType(TypeReference type)
    {
        if (type is ByReferenceType or PointerType or FunctionPointerType or GenericParameter or ArrayType)
        {
            return false;
        }

        if (type is TypeDefinition definition)
        {
            return definition.IsValueType;
        }

        switch (type.FullName)
        {
            case "System.Boolean":
            case "System.Char":
            case "System.SByte":
            case "System.Byte":
            case "System.Int16":
            case "System.UInt16":
            case "System.Int32":
            case "System.UInt32":
            case "System.Int64":
            case "System.UInt64":
            case "System.Single":
            case "System.Double":
            case "System.IntPtr":
            case "System.UIntPtr":
                return true;
            case "System.String":
            case "System.Object":
                return false;
            default:
                return Resolve(type)?.IsValueType ?? false;
        }
    }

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

        return ImplementsOrDerives(source, Normalize(destination.FullName), depth: 0);
    }

    private static bool ImplementsOrDerives(TypeReference source, string destinationName, int depth)
    {
        if (depth > 64)
        {
            return false;
        }

        if (string.Equals(Normalize(source.FullName), destinationName, StringComparison.Ordinal))
        {
            return true;
        }

        TypeDefinition? definition = Resolve(source);
        if (definition is null)
        {
            return false;
        }

        IList<TypeReference>? genericArguments = source is GenericInstanceType genericSource ? genericSource.GenericArguments : null;

        foreach (var implementation in definition.Interfaces)
        {
            TypeReference interfaceType = SubstituteTypeParameters(implementation.InterfaceType, genericArguments);
            if (string.Equals(Normalize(interfaceType.FullName), destinationName, StringComparison.Ordinal)
                || ImplementsOrDerives(interfaceType, destinationName, depth + 1))
            {
                return true;
            }
        }

        if (definition.BaseType is not null)
        {
            TypeReference baseType = SubstituteTypeParameters(definition.BaseType, genericArguments);
            if (string.Equals(Normalize(baseType.FullName), destinationName, StringComparison.Ordinal)
                || ImplementsOrDerives(baseType, destinationName, depth + 1))
            {
                return true;
            }
        }

        return false;
    }

    private static TypeReference SubstituteTypeParameters(TypeReference type, IList<TypeReference>? arguments)
    {
        if (arguments is null || arguments.Count == 0)
        {
            return type;
        }

        switch (type)
        {
            case GenericParameter parameter:
                return parameter.Position >= 0 && parameter.Position < arguments.Count ? arguments[parameter.Position] : type;
            case GenericInstanceType generic:
                var substituted = new GenericInstanceType(generic.ElementType);
                foreach (TypeReference argument in generic.GenericArguments)
                {
                    substituted.GenericArguments.Add(SubstituteTypeParameters(argument, arguments));
                }

                return substituted;
            case ArrayType array:
                return new ArrayType(SubstituteTypeParameters(array.ElementType, arguments), array.Rank);
            case ByReferenceType byReference:
                return new ByReferenceType(SubstituteTypeParameters(byReference.ElementType, arguments));
            default:
                return type;
        }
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
            if (patchParameterType is ByReferenceType patchByRef)
            {
                return IsSameType(targetByRef.ElementType, patchByRef.ElementType);
            }

            if (patchParameterType is PointerType or FunctionPointerType)
            {
                return false;
            }

            // Harmony also binds a by-value patch parameter to a ref/out target parameter by reading the
            // value from the argument slot (for a postfix that is the value produced by the original method).
            return IsSameType(targetByRef.ElementType, patchParameterType) ||
                   (!IsValueType(targetByRef.ElementType) && IsAssignable(targetByRef.ElementType, patchParameterType));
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
            if (IsSameType(byReference.ElementType, targetReturnType))
            {
                return true;
            }

            // Harmony accepts `ref Base __result` for a reference-returning target (for example
            // `ref Item __result` on Ring::Combine or `ref object __result` on a ColoredObject return).
            return !IsValueType(targetReturnType) && IsAssignable(targetReturnType, byReference.ElementType);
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
