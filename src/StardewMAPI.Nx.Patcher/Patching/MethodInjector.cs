using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Validates supported Harmony prefix/postfix parameter subsets and rewrites
/// target method bodies with Cecil IL injection.
/// </summary>
internal static class MethodInjector
{
    /// <summary>Validates a resolved patch and produces an injection plan without mutating the target.</summary>
    public static bool TryCreatePlan(
        ResolvedPatch resolved,
        out PatchInjectionPlan? plan,
        out string reason,
        out bool unsupported)
    {
        plan = null;
        reason = "";
        unsupported = false;

        var patchMethod = resolved.ScannedPatch.Method;
        var targetMethod = resolved.TargetMethod;
        var targetType = targetMethod.DeclaringType;
        var isVoid = IsVoid(targetMethod.ReturnType);
        var bindings = new List<ParameterBinding>();
        bool usesResult = false;
        bool returnsBool = resolved.Info.PatchKind == PatchKind.Prefix &&
                           patchMethod.ReturnType.FullName == "System.Boolean";

        foreach (var parameter in patchMethod.Parameters)
        {
            var parameterType = parameter.ParameterType;
            var name = parameter.Name ?? "";

            if (name == "__instance")
            {
                if (targetMethod.IsStatic)
                {
                    unsupported = true;
                    reason = $"__instance is not available for static target method '{FormatMethod(targetMethod)}'";
                    return false;
                }

                if (!TypeCompat.IsInstanceCompatible(targetType, parameterType))
                {
                    unsupported = true;
                    reason = $"patch parameter '__instance' of type '{parameterType.FullName}' is not compatible with target type '{targetType.FullName}'";
                    return false;
                }

                bindings.Add(new ParameterBinding
                {
                    PatchParameter = parameter,
                    Kind = InjectionParameterKind.Instance,
                });
                continue;
            }

            if (name == "__result")
            {
                if (isVoid)
                {
                    unsupported = true;
                    reason = $"__result is not available for void target method '{FormatMethod(targetMethod)}'";
                    return false;
                }

                if (!TypeCompat.IsResultCompatible(targetMethod.ReturnType, parameterType))
                {
                    unsupported = true;
                    reason = $"patch parameter '__result' of type '{parameterType.FullName}' is not compatible with target return type '{targetMethod.ReturnType.FullName}'";
                    return false;
                }

                usesResult = true;
                bindings.Add(new ParameterBinding
                {
                    PatchParameter = parameter,
                    Kind = InjectionParameterKind.Result,
                });
                continue;
            }

            if (name.StartsWith("___", StringComparison.Ordinal) && name.Length > 3)
            {
                var fieldName = name[3..];
                var field = FindField(targetType, fieldName);
                if (field is null)
                {
                    unsupported = true;
                    reason = $"injected field '{fieldName}' was not found on target type '{targetType.FullName}' (only fields are supported for ___ arguments)";
                    return false;
                }

                if (field.IsLiteral)
                {
                    unsupported = true;
                    reason = $"injected field '{fieldName}' is a constant and cannot be injected";
                    return false;
                }

                if (!field.IsStatic && targetMethod.IsStatic)
                {
                    unsupported = true;
                    reason = $"cannot inject instance field '{fieldName}' into static target method '{FormatMethod(targetMethod)}'";
                    return false;
                }

                if (!TypeCompat.IsFieldCompatible(field.FieldType, parameterType, field.IsInitOnly))
                {
                    unsupported = true;
                    reason = $"patch parameter '{name}' of type '{parameterType.FullName}' is not compatible with field '{fieldName}' of type '{field.FieldType.FullName}'";
                    return false;
                }

                bindings.Add(new ParameterBinding
                {
                    PatchParameter = parameter,
                    Kind = InjectionParameterKind.Field,
                    Field = field,
                });
                continue;
            }

            if (TryParsePositionalArgument(name, out int positionalIndex))
            {
                if (positionalIndex < 0 || positionalIndex >= targetMethod.Parameters.Count)
                {
                    unsupported = true;
                    reason = $"positional argument '{name}' is out of range for target method '{FormatMethod(targetMethod)}' with {targetMethod.Parameters.Count} parameter(s)";
                    return false;
                }

                var argument = targetMethod.Parameters[positionalIndex];
                if (!TypeCompat.IsArgumentCompatible(argument.ParameterType, parameterType))
                {
                    unsupported = true;
                    reason = $"patch parameter '{name}' of type '{parameterType.FullName}' is not compatible with target parameter '{argument.Name}' of type '{argument.ParameterType.FullName}'";
                    return false;
                }

                bindings.Add(new ParameterBinding
                {
                    PatchParameter = parameter,
                    Kind = InjectionParameterKind.Argument,
                    ArgumentIndex = positionalIndex,
                });
                continue;
            }

            if (name.StartsWith("__", StringComparison.Ordinal))
            {
                unsupported = true;
                reason = $"unsupported Harmony argument '{name}' (supported: __instance, __result, ___field, __0.. positionals, original parameters by name)";
                return false;
            }

            int namedIndex = FindParameterByName(targetMethod, name);
            if (namedIndex < 0)
            {
                unsupported = true;
                reason = $"patch parameter '{name}' does not match any parameter of target method '{FormatMethod(targetMethod)}' and is not a supported Harmony argument";
                return false;
            }

            var namedArgument = targetMethod.Parameters[namedIndex];
            if (!TypeCompat.IsArgumentCompatible(namedArgument.ParameterType, parameterType))
            {
                unsupported = true;
                reason = $"patch parameter '{name}' of type '{parameterType.FullName}' is not compatible with target parameter '{namedArgument.Name}' of type '{namedArgument.ParameterType.FullName}'";
                return false;
            }

            bindings.Add(new ParameterBinding
            {
                PatchParameter = parameter,
                Kind = InjectionParameterKind.Argument,
                ArgumentIndex = namedIndex,
            });
        }

        if (resolved.Info.PatchKind == PatchKind.Postfix &&
            !targetMethod.Body.Instructions.Any(i => i.OpCode.Code == Code.Ret))
        {
            reason = $"target method '{FormatMethod(targetMethod)}' has no ret instruction for postfix injection";
            return false;
        }

        AddAccessibilityWarnings(resolved);

        plan = new PatchInjectionPlan
        {
            Resolved = resolved,
            PrefixReturnsBool = returnsBool,
            UsesResult = usesResult,
            Bindings = bindings,
        };
        return true;
    }

    /// <summary>
    /// Applies prefix plans at method entry and postfix plans before every return
    /// instruction. Returns the number of return points rewritten for postfixes.
    /// </summary>
    public static int Emit(
        MethodDefinition method,
        ModuleDefinition targetModule,
        IReadOnlyList<PatchInjectionPlan> prefixPlans,
        IReadOnlyList<PatchInjectionPlan> postfixPlans)
    {
        var body = method.Body;
        body.InitLocals = true;

        bool isVoid = IsVoid(method.ReturnType);
        bool needsResultLocal = !isVoid &&
            (prefixPlans.Any(p => p.PrefixReturnsBool || p.UsesResult) || postfixPlans.Count > 0);

        VariableDefinition? resultLocal = null;
        if (needsResultLocal)
        {
            resultLocal = new VariableDefinition(targetModule.ImportReference(method.ReturnType));
            body.Variables.Add(resultLocal);
        }

        // Prefix blocks are prepended in reverse order so that the final execution
        // order matches the sorted plan order. Each block's "run original" branch
        // targets the start of the next block (or the original first instruction).
        for (int i = prefixPlans.Count - 1; i >= 0; i--)
        {
            var plan = prefixPlans[i];
            var next = body.Instructions[0];
            var block = BuildPrefixBlock(plan, next, resultLocal, targetModule, method);
            InsertBefore(body, next, block);
        }

        int returnPoints = 0;
        if (postfixPlans.Count > 0)
        {
            var returnInstructions = body.Instructions.Where(i => i.OpCode.Code == Code.Ret).ToList();
            foreach (var ret in returnInstructions)
            {
                returnPoints++;
                var block = BuildPostfixBlock(postfixPlans, resultLocal, targetModule, method);
                var first = block[0];
                RedirectBranchTargets(body, ret, first);
                InsertBefore(body, ret, block);
            }
        }

        return returnPoints;
    }

    private static List<Instruction> BuildPrefixBlock(
        PatchInjectionPlan plan,
        Instruction nextInstruction,
        VariableDefinition? resultLocal,
        ModuleDefinition targetModule,
        MethodDefinition targetMethod)
    {
        var block = new List<Instruction>();
        foreach (var binding in plan.Bindings)
        {
            EmitLoad(block, binding, targetMethod, targetModule, resultLocal);
        }

        var patchReference = targetModule.ImportReference(plan.Resolved.ScannedPatch.Method);
        block.Add(Instruction.Create(OpCodes.Call, patchReference));

        if (plan.PrefixReturnsBool)
        {
            block.Add(Instruction.Create(OpCodes.Brtrue, nextInstruction));
            if (!IsVoid(targetMethod.ReturnType))
            {
                block.Add(Instruction.Create(OpCodes.Ldloc, resultLocal!));
            }

            block.Add(Instruction.Create(OpCodes.Ret));
        }

        return block;
    }

    private static List<Instruction> BuildPostfixBlock(
        IReadOnlyList<PatchInjectionPlan> postfixPlans,
        VariableDefinition? resultLocal,
        ModuleDefinition targetModule,
        MethodDefinition targetMethod)
    {
        var block = new List<Instruction>();
        bool isVoid = IsVoid(targetMethod.ReturnType);
        if (!isVoid)
        {
            block.Add(Instruction.Create(OpCodes.Stloc, resultLocal!));
        }

        foreach (var plan in postfixPlans)
        {
            foreach (var binding in plan.Bindings)
            {
                EmitLoad(block, binding, targetMethod, targetModule, resultLocal);
            }

            var patchReference = targetModule.ImportReference(plan.Resolved.ScannedPatch.Method);
            block.Add(Instruction.Create(OpCodes.Call, patchReference));
        }

        if (!isVoid)
        {
            block.Add(Instruction.Create(OpCodes.Ldloc, resultLocal!));
        }

        return block;
    }

    private static void EmitLoad(
        List<Instruction> block,
        ParameterBinding binding,
        MethodDefinition targetMethod,
        ModuleDefinition targetModule,
        VariableDefinition? resultLocal)
    {
        switch (binding.Kind)
        {
            case InjectionParameterKind.Instance:
                block.Add(Instruction.Create(OpCodes.Ldarg_0));
                break;

            case InjectionParameterKind.Result:
                if (resultLocal is null)
                {
                    throw new InvalidOperationException("Result local was not allocated for __result injection.");
                }

                block.Add(binding.PatchParameter.ParameterType is ByReferenceType
                    ? Instruction.Create(OpCodes.Ldloca, resultLocal)
                    : Instruction.Create(OpCodes.Ldloc, resultLocal));
                break;

            case InjectionParameterKind.Field:
                var field = binding.Field ?? throw new InvalidOperationException("Field binding has no field.");
                var fieldReference = targetModule.ImportReference(field);
                bool byReference = binding.PatchParameter.ParameterType is ByReferenceType;
                if (!field.IsStatic)
                {
                    block.Add(Instruction.Create(OpCodes.Ldarg_0));
                }

                OpCode fieldOpCode;
                if (field.IsStatic)
                {
                    fieldOpCode = byReference ? OpCodes.Ldsflda : OpCodes.Ldsfld;
                }
                else
                {
                    fieldOpCode = byReference ? OpCodes.Ldflda : OpCodes.Ldfld;
                }

                block.Add(Instruction.Create(fieldOpCode, fieldReference));
                break;

            case InjectionParameterKind.Argument:
                if (binding.ArgumentIndex < 0 || binding.ArgumentIndex >= targetMethod.Parameters.Count)
                {
                    throw new InvalidOperationException("Argument binding index is out of range.");
                }

                block.Add(Instruction.Create(OpCodes.Ldarg, targetMethod.Parameters[binding.ArgumentIndex]));
                break;

            default:
                throw new InvalidOperationException($"Unknown injection binding kind '{binding.Kind}'.");
        }
    }

    private static void InsertBefore(Mono.Cecil.Cil.MethodBody body, Instruction target, List<Instruction> block)
    {
        int index = body.Instructions.IndexOf(target);
        if (index < 0)
        {
            throw new InvalidOperationException("Injection target instruction is not part of the method body.");
        }

        foreach (var instruction in block)
        {
            body.Instructions.Insert(index++, instruction);
        }
    }

    private static void RedirectBranchTargets(Mono.Cecil.Cil.MethodBody body, Instruction oldTarget, Instruction newTarget)
    {
        foreach (var instruction in body.Instructions)
        {
            if (ReferenceEquals(instruction.Operand, oldTarget))
            {
                instruction.Operand = newTarget;
            }
            else if (instruction.Operand is Instruction[] targets)
            {
                for (int i = 0; i < targets.Length; i++)
                {
                    if (ReferenceEquals(targets[i], oldTarget))
                    {
                        targets[i] = newTarget;
                    }
                }
            }
        }
    }

    private static FieldDefinition? FindField(TypeDefinition type, string fieldName)
    {
        TypeDefinition? current = type;
        int guard = 0;
        while (current is not null && guard++ < 64)
        {
            foreach (var field in current.Fields)
            {
                if (field.Name == fieldName)
                {
                    return field;
                }
            }

            var baseReference = current.BaseType;
            if (baseReference is null)
            {
                break;
            }

            current = TypeCompat.Resolve(baseReference);
        }

        return null;
    }

    private static int FindParameterByName(MethodDefinition method, string name)
    {
        for (int i = 0; i < method.Parameters.Count; i++)
        {
            if (string.Equals(method.Parameters[i].Name, name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        for (int i = 0; i < method.Parameters.Count; i++)
        {
            if (string.Equals(method.Parameters[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool TryParsePositionalArgument(string name, out int index)
    {
        index = -1;
        if (name.Length < 3 || name[0] != '_' || name[1] != '_')
        {
            return false;
        }

        for (int i = 2; i < name.Length; i++)
        {
            if (!char.IsAsciiDigit(name[i]))
            {
                return false;
            }
        }

        return int.TryParse(name.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }

    private static void AddAccessibilityWarnings(ResolvedPatch resolved)
    {
        var patchMethod = resolved.ScannedPatch.Method;
        var patchType = patchMethod.DeclaringType;
        if (!patchMethod.IsPublic || !IsEffectivelyPublic(patchType))
        {
            resolved.Entry.Warnings.Add(
                $"patch method '{patchType.FullName}::{patchMethod.Name}' is not public; cross-assembly IL access checks may fail at runtime unless the mod assembly's visibility is widened");
        }
    }

    private static bool IsEffectivelyPublic(TypeDefinition type)
    {
        TypeDefinition? current = type;
        while (current is not null)
        {
            if (current.IsNested)
            {
                if (!current.IsNestedPublic)
                {
                    return false;
                }
            }
            else if (!current.IsPublic)
            {
                return false;
            }

            current = current.DeclaringType;
        }

        return true;
    }

    internal static bool IsVoid(TypeReference type) => type.MetadataType == MetadataType.Void;

    internal static string FormatMethod(MethodDefinition method) =>
        $"{method.DeclaringType.FullName}::{method.Name}({string.Join(",", method.Parameters.Select(p => p.ParameterType.FullName))})";
}
