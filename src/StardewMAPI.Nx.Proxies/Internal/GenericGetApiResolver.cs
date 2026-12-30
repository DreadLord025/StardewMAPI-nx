using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.Proxies.Internal;

/// <summary>
/// Expands a <c>GetApi&lt;T&gt;</c> request whose generic argument is a generic parameter (for
/// example <c>BaseIntegration&lt;TApi&gt;.GetValidatedApi</c> or
/// <c>SpaceShared.ModExtensions.GetApi&lt;TInterface&gt;</c>) into the concrete interface types
/// used by closed generic instantiations in the same assembly. Transitive generic parameters are
/// followed (call site -&gt; method parameter -&gt; type parameter).
/// </summary>
internal sealed class GenericGetApiResolver
{
    private const int MaxDepth = 12;

    private readonly ModuleDefinition _module;
    private readonly Dictionary<string, List<GenericInstanceType>> _typeInstances = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<GenericInstanceMethod>> _methodInstances = new(StringComparer.Ordinal);
    private bool _indexed;

    public GenericGetApiResolver(ModuleDefinition module)
    {
        _module = module;
    }

    public IReadOnlyList<TypeReference> Resolve(TypeReference interfaceType, CancellationToken cancellationToken)
    {
        if (interfaceType is not GenericParameter genericParameter)
        {
            return [];
        }

        EnsureIndexed(cancellationToken);
        var results = new List<TypeReference>();
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        ResolveParameter(genericParameter, visiting, results, depth: 0, cancellationToken);

        if (results.Count <= 1)
        {
            return results;
        }

        return results
            .GroupBy(type => type.FullName, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();
    }

    private void EnsureIndexed(CancellationToken cancellationToken)
    {
        if (_indexed)
        {
            return;
        }

        _indexed = true;
        foreach (var type in EnumerateTypes(_module))
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddTypeReference(type.BaseType, cancellationToken);
            foreach (var implementation in type.Interfaces)
            {
                AddTypeReference(implementation.InterfaceType, cancellationToken);
            }

            foreach (var field in type.Fields)
            {
                AddTypeReference(field.FieldType, cancellationToken);
            }

            foreach (var property in type.Properties)
            {
                AddTypeReference(property.PropertyType, cancellationToken);
            }

            foreach (var @event in type.Events)
            {
                AddTypeReference(@event.EventType, cancellationToken);
            }

            foreach (var method in type.Methods)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddTypeReference(method.ReturnType, cancellationToken);
                foreach (var parameter in method.Parameters)
                {
                    AddTypeReference(parameter.ParameterType, cancellationToken);
                }

                if (!method.HasBody)
                {
                    continue;
                }

                foreach (var variable in method.Body.Variables)
                {
                    AddTypeReference(variable.VariableType, cancellationToken);
                }

                foreach (var handler in method.Body.ExceptionHandlers)
                {
                    AddTypeReference(handler.CatchType, cancellationToken);
                }

                foreach (var instruction in method.Body.Instructions)
                {
                    switch (instruction.Operand)
                    {
                        case TypeReference typeReference:
                            AddTypeReference(typeReference, cancellationToken);
                            break;
                        case MethodReference methodReference:
                            AddMethodReference(methodReference, cancellationToken);
                            break;
                        case FieldReference fieldReference:
                            AddTypeReference(fieldReference.DeclaringType, cancellationToken);
                            AddTypeReference(fieldReference.FieldType, cancellationToken);
                            break;
                    }
                }
            }
        }
    }

    private void AddTypeReference(TypeReference? type, CancellationToken cancellationToken)
    {
        switch (type)
        {
            case null:
                return;
            case GenericParameter:
                return;
            case GenericInstanceType genericInstance:
            {
                var key = genericInstance.ElementType.FullName;
                if (!_typeInstances.TryGetValue(key, out var list))
                {
                    list = [];
                    _typeInstances[key] = list;
                }

                list.Add(genericInstance);
                AddTypeReference(genericInstance.ElementType, cancellationToken);
                foreach (var argument in genericInstance.GenericArguments)
                {
                    AddTypeReference(argument, cancellationToken);
                }

                return;
            }
            case ArrayType array:
                AddTypeReference(array.ElementType, cancellationToken);
                return;
            case ByReferenceType byReference:
                AddTypeReference(byReference.ElementType, cancellationToken);
                return;
            case PointerType pointer:
                AddTypeReference(pointer.ElementType, cancellationToken);
                return;
            case OptionalModifierType optionalModifier:
                AddTypeReference(optionalModifier.ModifierType, cancellationToken);
                AddTypeReference(optionalModifier.ElementType, cancellationToken);
                return;
            case RequiredModifierType requiredModifier:
                AddTypeReference(requiredModifier.ModifierType, cancellationToken);
                AddTypeReference(requiredModifier.ElementType, cancellationToken);
                return;
        }
    }

    private void AddMethodReference(MethodReference? method, CancellationToken cancellationToken)
    {
        if (method is null)
        {
            return;
        }

        if (method is GenericInstanceMethod genericInstance)
        {
            var key = MakeMethodKey(genericInstance.ElementMethod);
            if (!_methodInstances.TryGetValue(key, out var list))
            {
                list = [];
                _methodInstances[key] = list;
            }

            list.Add(genericInstance);
            AddMethodReference(genericInstance.ElementMethod, cancellationToken);
            foreach (var argument in genericInstance.GenericArguments)
            {
                AddTypeReference(argument, cancellationToken);
            }

            return;
        }

        AddTypeReference(method.DeclaringType, cancellationToken);
        AddTypeReference(method.ReturnType, cancellationToken);
        foreach (var parameter in method.Parameters)
        {
            AddTypeReference(parameter.ParameterType, cancellationToken);
        }
    }

    private void ResolveParameter(
        GenericParameter parameter,
        HashSet<string> visiting,
        List<TypeReference> results,
        int depth,
        CancellationToken cancellationToken)
    {
        if (depth > MaxDepth)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var ownerKey = MakeOwnerKey(parameter);
        var parameterKey = $"{parameter.Type}:{ownerKey}#{parameter.Position}";
        if (!visiting.Add(parameterKey))
        {
            return;
        }

        try
        {
            if (parameter.Type == GenericParameterType.Method)
            {
                if (_methodInstances.TryGetValue(ownerKey, out var instances))
                {
                    foreach (var instance in instances)
                    {
                        if (parameter.Position < instance.GenericArguments.Count)
                        {
                            ResolveArgument(
                                instance.GenericArguments[parameter.Position],
                                visiting,
                                results,
                                depth + 1,
                                cancellationToken);
                        }
                    }
                }
            }
            else
            {
                if (_typeInstances.TryGetValue(ownerKey, out var instances))
                {
                    foreach (var instance in instances)
                    {
                        if (parameter.Position < instance.GenericArguments.Count)
                        {
                            ResolveArgument(
                                instance.GenericArguments[parameter.Position],
                                visiting,
                                results,
                                depth + 1,
                                cancellationToken);
                        }
                    }
                }
            }
        }
        finally
        {
            visiting.Remove(parameterKey);
        }
    }

    private void ResolveArgument(
        TypeReference argument,
        HashSet<string> visiting,
        List<TypeReference> results,
        int depth,
        CancellationToken cancellationToken)
    {
        switch (argument)
        {
            case GenericParameter nested:
                ResolveParameter(nested, visiting, results, depth, cancellationToken);
                return;
            case GenericInstanceType genericInstance when ContainsGenericParameter(genericInstance):
                return;
            default:
                results.Add(argument);
                return;
        }
    }

    private static bool ContainsGenericParameter(TypeReference type) => type switch
    {
        GenericParameter => true,
        GenericInstanceType genericInstance => genericInstance.GenericArguments.Any(ContainsGenericParameter),
        ArrayType array => ContainsGenericParameter(array.ElementType),
        ByReferenceType byReference => ContainsGenericParameter(byReference.ElementType),
        PointerType pointer => ContainsGenericParameter(pointer.ElementType),
        _ => false,
    };

    private static string MakeOwnerKey(GenericParameter parameter)
    {
        var provider = parameter.Owner;
        return provider switch
        {
            MethodDefinition method => MakeMethodKey(method),
            MethodReference method => MakeMethodKey(method),
            TypeDefinition type => type.FullName,
            TypeReference type => type.FullName,
            _ => provider?.ToString() ?? string.Empty,
        };
    }

    private static string MakeMethodKey(MethodReference method)
    {
        var declaringType = method.DeclaringType is GenericInstanceType generic
            ? generic.ElementType.FullName
            : method.DeclaringType?.FullName ?? string.Empty;
        return $"{declaringType}|{method.Name}|{method.GenericParameters.Count}|{method.Parameters.Count}|"
            + string.Join(",", method.Parameters.Select(parameter => parameter.ParameterType.FullName));
    }

    private static IEnumerable<TypeDefinition> EnumerateTypes(ModuleDefinition module)
    {
        foreach (var type in module.Types)
        {
            foreach (var nested in EnumerateType(type))
            {
                yield return nested;
            }
        }

        static IEnumerable<TypeDefinition> EnumerateType(TypeDefinition type)
        {
            yield return type;
            foreach (var nested in type.NestedTypes)
            {
                foreach (var item in EnumerateType(nested))
                {
                    yield return item;
                }
            }
        }
    }
}
