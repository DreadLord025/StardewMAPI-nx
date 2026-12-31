using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Generic JIT-sink conduit for mod assemblies: rewrites runtime <c>DynamicMethod</c>/<c>ILGenerator</c> usage to
/// the AOT-safe recorder/interpreter in <c>StardewMAPI.Nx.JitShim</c>, and rewrites
/// <c>Expression&lt;T&gt;.Compile()</c> / <c>LambdaExpression.Compile()</c> to the shim's expression interpreter.
/// Applies to any assembly (it is opt-in and never part of the default game pass set).
/// </summary>
internal sealed class AotJitShimPass : IOptInPatchPass
{
    private const string ShimAssemblyName = "StardewMAPI.Nx.JitShim";
    private const string ShimNamespace = "StardewMAPI.Nx.JitShim";
    private const string DynamicMethodType = "System.Reflection.Emit.DynamicMethod";
    private const string ILGeneratorType = "System.Reflection.Emit.ILGenerator";
    private const string LocalBuilderType = "System.Reflection.Emit.LocalBuilder";
    private const string LabelType = "System.Reflection.Emit.Label";
    private const string ParameterBuilderType = "System.Reflection.Emit.ParameterBuilder";
    private const string ExpressionOfTType = "System.Linq.Expressions.Expression`1";
    private const string LambdaExpressionType = "System.Linq.Expressions.LambdaExpression";
    private const string SignatureHelperType = "System.Reflection.Emit.SignatureHelper";

    private static readonly Dictionary<string, string> s_swappedTypes = new(StringComparer.Ordinal)
    {
        [DynamicMethodType] = "ShimDynamicMethod",
        [ILGeneratorType] = "ShimILGenerator",
        [LocalBuilderType] = "ShimLocal",
        [LabelType] = "ShimLabel",
        [ParameterBuilderType] = "ShimParameter",
    };

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.AotJitShimId,
        "AOT-safe DynamicMethod / Expression.Compile conduit",
        "Rewrites System.Reflection.Emit.DynamicMethod + ILGenerator factories and compiled LINQ expression lambdas in a mod assembly to StardewMAPI.Nx.JitShim (record emitted IL / evaluate the expression tree with reflection; typed Func/Action delegate binders), so no JIT is needed at runtime.",
        "Any assembly that constructs DynamicMethod (ctor/GetILGenerator/Emit/CreateDelegate) and/or calls Expression<TDelegate>.Compile or LambdaExpression.Compile",
        GamePatchRisk.Low,
        "The emitted IL subset (arguments/locals/fields/calls/newobj/box/casts/branches/arrays) is interpreted; the expression subset covers member access, assignment, calls, conversions and common operators. Runtime delegate types that are only known as a System.Type (Expression.GetFuncType style) are bound through MakeGenericMethod over Func/Action binders (generic sharing). Assemblies that use DynamicMethod as a MethodBase/MethodInfo value in a member signature, or ILGenerator.Emit overloads outside the supported set, are reported Unsupported and left untouched.",
        TargetAssembly: null);

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;

        if (module.AssemblyReferences.Any(reference => string.Equals(reference.Name, ShimAssemblyName, StringComparison.OrdinalIgnoreCase)))
        {
            return execution.Skipped("Assembly already references StardewMAPI.Nx.JitShim (already patched).");
        }

        bool hasDynamicMethod = false;
        bool hasExpressionCompile = false;
        var unsupported = new List<string>();
        var swappedRefs = new List<(MethodReference Reference, string RootType, MethodDefinition Method)>();

        foreach (TypeDefinition type in EnumerateTypes(module))
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody)
                {
                    continue;
                }

                foreach (Instruction instruction in method.Body.Instructions)
                {
                    if (instruction.Operand is not MethodReference mr)
                    {
                        continue;
                    }

                    if (IsSwappedMember(mr, out string? rootType))
                    {
                        swappedRefs.Add((mr, rootType!, method));
                        if (rootType == DynamicMethodType && mr.Name is ".ctor" or "GetILGenerator")
                        {
                            hasDynamicMethod = true;
                        }
                    }
                    else if (IsExpressionCompile(mr))
                    {
                        if (instruction.OpCode.Code is Code.Ldftn or Code.Ldvirtftn)
                        {
                            unsupported.Add($"method group '{mr.Name}' in '{method.Name}' is used as a delegate operand (ldftn/ldvirtftn); the shim only rewrites direct call sites");
                        }
                        else
                        {
                            hasExpressionCompile = true;
                        }
                    }
                    else if (IsDynamicMethodMember(mr, "CreateDelegate") && instruction.OpCode.Code is Code.Ldftn or Code.Ldvirtftn)
                    {
                        unsupported.Add($"DynamicMethod.CreateDelegate method group in '{method.Name}' is used as a delegate operand (ldftn/ldvirtftn)");
                    }
                }
            }
        }

        if (!hasDynamicMethod && !hasExpressionCompile)
        {
            // ponytail: AssemblyBuilder/TypeBuilder/MethodBuilder dynamic-type generation (StardewHack HackImpl<T>,
            // BetterCrafting Pintail proxy) is a much larger JIT sink and is left untouched for now; add a second
            // pass or pre-generated proxy types when such a path is actually reached on device.
            return execution.Skipped("No runtime DynamicMethod or Expression.Compile usage found (ILGenerator-only/metadata emit usage is left untouched).");
        }

        if (hasDynamicMethod)
        {
            foreach (TypeDefinition type in EnumerateTypes(module))
            {
                ValidateTypeSignatures(type, unsupported);
            }

            foreach ((MethodReference reference, string rootType, MethodDefinition method) in swappedRefs)
            {
                ValidateSwappedMember(reference, rootType, method, unsupported);
            }
        }

        if (unsupported.Count > 0)
        {
            string examples = string.Join("; ", unsupported.Distinct(StringComparer.Ordinal).Take(4));
            return execution.Unsupported($"Unsupported reflection-emit/expression shape: {examples}");
        }

        var refs = new ShimRefs(module) { SwapEmit = hasDynamicMethod };
        var signatureActions = new List<Action>();
        var methodPlans = new List<(MethodDefinition Method, List<Action> Actions)>();
        var editNotes = new List<string>();

        // Type-level signature rewrites (fields, parameters, return types, base types).
        foreach (TypeDefinition type in EnumerateTypes(module))
        {
            RewriteTypeSignature(type, refs, signatureActions, editNotes);
        }

        // Method body rewrites.
        foreach (TypeDefinition type in EnumerateTypes(module))
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody)
                {
                    continue;
                }

                var methodActions = new List<Action>();
                bool changed = RewriteMethodBody(method, refs, methodActions, editNotes);
                if (changed)
                {
                    methodPlans.Add((method, methodActions));
                }
            }
        }

        if (signatureActions.Count == 0 && methodPlans.Count == 0)
        {
            return execution.Skipped("No rewritable DynamicMethod/Expression.Compile sites found.");
        }

        if (methodPlans.Count == 0)
        {
            MethodDefinition anchor = EnumerateTypes(module).SelectMany(t => t.Methods).FirstOrDefault(m => m.HasBody)
                ?? throw new InvalidOperationException("Module has no method body to anchor the edit report.");
            methodPlans.Add((anchor, []));
        }

        int totalActions = signatureActions.Count + methodPlans.Sum(plan => plan.Actions.Count);
        string reason = $"AOT JIT conduit: {totalActions} recorded edit(s) across {methodPlans.Count} method(s): {string.Join(", ", editNotes.Distinct(StringComparer.Ordinal).Take(6))}";
        for (int i = 0; i < methodPlans.Count; i++)
        {
            (MethodDefinition method, List<Action> methodActions) = methodPlans[i];
            List<Action> toRun = i == 0 ? [.. signatureActions, .. methodActions] : methodActions;
            execution.CommitEdit(method, $"{reason} [{method.Name}]", _ =>
            {
                foreach (Action action in toRun)
                {
                    action();
                }
            });
        }

        return execution.Applied(reason);
    }

    private static IEnumerable<TypeDefinition> EnumerateTypes(ModuleDefinition module)
    {
        foreach (TypeDefinition type in module.Types)
        {
            foreach (TypeDefinition nested in EnumerateTypeTree(type))
            {
                yield return nested;
            }
        }
    }

    private static IEnumerable<TypeDefinition> EnumerateTypeTree(TypeDefinition type)
    {
        yield return type;
        foreach (TypeDefinition nested in type.NestedTypes)
        {
            foreach (TypeDefinition child in EnumerateTypeTree(nested))
            {
                yield return child;
            }
        }
    }

    private static void ValidateTypeSignatures(TypeDefinition type, List<string> unsupported)
    {
        if (ContainsSwappedTypeThatEscapes(type.BaseType))
        {
            unsupported.Add($"type '{type.FullName}' derives from DynamicMethod");
        }

        foreach (FieldDefinition field in type.Fields)
        {
            if (ContainsTypeNamed(field.FieldType, DynamicMethodType))
            {
                unsupported.Add($"field '{type.FullName}::{field.Name}' has type DynamicMethod");
            }
        }

        foreach (ParameterDefinition parameter in type.Methods.Where(m => m.HasBody || m.IsAbstract).SelectMany(m => m.Parameters))
        {
            if (ContainsTypeNamed(parameter.ParameterType, DynamicMethodType))
            {
                unsupported.Add($"parameter '{parameter.Name}' has type DynamicMethod");
            }
        }

        foreach (MethodDefinition method in type.Methods)
        {
            if (ContainsTypeNamed(method.ReturnType, DynamicMethodType))
            {
                unsupported.Add($"method '{type.FullName}::{method.Name}' returns DynamicMethod");
            }

            foreach (ParameterDefinition parameter in method.Parameters)
            {
                if (ContainsTypeNamed(parameter.ParameterType, DynamicMethodType))
                {
                    unsupported.Add($"method '{type.FullName}::{method.Name}' parameter '{parameter.Name}' is DynamicMethod");
                }
            }
        }
    }

    private static bool ContainsSwappedTypeThatEscapes(TypeReference? type) => ContainsTypeNamed(type, DynamicMethodType);

    private static bool ContainsTypeNamed(TypeReference? type, string fullName)
    {
        if (type is null)
        {
            return false;
        }

        if (type is GenericInstanceType git)
        {
            if (ContainsTypeNamed(git.ElementType, fullName))
            {
                return true;
            }

            foreach (TypeReference argument in git.GenericArguments)
            {
                if (ContainsTypeNamed(argument, fullName))
                {
                    return true;
                }
            }

            return false;
        }

        if (type is TypeSpecification spec)
        {
            return ContainsTypeNamed(spec.ElementType, fullName);
        }

        return string.Equals(type.FullName, fullName, StringComparison.Ordinal);
    }

    private static bool IsSwappedMember(MethodReference mr, out string? rootType)
    {
        TypeReference declaring = mr.DeclaringType;
        while (declaring is GenericInstanceType git)
        {
            declaring = git.ElementType;
        }

        if (s_swappedTypes.ContainsKey(declaring.FullName))
        {
            rootType = declaring.FullName;
            return true;
        }

        rootType = null;
        return false;
    }

    private static void ValidateSwappedMember(MethodReference mr, string rootType, MethodDefinition method, List<string> unsupported)
    {
        switch (rootType)
        {
            case DynamicMethodType:
                if (mr.Name == ".ctor")
                {
                    if (!IsSupportedDynamicMethodCtor(mr))
                    {
                        unsupported.Add($"DynamicMethod constructor shape in '{method.Name}'");
                    }
                }
                else if (mr.Name == "GetILGenerator")
                {
                    if (mr.Parameters.Count > 1)
                    {
                        unsupported.Add($"DynamicMethod.GetILGenerator overload in '{method.Name}'");
                    }
                }
                else if (mr.Name == "CreateDelegate")
                {
                    if (mr.Parameters.Count > 1 || (mr.Parameters.Count == 1 && mr.Parameters[0].ParameterType.FullName != "System.Type"))
                    {
                        unsupported.Add($"DynamicMethod.CreateDelegate overload in '{method.Name}'");
                    }
                }
                else if (mr.Name == "DefineParameter")
                {
                    if (mr.Parameters.Count != 3)
                    {
                        unsupported.Add($"DynamicMethod.DefineParameter overload in '{method.Name}'");
                    }
                }
                else if (mr.Name != "ToString")
                {
                    unsupported.Add($"DynamicMethod.{mr.Name} in '{method.Name}'");
                }

                // ponytail: BETAS.DynamicPatcher.DynamicFactory returns DynamicMethod and passes it to Harmony as a
                // MethodBase; ShimDynamicMethod derives from MethodInfo so it is a value-type-compatible MethodInfo,
                // but returning a replaced DynamicMethod from a member signature is not rewritten yet (that path is
                // dormant unless a content pack supplies Spiderbuttons.BETAS/HarmonyPatches).

                break;

            case ILGeneratorType:
                if (mr.Name == "Emit")
                {
                    if (!IsSupportedEmit(mr))
                    {
                        unsupported.Add($"ILGenerator.Emit({DescribeParameters(mr)}) in '{method.Name}'");
                    }
                }
                else if (mr.Name == "DeclareLocal")
                {
                    if (mr.Parameters.Count > 2 || (mr.Parameters.Count >= 1 && mr.Parameters[0].ParameterType.FullName != "System.Type"))
                    {
                        unsupported.Add($"ILGenerator.DeclareLocal({DescribeParameters(mr)}) in '{method.Name}'");
                    }
                }
                else if (mr.Name == "DefineLabel")
                {
                    if (mr.Parameters.Count != 0)
                    {
                        unsupported.Add($"ILGenerator.DefineLabel overload in '{method.Name}'");
                    }
                }
                else if (mr.Name == "MarkLabel")
                {
                    if (mr.Parameters.Count != 1)
                    {
                        unsupported.Add($"ILGenerator.MarkLabel overload in '{method.Name}'");
                    }
                }
                else
                {
                    unsupported.Add($"ILGenerator.{mr.Name} in '{method.Name}'");
                }

                break;

            case LocalBuilderType:
                if (mr.Name is not ("get_LocalIndex" or "get_LocalType" or "get_IsPinned" or "ToString"))
                {
                    unsupported.Add($"LocalBuilder.{mr.Name} in '{method.Name}'");
                }

                break;

            case LabelType:
                unsupported.Add($"Label.{mr.Name} in '{method.Name}'");
                break;

            case ParameterBuilderType:
                unsupported.Add($"ParameterBuilder.{mr.Name} in '{method.Name}'");
                break;
        }
    }

    private static bool IsSupportedDynamicMethodCtor(MethodReference mr)
    {
        int count = mr.Parameters.Count;
        if (count is < 3 or > 5)
        {
            return false;
        }

        if (mr.Parameters[0].ParameterType.FullName != "System.String"
            || mr.Parameters[1].ParameterType.FullName != "System.Type"
            || mr.Parameters[2].ParameterType.FullName != "System.Type[]")
        {
            return false;
        }

        if (count == 3)
        {
            return true;
        }

        if (count == 4)
        {
            string fourth = mr.Parameters[3].ParameterType.FullName;
            return fourth is "System.Boolean" or "System.Type";
        }

        return mr.Parameters[3].ParameterType.FullName == "System.Type"
            && mr.Parameters[4].ParameterType.FullName == "System.Boolean";
    }

    private static bool IsSupportedEmit(MethodReference mr)
    {
        if (mr.Parameters.Count == 0 || mr.Parameters[0].ParameterType.FullName != "System.Reflection.Emit.OpCode")
        {
            return false;
        }

        if (mr.Parameters.Count == 1)
        {
            return true;
        }

        if (mr.Parameters.Count != 2)
        {
            return false;
        }

        string operand = mr.Parameters[1].ParameterType.FullName;
        if (operand == SignatureHelperType)
        {
            // The shim provides a throwing stub for this overload; StardewUI's wrapper references it but never calls it.
            return true;
        }

        return operand is "System.Byte" or "System.SByte" or "System.Int16" or "System.Int32" or "System.Int64"
            or "System.Single" or "System.Double" or "System.String" or "System.Type"
            or "System.Reflection.FieldInfo" or "System.Reflection.MethodInfo" or "System.Reflection.ConstructorInfo"
            or "System.Reflection.Emit.Label" or "System.Reflection.Emit.Label[]" or "System.Reflection.Emit.LocalBuilder";
    }

    private static string DescribeParameters(MethodReference mr) => string.Join(", ", mr.Parameters.Select(p => p.ParameterType.Name));

    private static bool IsExpressionCompile(MethodReference mr)
    {
        if (mr.Name != "Compile")
        {
            return false;
        }

        TypeReference declaring = mr.DeclaringType;
        if (declaring is GenericInstanceType git && git.ElementType.FullName == ExpressionOfTType)
        {
            // Only Expression<TDelegate>.Compile() has a matching typed shim entry. The
            // Compile(bool)/Compile(DebugInfoGenerator) overloads return TDelegate while
            // ExprShim.CompileUntyped returns Delegate (and the DebugInfoGenerator argument is not
            // a bool); leave those overloads untouched instead of emitting invalid/mistyped IL.
            return mr.Parameters.Count == 0;
        }

        if (declaring.FullName != LambdaExpressionType)
        {
            return false;
        }

        // LambdaExpression.Compile() returns Delegate and Compile(bool) matches
        // CompileUntyped(LambdaExpression, bool); Compile(DebugInfoGenerator) is left untouched.
        return mr.Parameters.Count == 0
            || (mr.Parameters.Count == 1 && mr.Parameters[0].ParameterType.FullName == "System.Boolean");
    }

    private static void RewriteTypeSignature(TypeDefinition type, ShimRefs refs, List<Action> actions, List<string> notes)
    {
        if (RewriteMaybe(type.BaseType, refs) is { } newBase)
        {
            actions.Add(() => type.BaseType = newBase);
        }

        for (int i = 0; i < type.GenericParameters.Count; i++)
        {
            GenericParameter gp = type.GenericParameters[i];
            foreach (GenericParameterConstraint constraint in gp.Constraints)
            {
                if (RewriteMaybe(constraint.ConstraintType, refs) is { } newConstraint)
                {
                    actions.Add(() => constraint.ConstraintType = newConstraint);
                }
            }
        }

        for (int i = 0; i < type.Interfaces.Count; i++)
        {
            InterfaceImplementation implementation = type.Interfaces[i];
            if (RewriteMaybe(implementation.InterfaceType, refs) is { } newInterface)
            {
                actions.Add(() => implementation.InterfaceType = newInterface);
            }
        }

        foreach (FieldDefinition field in type.Fields)
        {
            if (RewriteMaybe(field.FieldType, refs) is { } newFieldType)
            {
                notes.Add($"field type {type.Name}.{field.Name}");
                actions.Add(() => field.FieldType = newFieldType);
            }
        }

        foreach (PropertyDefinition property in type.Properties)
        {
            if (RewriteMaybe(property.PropertyType, refs) is { } newPropertyType)
            {
                actions.Add(() => property.PropertyType = newPropertyType);
            }

            foreach (ParameterDefinition parameter in property.Parameters)
            {
                if (RewriteMaybe(parameter.ParameterType, refs) is { } newParameterType)
                {
                    actions.Add(() => parameter.ParameterType = newParameterType);
                }
            }
        }

        foreach (EventDefinition evt in type.Events)
        {
            if (RewriteMaybe(evt.EventType, refs) is { } newEventType)
            {
                actions.Add(() => evt.EventType = newEventType);
            }
        }

        foreach (MethodDefinition method in type.Methods)
        {
            if (RewriteMaybe(method.ReturnType, refs) is { } newReturnType)
            {
                notes.Add($"method signature {method.Name}");
                actions.Add(() => method.ReturnType = newReturnType);
            }

            foreach (ParameterDefinition parameter in method.Parameters)
            {
                if (RewriteMaybe(parameter.ParameterType, refs) is { } newParameterType)
                {
                    notes.Add($"parameter type {method.Name}");
                    actions.Add(() => parameter.ParameterType = newParameterType);
                }
            }

            foreach (MethodReference over in method.Overrides)
            {
                if (RewriteMaybe(over, refs) is { } newOverride)
                {
                    actions.Add(() => method.Overrides[method.Overrides.IndexOf(over)] = (MethodReference)newOverride);
                }
            }

            foreach (GenericParameter gp in method.GenericParameters)
            {
                foreach (GenericParameterConstraint constraint in gp.Constraints)
                {
                    if (RewriteMaybe(constraint.ConstraintType, refs) is { } newConstraint)
                    {
                        actions.Add(() => constraint.ConstraintType = newConstraint);
                    }
                }
            }
        }
    }

    private static bool RewriteMethodBody(MethodDefinition method, ShimRefs refs, List<Action> actions, List<string> notes)
    {
        bool changed = false;
        MethodBody body = method.Body;

        foreach (VariableDefinition variable in body.Variables)
        {
            if (RewriteMaybe(variable.VariableType, refs) is { } newType)
            {
                changed = true;
                actions.Add(() => variable.VariableType = newType);
            }
        }

        foreach (ExceptionHandler handler in body.ExceptionHandlers)
        {
            if (handler.CatchType is not null && RewriteMaybe(handler.CatchType, refs) is { } newCatch)
            {
                changed = true;
                actions.Add(() => handler.CatchType = newCatch);
            }
        }

        for (int index = 0; index < body.Instructions.Count; index++)
        {
            Instruction instruction = body.Instructions[index];
            if (instruction.Operand is not MethodReference mr)
            {
                if (instruction.Operand is TypeReference tr)
                {
                    if (RewriteMaybe(tr, refs) is { } newType)
                    {
                        changed = true;
                        notes.Add($"type operand {method.Name}");
                        actions.Add(() => instruction.Operand = newType);
                    }
                }
                else if (instruction.Operand is FieldReference fr)
                {
                    if (RewriteFieldReference(fr, refs) is { } newField)
                    {
                        changed = true;
                        notes.Add($"field operand {method.Name}");
                        actions.Add(() => instruction.Operand = newField);
                    }
                }

                continue;
            }

            // 1. Expression<TDelegate>.Compile() / LambdaExpression.Compile() -> ExprShim.
            // Only direct calls may be retargeted: ldftn/ldvirtftn method-group operands have a different stack shape.
            bool directCall = instruction.OpCode.Code is Code.Call or Code.Callvirt;
            if (directCall && IsExpressionCompile(mr))
            {
                MethodReference replacement = BuildExpressionReplacement(mr, refs);
                changed = true;
                notes.Add($"Expression.Compile -> ExprShim at {method.Name}");
                actions.Add(() =>
                {
                    instruction.OpCode = OpCodes.Call;
                    instruction.Operand = replacement;
                });
                continue;
            }

            // 2. DynamicMethod.CreateDelegate<TDelegate>() -> typed Bindings binder.
            if (directCall && IsDynamicMethodMember(mr, "CreateDelegate") && mr is GenericInstanceMethod gim && gim.GenericArguments.Count == 1)
            {
                MethodReference replacement = BuildBindingsDelegateReplacement(gim.GenericArguments[0], refs, typedOnly: true);
                changed = true;
                notes.Add($"CreateDelegate<T> -> Bindings at {method.Name}");
                actions.Add(() =>
                {
                    instruction.OpCode = OpCodes.Call;
                    instruction.Operand = replacement;
                });
                continue;
            }

            // 3. DynamicMethod.CreateDelegate(typeof(Func<...>)) -> typed Bindings binder (ldtoken + GetTypeFromHandle removed).
            if (directCall && IsDynamicMethodMember(mr, "CreateDelegate") && mr.Parameters.Count == 1 && mr.Parameters[0].ParameterType.FullName == "System.Type")
            {
                MethodReference? typedReplacement = TryBuildTypedCreateDelegateReplacement(body, index, refs);
                if (typedReplacement is not null)
                {
                    Instruction ldtokenInstruction = body.Instructions[index - 2];
                    Instruction getTypeInstruction = body.Instructions[index - 1];
                    if (IsBranchOrHandlerTarget(body, ldtokenInstruction) || IsBranchOrHandlerTarget(body, getTypeInstruction))
                    {
                        continue;
                    }

                    changed = true;
                    notes.Add($"CreateDelegate(typeof(Func/Action)) -> Bindings at {method.Name}");
                    actions.Add(() =>
                    {
                        ldtokenInstruction.OpCode = OpCodes.Nop;
                        ldtokenInstruction.Operand = null;
                        getTypeInstruction.OpCode = OpCodes.Nop;
                        getTypeInstruction.Operand = null;
                        instruction.OpCode = OpCodes.Call;
                        instruction.Operand = typedReplacement;
                    });
                    continue;
                }
            }

            // 4. Plain member reference type rewrite.
            MethodReference rewritten = RewriteMethodReference(mr, refs);
            if (!ReferenceEquals(rewritten, mr))
            {
                changed = true;
                notes.Add($"emit reference -> JitShim at {method.Name}");
                actions.Add(() => instruction.Operand = rewritten);
            }
        }

        return changed;
    }

    private static bool IsDynamicMethodMember(MethodReference mr, string name)
    {
        return mr.Name == name && IsSwappedMember(mr, out string? root) && root == DynamicMethodType;
    }

    private static bool IsBranchOrHandlerTarget(MethodBody body, Instruction target)
    {
        foreach (Instruction instruction in body.Instructions)
        {
            if (ReferenceEquals(instruction.Operand, target))
            {
                return true;
            }

            if (instruction.Operand is Instruction[] targets && targets.Any(t => ReferenceEquals(t, target)))
            {
                return true;
            }
        }

        foreach (ExceptionHandler handler in body.ExceptionHandlers)
        {
            if (ReferenceEquals(handler.TryStart, target) || ReferenceEquals(handler.TryEnd, target)
                || ReferenceEquals(handler.HandlerStart, target) || ReferenceEquals(handler.HandlerEnd, target)
                || ReferenceEquals(handler.FilterStart, target))
            {
                return true;
            }
        }

        return false;
    }

    private static MethodReference? TryBuildTypedCreateDelegateReplacement(MethodBody body, int callIndex, ShimRefs refs)
    {
        if (callIndex < 2)
        {
            return null;
        }

        Instruction ldtokenInstruction = body.Instructions[callIndex - 2];
        Instruction getTypeInstruction = body.Instructions[callIndex - 1];
        if (ldtokenInstruction.OpCode.Code != Code.Ldtoken || ldtokenInstruction.Operand is not TypeReference tokenType)
        {
            return null;
        }

        if (getTypeInstruction.OpCode.Code is not (Code.Call or Code.Callvirt)
            || getTypeInstruction.Operand is not MethodReference getTypeMr
            || getTypeMr.Name != "GetTypeFromHandle")
        {
            return null;
        }

        if (!TryMapDelegateShape(tokenType, out _, out _, out _))
        {
            return null;
        }

        return BuildBindingsDelegateReplacement(tokenType, refs, typedOnly: false);
    }

    private static MethodReference BuildBindingsDelegateReplacement(TypeReference delegateType, ShimRefs refs, bool typedOnly)
    {
        TypeReference shimDynamicMethod = refs.Get("ShimDynamicMethod");
        TypeReference bindings = refs.Get("Bindings");
        if (TryMapDelegateShape(delegateType, out bool isAction, out string methodName, out TypeReference[] genericArgs))
        {
            string bindName = isAction ? "BindAction" : "BindFunc";
            _ = methodName;
            return refs.MakeDelegateBinderReference(bindings, bindName, delegateType, CleanTypes(genericArgs, refs), [shimDynamicMethod], useFirstGenericAsReturn: false);
        }

        _ = typedOnly;
        // Generic parameter or unknown delegate type: runtime binding (Func/Action shapes only).
        TypeReference boundReturn = CleanType(delegateType, refs);
        return refs.MakeDelegateBinderReference(bindings, "BindDelegate", refs.GetSystemType("Delegate"), [boundReturn], [shimDynamicMethod], useFirstGenericAsReturn: true);
    }

    private static MethodReference BuildExpressionReplacement(MethodReference mr, ShimRefs refs)
    {
        TypeReference exprShim = refs.Get("ExprShim");
        TypeReference lambda = refs.GetExpressionType("LambdaExpression");
        TypeReference declaring = mr.DeclaringType;
        if (declaring is GenericInstanceType git && git.ElementType.FullName == ExpressionOfTType)
        {
            TypeReference delegateType = git.GenericArguments[0];
            // Only zero-parameter Compile() reaches this branch (see IsExpressionCompile).
            if (TryMapDelegateShape(delegateType, out bool isAction, out string methodName, out TypeReference[] genericArgs))
            {
                string compileName = isAction ? "CompileAction" : "CompileFunc";
                _ = methodName;
                return refs.MakeDelegateBinderReference(exprShim, compileName, CleanType(delegateType, refs), CleanTypes(genericArgs, refs), [lambda], useFirstGenericAsReturn: false);
            }

            TypeReference genericReturn = CleanType(delegateType, refs);
            return refs.MakeDelegateBinderReference(exprShim, "Compile", refs.GetSystemType("Delegate"), [genericReturn], [lambda], useFirstGenericAsReturn: true);
        }

        return mr.Parameters.Count == 0
            ? refs.MakeMethodReference(exprShim, "CompileUntyped", refs.GetSystemType("Delegate"), [lambda], null, isStatic: true)
            : refs.MakeMethodReference(exprShim, "CompileUntyped", refs.GetSystemType("Delegate"), [lambda, refs.Module.TypeSystem.Boolean], null, isStatic: true);
    }

    private static TypeReference[] CleanTypes(TypeReference[] types, ShimRefs refs)
    {
        var cleaned = new TypeReference[types.Length];
        for (int i = 0; i < types.Length; i++)
        {
            cleaned[i] = CleanType(types[i], refs);
        }

        return cleaned;
    }

    private static bool TryMapDelegateShape(TypeReference delegateType, out bool isAction, out string methodName, out TypeReference[] genericArgs)
    {
        isAction = false;
        methodName = string.Empty;
        genericArgs = [];
        if (delegateType is GenericInstanceType git)
        {
            string element = git.ElementType.FullName;
            if (element.StartsWith("System.Func`", StringComparison.Ordinal))
            {
                int arity = git.GenericArguments.Count;
                if (arity is < 1 or > 9)
                {
                    return false;
                }

                foreach (TypeReference arg in git.GenericArguments)
                {
                    if (arg is ByReferenceType or PointerType)
                    {
                        return false;
                    }
                }

                isAction = false;
                methodName = "BindFunc";
                genericArgs = git.GenericArguments.ToArray();
                return true;
            }

            if (element.StartsWith("System.Action`", StringComparison.Ordinal))
            {
                int arity = git.GenericArguments.Count;
                if (arity is < 1 or > 8)
                {
                    return false;
                }

                foreach (TypeReference arg in git.GenericArguments)
                {
                    if (arg is ByReferenceType or PointerType)
                    {
                        return false;
                    }
                }

                isAction = true;
                methodName = "BindAction";
                genericArgs = git.GenericArguments.ToArray();
                return true;
            }

            return false;
        }

        if (delegateType.FullName == "System.Action")
        {
            isAction = true;
            methodName = "BindAction";
            genericArgs = [];
            return true;
        }

        return false;
    }

    private static TypeReference CleanType(TypeReference type, ShimRefs refs)
    {
        return RewriteType(type, refs) ?? type;
    }

    private static TypeReference? RewriteMaybe(TypeReference? type, ShimRefs refs)
    {
        if (type is null)
        {
            return null;
        }

        TypeReference rewritten = RewriteType(type, refs);
        return ReferenceEquals(rewritten, type) ? null : rewritten;
    }

    private static MethodReference? RewriteMaybe(MethodReference mr, ShimRefs refs)
    {
        MethodReference rewritten = RewriteMethodReference(mr, refs);
        return ReferenceEquals(rewritten, mr) ? null : rewritten;
    }

    private static TypeReference RewriteType(TypeReference type, ShimRefs refs)
    {
        switch (type)
        {
            case GenericParameter:
                return type;
            case GenericInstanceType git:
            {
                TypeReference element = RewriteType(git.ElementType, refs);
                bool anyChanged = !ReferenceEquals(element, git.ElementType);
                var newArgs = new TypeReference[git.GenericArguments.Count];
                for (int i = 0; i < git.GenericArguments.Count; i++)
                {
                    newArgs[i] = RewriteType(git.GenericArguments[i], refs);
                    if (!ReferenceEquals(newArgs[i], git.GenericArguments[i]))
                    {
                        anyChanged = true;
                    }
                }

                if (!anyChanged)
                {
                    return git;
                }

                var replacement = new GenericInstanceType(element);
                foreach (TypeReference arg in newArgs)
                {
                    replacement.GenericArguments.Add(arg);
                }

                return replacement;
            }
            case ArrayType array:
            {
                TypeReference element = RewriteType(array.ElementType, refs);
                return ReferenceEquals(element, array.ElementType) ? array : new ArrayType(element);
            }
            case ByReferenceType byRef:
            {
                TypeReference element = RewriteType(byRef.ElementType, refs);
                return ReferenceEquals(element, byRef.ElementType) ? byRef : new ByReferenceType(element);
            }
            case PointerType pointer:
            {
                TypeReference element = RewriteType(pointer.ElementType, refs);
                return ReferenceEquals(element, pointer.ElementType) ? pointer : new PointerType(element);
            }
            case PinnedType pinned:
            {
                TypeReference element = RewriteType(pinned.ElementType, refs);
                return ReferenceEquals(element, pinned.ElementType) ? pinned : new PinnedType(element);
            }
            case RequiredModifierType required:
            {
                TypeReference element = RewriteType(required.ElementType, refs);
                TypeReference modifier = RewriteType(required.ModifierType, refs);
                return ReferenceEquals(element, required.ElementType) && ReferenceEquals(modifier, required.ModifierType)
                    ? required
                    : new RequiredModifierType(modifier, element);
            }
            case OptionalModifierType optional:
            {
                TypeReference element = RewriteType(optional.ElementType, refs);
                TypeReference modifier = RewriteType(optional.ModifierType, refs);
                return ReferenceEquals(element, optional.ElementType) && ReferenceEquals(modifier, optional.ModifierType)
                    ? optional
                    : new OptionalModifierType(modifier, element);
            }
            case TypeSpecification:
                return type;
            default:
                if (refs.SwapEmit && s_swappedTypes.TryGetValue(type.FullName, out string? shimName))
                {
                    return refs.Get(shimName);
                }

                return type;
        }
    }

    private static MethodReference RewriteMethodReference(MethodReference mr, ShimRefs refs)
    {
        if (mr is GenericInstanceMethod gim)
        {
            MethodReference element = RewriteMethodReference(gim.ElementMethod, refs);
            bool anyChanged = !ReferenceEquals(element, gim.ElementMethod);
            var newArgs = new TypeReference[gim.GenericArguments.Count];
            for (int i = 0; i < gim.GenericArguments.Count; i++)
            {
                newArgs[i] = RewriteType(gim.GenericArguments[i], refs);
                if (!ReferenceEquals(newArgs[i], gim.GenericArguments[i]))
                {
                    anyChanged = true;
                }
            }

            if (!anyChanged)
            {
                return gim;
            }

            var replacement = new GenericInstanceMethod(element);
            foreach (TypeReference arg in newArgs)
            {
                replacement.GenericArguments.Add(arg);
            }

            return replacement;
        }

        TypeReference declaring = RewriteType(mr.DeclaringType, refs);
        TypeReference returnType = RewriteType(mr.ReturnType, refs);
        bool changed = !ReferenceEquals(declaring, mr.DeclaringType) || !ReferenceEquals(returnType, mr.ReturnType);
        var parameters = new TypeReference[mr.Parameters.Count];
        for (int i = 0; i < mr.Parameters.Count; i++)
        {
            parameters[i] = RewriteType(mr.Parameters[i].ParameterType, refs);
            if (!ReferenceEquals(parameters[i], mr.Parameters[i].ParameterType))
            {
                changed = true;
            }
        }

        if (!changed)
        {
            return mr;
        }

        var rewritten = new MethodReference(mr.Name, returnType, declaring)
        {
            HasThis = mr.HasThis,
            ExplicitThis = mr.ExplicitThis,
            CallingConvention = mr.CallingConvention,
        };
        foreach (TypeReference parameter in parameters)
        {
            rewritten.Parameters.Add(new ParameterDefinition(parameter));
        }

        return rewritten;
    }

    private static FieldReference? RewriteFieldReference(FieldReference fr, ShimRefs refs)
    {
        TypeReference declaring = RewriteType(fr.DeclaringType, refs);
        TypeReference fieldType = RewriteType(fr.FieldType, refs);
        if (ReferenceEquals(declaring, fr.DeclaringType) && ReferenceEquals(fieldType, fr.FieldType))
        {
            return null;
        }

        return new FieldReference(fr.Name, fieldType, declaring);
    }

    private sealed class ShimRefs
    {
        private readonly Dictionary<string, TypeReference> _types = new(StringComparer.Ordinal);
        private readonly ModuleDefinition _module;

        internal ShimRefs(ModuleDefinition module)
        {
            Module = module;
            _module = module;
            AssemblyNameReference? existing = module.AssemblyReferences.FirstOrDefault(reference => reference.Name == ShimAssemblyName);
            if (existing is null)
            {
                existing = new AssemblyNameReference(ShimAssemblyName, new Version(0, 1, 0, 0));
                module.AssemblyReferences.Add(existing);
            }

            AssemblyScope = existing;
        }

        internal ModuleDefinition Module { get; }

        internal AssemblyNameReference AssemblyScope { get; }

        internal bool SwapEmit { get; init; }

        internal TypeReference Get(string simpleName)
        {
            if (!_types.TryGetValue(simpleName, out TypeReference? type))
            {
                type = new TypeReference(ShimNamespace, simpleName, _module, AssemblyScope)
                {
                    IsValueType = simpleName is "ShimLabel",
                };
                _types[simpleName] = type;
            }

            return type;
        }

        internal TypeReference GetExpressionType(string simpleName)
        {
            string key = "System.Linq.Expressions." + simpleName;
            if (!_types.TryGetValue(key, out TypeReference? type))
            {
                IMetadataScope scope = _module.AssemblyReferences.FirstOrDefault(reference => reference.Name == "System.Linq.Expressions")
                    ?? _module.TypeSystem.CoreLibrary;
                type = new TypeReference("System.Linq.Expressions", simpleName, _module, scope);
                _types[key] = type;
            }

            return type;
        }

        internal TypeReference GetSystemType(string simpleName)
        {
            string key = "System." + simpleName;
            if (!_types.TryGetValue(key, out TypeReference? type))
            {
                type = new TypeReference("System", simpleName, _module, _module.TypeSystem.CoreLibrary);
                _types[key] = type;
            }

            return type;
        }

        internal MethodReference MakeMethodReference(TypeReference declaringType, string name, TypeReference returnType, TypeReference[] parameters, TypeReference[]? genericArguments, bool isStatic)
        {
            var method = new MethodReference(name, returnType, declaringType)
            {
                HasThis = !isStatic,
                ExplicitThis = false,
                CallingConvention = MethodCallingConvention.Default,
            };
            foreach (TypeReference parameter in parameters)
            {
                method.Parameters.Add(new ParameterDefinition(parameter));
            }

            if (genericArguments is null || genericArguments.Length == 0)
            {
                return method;
            }

            throw new InvalidOperationException("Generic references must be built with MakeDelegateBinderReference so the element signature uses the method's own generic parameters.");
        }

        /// <summary>
        /// Builds a MethodSpec for a generic binder method. The MemberRef (element) signature must reference the
        /// method's own generic parameters (<c>!!0</c>...) in its return type, exactly like the target assembly's
        /// method definition; the GenericInstanceMethod carries the real type arguments at the call site.
        /// </summary>
        internal MethodReference MakeDelegateBinderReference(
            TypeReference declaringType,
            string name,
            TypeReference delegateTypeShape,
            TypeReference[] actualGenericArguments,
            TypeReference[] parameters,
            bool useFirstGenericAsReturn)
        {
            var method = new MethodReference(name, _module.TypeSystem.Object, declaringType)
            {
                HasThis = false,
                ExplicitThis = false,
                CallingConvention = MethodCallingConvention.Default,
            };
            foreach (TypeReference parameter in parameters)
            {
                method.Parameters.Add(new ParameterDefinition(parameter));
            }

            var placeholders = new TypeReference[actualGenericArguments.Length];
            for (int i = 0; i < actualGenericArguments.Length; i++)
            {
                var gp = new GenericParameter($"T{i}", method);
                method.GenericParameters.Add(gp);
                placeholders[i] = gp;
            }

            if (useFirstGenericAsReturn)
            {
                method.ReturnType = placeholders[0];
            }
            else if (delegateTypeShape is GenericInstanceType git)
            {
                var returnType = new GenericInstanceType(git.ElementType);
                foreach (TypeReference placeholder in placeholders)
                {
                    returnType.GenericArguments.Add(placeholder);
                }

                method.ReturnType = returnType;
            }
            else
            {
                method.ReturnType = delegateTypeShape;
            }

            if (actualGenericArguments.Length == 0)
            {
                return method;
            }

            var instance = new GenericInstanceMethod(method);
            foreach (TypeReference argument in actualGenericArguments)
            {
                instance.GenericArguments.Add(argument);
            }

            return instance;
        }
    }
}
