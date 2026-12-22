using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace StardewMAPI.Nx.TranspilerHost;

internal static class ReflectionTypeNames
{
    /// <summary>
    /// Formats a reflection type the way Mono.Cecil prints it: nested types use <c>/</c> and generic
    /// instantiations use angle brackets (<c>System.Collections.Generic.IEnumerable`1&lt;HarmonyLib.CodeInstruction&gt;</c>).
    /// </summary>
    public static string Friendly(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.IsByRef)
        {
            return Friendly(type.GetElementType()!) + "&";
        }

        if (type.IsPointer)
        {
            return Friendly(type.GetElementType()!) + "*";
        }

        if (type.IsArray)
        {
            return Friendly(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        }

        if (type.IsGenericParameter)
        {
            throw new NotSupportedException($"generic parameter type '{type.Name}' has no static type reference");
        }

        if (type.IsGenericType)
        {
            Type definition = type.GetGenericTypeDefinition();
            string name = (definition.FullName ?? definition.Name).Replace('+', '/');
            return name + "<" + string.Join(",", type.GetGenericArguments().Select(Friendly)) + ">";
        }

        return (type.FullName ?? type.Name).Replace('+', '/');
    }

    /// <summary>Simple name of the assembly that defines <paramref name="type"/>.</summary>
    public static string AssemblyName(Type type)
    {
        Type definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        while (definition.HasElementType)
        {
            definition = definition.GetElementType()!;
        }

        return definition.Assembly.GetName().Name ?? "";
    }
}

internal sealed class IlSerializer
{
    private readonly Dictionary<Label, int> _labelIds = new();
    private int _nextLabelId;
    private readonly SortedDictionary<int, (string Type, string? Assembly)> _locals = new();
    private string _transpilerName;

    public IlSerializer(string transpilerName)
    {
        _transpilerName = transpilerName;
    }

    public string TranspilerName
    {
        get => _transpilerName;
        set => _transpilerName = value;
    }

    public List<TranspilerInstruction> Serialize(IReadOnlyList<CodeInstruction> instructions)
    {
        var result = new List<TranspilerInstruction>(instructions.Count);
        foreach (CodeInstruction? instruction in instructions)
        {
            if (instruction is null)
            {
                throw new TranspilerHostException("serialize", $"transpiler '{_transpilerName}' returned a null CodeInstruction", _transpilerName);
            }

            OpCode opcode = instruction.opcode;
            var dto = new TranspilerInstruction
            {
                Opcode = unchecked((ushort)opcode.Value),
                OpcodeName = opcode.Name,
            };

            if (instruction.labels is { Count: > 0 })
            {
                dto.Labels = instruction.labels.Select(LabelId).ToList();
            }

            if (instruction.blocks is { Count: > 0 })
            {
                dto.Blocks = new List<TranspilerBlock>(instruction.blocks.Count);
                foreach (ExceptionBlock block in instruction.blocks)
                {
                    var blockDto = new TranspilerBlock { Type = block.blockType.ToString() };
                    if (block.blockType == ExceptionBlockType.BeginCatchBlock && block.catchType is not null)
                    {
                        try
                        {
                            blockDto.CatchType = ReflectionTypeNames.Friendly(block.catchType);
                            blockDto.CatchAssembly = ReflectionTypeNames.AssemblyName(block.catchType);
                        }
                        catch (NotSupportedException ex)
                        {
                            throw new TranspilerHostException("serialize", $"transpiler '{_transpilerName}' emitted an unsupported catch type: {ex.Message}", _transpilerName);
                        }
                    }

                    dto.Blocks.Add(blockDto);
                }
            }

            dto.Operand = SerializeOperand(instruction.operand);
            result.Add(dto);
        }

        return result;
    }

    public List<TranspilerLocal> Locals => _locals
        .Select(pair => new TranspilerLocal { Index = pair.Key, Type = pair.Value.Type, Assembly = pair.Value.Assembly })
        .ToList();

    private int LabelId(Label label)
    {
        if (!_labelIds.TryGetValue(label, out int id))
        {
            id = _nextLabelId++;
            _labelIds[label] = id;
        }

        return id;
    }

    private TranspilerOperand? SerializeOperand(object? operand)
    {
        try
        {
            switch (operand)
            {
                case null:
                    return null;
                case sbyte value:
                    return new TranspilerOperand { Kind = "int32", Int = value };
                case byte value:
                    return new TranspilerOperand { Kind = "int32", Int = value };
                case short value:
                    return new TranspilerOperand { Kind = "int32", Int = value };
                case ushort value:
                    return new TranspilerOperand { Kind = "int32", Int = value };
                case int value:
                    return new TranspilerOperand { Kind = "int32", Int = value };
                case uint value:
                    return new TranspilerOperand { Kind = "int32", Int = value };
                case long value:
                    return new TranspilerOperand { Kind = "int64", Int = value };
                case ulong value when value <= long.MaxValue:
                    return new TranspilerOperand { Kind = "int64", Int = (long)value };
                case float value:
                    return new TranspilerOperand { Kind = "single", Float = value };
                case double value:
                    return new TranspilerOperand { Kind = "double", Float = value };
                case string value:
                    return new TranspilerOperand { Kind = "string", String = value };
                case Label value:
                    return new TranspilerOperand { Kind = "label", Labels = [LabelId(value)] };
                case Label[] values:
                    return new TranspilerOperand { Kind = "labels", Labels = values.Select(LabelId).ToList() };
                case IEnumerable<Label> values:
                    return new TranspilerOperand { Kind = "labels", Labels = values.Select(LabelId).ToList() };
                case LocalBuilder value:
                    RegisterLocal(value);
                    return new TranspilerOperand
                    {
                        Kind = "local",
                        Int = value.LocalIndex,
                        Type = ReflectionTypeNames.Friendly(value.LocalType),
                        Assembly = ReflectionTypeNames.AssemblyName(value.LocalType),
                    };
                case ParameterInfo value:
                    return new TranspilerOperand { Kind = "arg", Int = ArgumentIndex(value) };
                case MethodBase value:
                    return MethodOperand(value);
                case FieldInfo value:
                    return FieldOperand(value);
                case Type value:
                    return new TranspilerOperand
                    {
                        Kind = "type",
                        Type = ReflectionTypeNames.Friendly(value),
                        Assembly = ReflectionTypeNames.AssemblyName(value),
                    };
                default:
                    throw new TranspilerHostException(
                        "serialize",
                        $"transpiler '{_transpilerName}' produced an unsupported operand of type '{operand.GetType().FullName}' ({operand})",
                        _transpilerName);
            }
        }
        catch (NotSupportedException ex)
        {
            throw new TranspilerHostException("serialize", $"transpiler '{_transpilerName}' emitted an unsupported operand: {ex.Message}", _transpilerName);
        }
    }

    private void RegisterLocal(LocalBuilder local)
    {
        (string Type, string? Assembly) entry;
        try
        {
            entry = (ReflectionTypeNames.Friendly(local.LocalType), ReflectionTypeNames.AssemblyName(local.LocalType));
        }
        catch (NotSupportedException ex)
        {
            throw new TranspilerHostException("serialize", $"transpiler '{_transpilerName}' declared an unsupported local type: {ex.Message}", _transpilerName);
        }

        if (_locals.TryGetValue(local.LocalIndex, out var existing))
        {
            if (!string.Equals(existing.Type, entry.Type, StringComparison.Ordinal))
            {
                throw new TranspilerHostException(
                    "serialize",
                    $"transpiler '{_transpilerName}' uses local V_{local.LocalIndex} with conflicting types '{existing.Type}' and '{entry.Type}'",
                    _transpilerName);
            }

            return;
        }

        _locals[local.LocalIndex] = entry;
    }

    private static int ArgumentIndex(ParameterInfo parameter)
    {
        // ParameterInfo.Position excludes the implicit 'this' of instance methods/constructors;
        // ldarg/starg index 0 is 'this'.
        int offset = parameter.Member is MethodBase method && !method.IsStatic ? 1 : 0;
        return parameter.Position + offset;
    }

    private TranspilerOperand MethodOperand(MethodBase method)
    {
        string display = $"{method.DeclaringType?.Name ?? "<dynamic>"}.{method.Name}";
        if (method is DynamicMethod || method.DeclaringType is null || method.Module.Assembly.IsDynamic)
        {
            throw new TranspilerHostException(
                "serialize",
                $"transpiler '{_transpilerName}' emitted a call to dynamic method '{display}' (CodeInstruction.CallClosure with a captured closure/DynamicMethod cannot be represented as static IL)",
                _transpilerName);
        }

        if (method.ContainsGenericParameters)
        {
            throw new TranspilerHostException(
                "serialize",
                $"transpiler '{_transpilerName}' emitted a reference to open generic method '{display}'; open generic operands are not supported",
                _transpilerName);
        }

        Type declaringType = method.DeclaringType
            ?? throw new TranspilerHostException("serialize", $"transpiler '{_transpilerName}' emitted a method operand without a declaring type ({display})", _transpilerName);

        var operand = new TranspilerOperand
        {
            Kind = "method",
            Type = ReflectionTypeNames.Friendly(declaringType),
            Assembly = ReflectionTypeNames.AssemblyName(declaringType),
            Name = method.Name,
            ReturnType = method is MethodInfo info ? ReflectionTypeNames.Friendly(info.ReturnType) : "System.Void",
            Parameters = method.GetParameters().Select(parameter => ReflectionTypeNames.Friendly(parameter.ParameterType)).ToList(),
            Module = method.Module.Assembly.GetName().Name,
            Token = SafeMetadataToken(method),
        };

        if (method is MethodInfo { IsGenericMethod: true } generic)
        {
            List<string> genericArguments = generic.GetGenericArguments().Select(ReflectionTypeNames.Friendly).ToList();
            if (genericArguments.Count > 0)
            {
                operand.GenericArguments = genericArguments;
            }
        }

        return operand;
    }

    private TranspilerOperand FieldOperand(FieldInfo field)
    {
        Type declaringType = field.DeclaringType
            ?? throw new TranspilerHostException("serialize", $"transpiler '{_transpilerName}' emitted a field operand without a declaring type ({field.Name})", _transpilerName);
        return new TranspilerOperand
        {
            Kind = "field",
            Type = ReflectionTypeNames.Friendly(declaringType),
            Assembly = ReflectionTypeNames.AssemblyName(declaringType),
            Name = field.Name,
            FieldType = ReflectionTypeNames.Friendly(field.FieldType),
            Module = field.Module.Assembly.GetName().Name,
            Token = SafeMetadataToken(field),
        };
    }

    private static int? SafeMetadataToken(MemberInfo member)
    {
        try
        {
            return member.MetadataToken;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }
}
