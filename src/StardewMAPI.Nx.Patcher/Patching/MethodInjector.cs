using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;
using CecilIlVerifier = StardewMAPI.Nx.CecilIl.IlVerifier;
using CecilIlTypeVerifier = StardewMAPI.Nx.CecilIl.IlTypeVerifier;

namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Validates supported Harmony prefix/postfix/finalizer parameter subsets and
/// rewrites target method bodies with Cecil IL injection.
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

        if (resolved.Info.PatchKind == PatchKind.Transpiler)
        {
            // A transpiler's parameters are bound by type in the offline host (IEnumerable<CodeInstruction>,
            // ILGenerator, MethodBase), never by Harmony argument names; its body rewrites the target IL
            // before prefix/postfix/finalizer injection. It therefore has no injection bindings.
            AddAccessibilityWarnings(resolved);
            plan = new PatchInjectionPlan
            {
                Resolved = resolved,
                PrefixReturnsBool = false,
                UsesResult = false,
                UsesState = false,
                UsesException = false,
                FinalizerReturnsException = false,
                FinalizerHasByRefException = false,
                Bindings = [],
            };
            return true;
        }

        var isVoid = IsVoid(targetMethod.ReturnType);
        var bindings = new List<ParameterBinding>();
        bool usesResult = false;
        bool usesState = false;
        bool usesException = false;
        bool usesArgs = false;
        bool usesRunOriginal = false;
        bool usesOriginalMethod = false;
        TypeReference? stateParameterType = null;
        TypeReference? stateElementType = null;
        bool stateIsByReference = false;
        bool returnsBool = resolved.Info.PatchKind == PatchKind.Prefix &&
                           patchMethod.ReturnType.FullName == "System.Boolean";
        bool isFinalizer = resolved.Info.PatchKind == PatchKind.Finalizer;
        bool passThrough = resolved.Info.PatchKind == PatchKind.Postfix && !IsVoid(patchMethod.ReturnType);

        if (passThrough)
        {
            if (isVoid)
            {
                unsupported = true;
                reason = $"pass-through postfix return type '{patchMethod.ReturnType.FullName}' cannot be used on void target method '{FormatMethod(targetMethod)}'";
                return false;
            }

            if (!TypeCompat.IsSameType(targetMethod.ReturnType, patchMethod.ReturnType))
            {
                unsupported = true;
                reason = $"pass-through postfix return type '{patchMethod.ReturnType.FullName}' does not match target method return type '{targetMethod.ReturnType.FullName}'";
                return false;
            }
        }

        // Harmony ignores the first parameter of a pass-through postfix: it receives the current result.
        int firstParameterIndex = passThrough ? 1 : 0;

        for (int parameterIndex = firstParameterIndex; parameterIndex < patchMethod.Parameters.Count; parameterIndex++)
        {
            var parameter = patchMethod.Parameters[parameterIndex];
            var parameterType = parameter.ParameterType;
            var name = parameter.Name ?? "";

            if (name == "__instance")
            {
                if (targetMethod.IsStatic)
                {
                    if (TypeCompat.IsValueType(parameterType))
                    {
                        unsupported = true;
                        reason = $"__instance of value type '{parameterType.FullName}' cannot be injected into static target method '{FormatMethod(targetMethod)}' (Harmony passes null)";
                        return false;
                    }

                    bindings.Add(new ParameterBinding
                    {
                        PatchParameter = parameter,
                        Kind = InjectionParameterKind.InstanceNull,
                    });
                    continue;
                }

                if (targetType.IsValueType)
                {
                    if (parameterType is ByReferenceType structByRef &&
                        TypeCompat.IsSameType(structByRef.ElementType, targetType))
                    {
                        bindings.Add(new ParameterBinding
                        {
                            PatchParameter = parameter,
                            Kind = InjectionParameterKind.Instance,
                        });
                        continue;
                    }

                    if (parameterType is not ByReferenceType && TypeCompat.IsSameType(parameterType, targetType))
                    {
                        bindings.Add(new ParameterBinding
                        {
                            PatchParameter = parameter,
                            Kind = InjectionParameterKind.InstanceStructByValue,
                        });
                        continue;
                    }

                    if (parameterType is not ByReferenceType && parameterType.FullName == "System.Object")
                    {
                        bindings.Add(new ParameterBinding
                        {
                            PatchParameter = parameter,
                            Kind = InjectionParameterKind.InstanceStructBoxed,
                        });
                        continue;
                    }

                    unsupported = true;
                    reason = $"patch parameter '__instance' of type '{parameterType.FullName}' is not compatible with value-type target '{targetType.FullName}' (use '{targetType.FullName}' by value, 'ref {targetType.FullName}' or object)";
                    return false;
                }

                if (parameterType is ByReferenceType byRef)
                {
                    // Managed pointers are invariant in IL: ldarga this pushes DeclaringType& only, which is
                    // valid solely when the patch expects exactly that type. A base/interface element type would
                    // emit Derived& where Base& is required (verifier-rejected / unsound writeback).
                    if (!TypeCompat.IsSameType(byRef.ElementType, targetType))
                    {
                        unsupported = true;
                        reason = $"patch parameter '__instance' of type '{parameterType.FullName}' is not compatible with target type '{targetType.FullName}' (ref __instance must match the target declaring type exactly)";
                        return false;
                    }

                    bindings.Add(new ParameterBinding
                    {
                        PatchParameter = parameter,
                        Kind = InjectionParameterKind.InstanceAddress,
                    });
                    continue;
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

            if (name == "__args")
            {
                if (parameterType.FullName != "System.Object[]")
                {
                    unsupported = true;
                    reason = $"patch parameter '__args' of type '{parameterType.FullName}' is not supported (expected System.Object[])";
                    return false;
                }

                usesArgs = true;
                bindings.Add(new ParameterBinding
                {
                    PatchParameter = parameter,
                    Kind = InjectionParameterKind.Args,
                });
                continue;
            }

            if (name == "__runOriginal")
            {
                if (parameterType.FullName != "System.Boolean" || parameterType is ByReferenceType)
                {
                    unsupported = true;
                    reason = $"patch parameter '__runOriginal' of type '{parameterType.FullName}' is not supported (expected System.Boolean by value)";
                    return false;
                }

                usesRunOriginal = true;
                bindings.Add(new ParameterBinding
                {
                    PatchParameter = parameter,
                    Kind = InjectionParameterKind.RunOriginal,
                });
                continue;
            }

            if (name == "__originalMethod")
            {
                if (parameterType.FullName is not ("System.Reflection.MethodBase" or "System.Reflection.MemberInfo" or "System.Object"))
                {
                    unsupported = true;
                    reason = $"patch parameter '__originalMethod' of type '{parameterType.FullName}' is not supported (expected System.Reflection.MethodBase)";
                    return false;
                }

                usesOriginalMethod = true;
                bindings.Add(new ParameterBinding
                {
                    PatchParameter = parameter,
                    Kind = InjectionParameterKind.OriginalMethod,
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

            if (name == "__state")
            {
                if (usesState)
                {
                    unsupported = true;
                    reason = "patch declares more than one '__state' parameter";
                    return false;
                }

                var (elementType, isByRef, stateError) = ValidateStateParameterType(parameterType);
                if (elementType is null)
                {
                    unsupported = true;
                    reason = stateError;
                    return false;
                }

                usesState = true;
                stateParameterType = parameterType;
                stateElementType = elementType;
                stateIsByReference = isByRef;
                bindings.Add(new ParameterBinding
                {
                    PatchParameter = parameter,
                    Kind = InjectionParameterKind.State,
                });
                continue;
            }

            if (name == "__exception")
            {
                if (!isFinalizer)
                {
                    unsupported = true;
                    reason = "__exception is only available to finalizer patches";
                    return false;
                }

                if (usesException)
                {
                    unsupported = true;
                    reason = "patch declares more than one '__exception' parameter";
                    return false;
                }

                if (!IsExceptionParameterCompatible(parameterType))
                {
                    unsupported = true;
                    reason = $"finalizer parameter '__exception' of type '{parameterType.FullName}' is not compatible with System.Exception (use Exception, object or ref Exception)";
                    return false;
                }

                usesException = true;
                bindings.Add(new ParameterBinding
                {
                    PatchParameter = parameter,
                    Kind = InjectionParameterKind.Exception,
                });
                continue;
            }

            if (name.StartsWith("___", StringComparison.Ordinal) && name.Length > 3)
            {
                var fieldName = name[3..];
                FieldDefinition? field;
                if (IsAllDigits(fieldName))
                {
                    if (!int.TryParse(fieldName, NumberStyles.None, CultureInfo.InvariantCulture, out int fieldIndex) ||
                        fieldIndex < 0 || fieldIndex >= targetType.Fields.Count)
                    {
                        unsupported = true;
                        reason = $"no field found at index {fieldName} in target type '{targetType.FullName}'";
                        return false;
                    }

                    field = targetType.Fields[fieldIndex];
                }
                else
                {
                    field = FindField(targetType, fieldName);
                }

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
                    reason = $"patch parameter '{name}' of type '{parameterType.FullName}' is not compatible with field '{field.Name}' of type '{field.FieldType.FullName}'";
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
                reason = $"unsupported Harmony argument '{name}' (supported: __instance, __result, __state, __args, __runOriginal, __originalMethod, __exception (finalizers), ___field/___N, __0.. positionals, original parameters by name)";
                return false;
            }

            int namedIndex = ResolveArgumentIndex(patchMethod, parameter, targetMethod);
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
            UsesState = usesState,
            UsesException = usesException,
            FinalizerReturnsException = isFinalizer && patchMethod.ReturnType.FullName == "System.Exception",
            FinalizerHasByRefException = usesException &&
                bindings.Any(b => b.Kind == InjectionParameterKind.Exception && b.PatchParameter.ParameterType is ByReferenceType),
            PassThroughResult = passThrough,
            UsesArgs = usesArgs,
            UsesRunOriginal = usesRunOriginal,
            UsesOriginalMethod = usesOriginalMethod,
            PrefixAffectsOriginal = resolved.Info.PatchKind == PatchKind.Prefix && ComputePrefixAffectsOriginal(patchMethod),
            StateParameterType = stateParameterType,
            StateElementType = stateElementType,
            StateIsByReference = stateIsByReference,
            Bindings = bindings,
        };
        return true;
    }

    /// <summary>
    /// Mirrors Harmony's <c>MethodPatcher.PrefixAffectsOriginal</c>: a bool-returning prefix, or one with
    /// an out/byref parameter or a non-value-type parameter (other than <c>__instance</c>,
    /// <c>__originalMethod</c> and <c>__state</c>), is guarded by <c>__runOriginal</c>.
    /// </summary>
    private static bool ComputePrefixAffectsOriginal(MethodDefinition patchMethod)
    {
        if (patchMethod.ReturnType.FullName == "System.Boolean")
        {
            return true;
        }

        foreach (var parameter in patchMethod.Parameters)
        {
            switch (parameter.Name)
            {
                case "__instance":
                case "__originalMethod":
                case "__state":
                    continue;
            }

            if (parameter.IsOut || parameter.ParameterType is ByReferenceType)
            {
                return true;
            }

            if (!TypeCompat.IsValueType(parameter.ParameterType))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Keys a <c>__state</c> slot by the declaring patch type identity (assembly + full name), matching Harmony's per-Type state.</summary>
    private static string StateKey(HarmonyPatchInfo info) => info.SourceAssembly + "\u001f" + info.SourceType;

    /// <summary>
    /// Resolves one <c>__state</c> local per patch declaring type (Harmony
    /// <c>MethodPatcher.cs:164-172</c>): the first state parameter of each patch class in
    /// prefixes→postfixes→finalizers order defines that class's state local type; other patches of the
    /// same class must agree. Different patch classes may declare unrelated state types.
    /// </summary>
    public static StateResolution ResolveState(
        IReadOnlyList<PatchInjectionPlan> prefixPlans,
        IReadOnlyList<PatchInjectionPlan> postfixPlans,
        IReadOnlyList<PatchInjectionPlan> finalizerPlans)
    {
        ArgumentNullException.ThrowIfNull(prefixPlans);
        ArgumentNullException.ThrowIfNull(postfixPlans);
        ArgumentNullException.ThrowIfNull(finalizerPlans);

        var stateTypes = new Dictionary<string, TypeReference>(StringComparer.Ordinal);
        var canonicalPlans = new Dictionary<string, PatchInjectionPlan>(StringComparer.Ordinal);
        var rejections = new List<StateRejection>();

        foreach (var plan in prefixPlans.Concat(postfixPlans).Concat(finalizerPlans))
        {
            if (!plan.UsesState)
            {
                continue;
            }

            string key = StateKey(plan.Resolved.Info);
            var elementType = plan.StateElementType!;
            if (!stateTypes.TryGetValue(key, out var canonicalType))
            {
                stateTypes[key] = elementType;
                canonicalPlans[key] = plan;
                continue;
            }

            if (!TypeCompat.IsSameType(elementType, canonicalType))
            {
                var canonicalPlan = canonicalPlans[key];
                var declared = plan.StateParameterType?.FullName ?? elementType.FullName;
                rejections.Add(new StateRejection(
                    plan,
                    $"__state type '{declared}' is not compatible with the __state type '{canonicalType.FullName}' of patch class '{key}' (declared by '{canonicalPlan.Resolved.Info.SourceType}::{canonicalPlan.Resolved.Info.SourceMethod}')"));
            }
        }

        return new StateResolution(stateTypes, rejections);
    }

    /// <summary>
    /// Applies prefix plans at method entry, postfix plans before every return
    /// instruction and optional finalizer plans as a try/catch wrapper. Returns the
    /// number of return points rewritten for postfixes.
    /// </summary>
    public static int Emit(
        MethodDefinition method,
        ModuleDefinition targetModule,
        IReadOnlyList<PatchInjectionPlan> prefixPlans,
        IReadOnlyList<PatchInjectionPlan> postfixPlans,
        IReadOnlyList<PatchInjectionPlan> finalizerPlans,
        StateResolution stateResolution,
        PatchForwarders forwarders)
    {
        int returnPoints = method.Body.HasExceptionHandlers
            ? EmitForExceptionHandlers(method, targetModule, prefixPlans, postfixPlans, finalizerPlans, stateResolution, forwarders)
            : finalizerPlans.Count > 0
                ? EmitWithFinalizers(method, targetModule, prefixPlans, postfixPlans, finalizerPlans, stateResolution, forwarders)
                : EmitWithoutFinalizers(method, targetModule, prefixPlans, postfixPlans, stateResolution, forwarders);
        // Injected instructions shift branch targets: a short branch that fitted before can overflow its
        // sbyte delta (Cecil then writes a wrapped offset and the reader yields a null operand -> invalid IL).
        WidenShortBranches(method);

        // Verify the injected body before it is marked Applied/written: an invalid injection (stack/branch/EH
        // or type error) must reject the target instead of failing later in Mono AOT or at runtime.
        IReadOnlyList<string> verificationErrors = CecilIlVerifier.Verify(method);
        IReadOnlyList<StardewMAPI.Nx.CecilIl.IlTypeIssue> typeIssues = CecilIlTypeVerifier.Verify(method);
        if (verificationErrors.Count > 0 || typeIssues.Count > 0)
        {
            string details = string.Join("; ", verificationErrors.Concat(typeIssues.Select(issue => issue.Message)).Take(4));
            throw new InvalidOperationException($"Injected IL for '{FormatMethod(method)}' failed verification: {details}");
        }

        return returnPoints;
    }

    private static void WidenShortBranches(MethodDefinition method)
    {
        foreach (Instruction instruction in method.Body.Instructions)
        {
            OpCode? wide = instruction.OpCode.Code switch
            {
                Code.Br_S => OpCodes.Br,
                Code.Brfalse_S => OpCodes.Brfalse,
                Code.Brtrue_S => OpCodes.Brtrue,
                Code.Beq_S => OpCodes.Beq,
                Code.Bge_S => OpCodes.Bge,
                Code.Bgt_S => OpCodes.Bgt,
                Code.Ble_S => OpCodes.Ble,
                Code.Blt_S => OpCodes.Blt,
                Code.Bne_Un_S => OpCodes.Bne_Un,
                Code.Bge_Un_S => OpCodes.Bge_Un,
                Code.Bgt_Un_S => OpCodes.Bgt_Un,
                Code.Ble_Un_S => OpCodes.Ble_Un,
                Code.Blt_Un_S => OpCodes.Blt_Un,
                Code.Leave_S => OpCodes.Leave,
                _ => null,
            };
            if (wide is { } opCode)
            {
                instruction.OpCode = opCode;
            }
        }
    }

    /// <summary>Per-target-method locals and types shared by all patch invocations in one emission.</summary>
    private sealed class EmitContext
    {
        public required MethodDefinition Method { get; init; }

        public required ModuleDefinition Module { get; init; }

        public required PatchForwarders Forwarders { get; init; }

        public VariableDefinition? ResultLocal { get; set; }

        /// <summary>Temporary locals for patch parameters whose `ref __result` element type is a base type of the target return type.</summary>
        public Dictionary<string, VariableDefinition> ResultTempLocals { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, VariableDefinition> StateLocals { get; } = new(StringComparer.Ordinal);

        public VariableDefinition? ArgsLocal { get; set; }

        public VariableDefinition? RunOriginalLocal { get; set; }

        public VariableDefinition? ExceptionLocal { get; set; }

        public MethodReference? GetMethodFromHandle { get; set; }

        public bool IsVoid => IsVoid(Method.ReturnType);
    }

    private static EmitContext CreateContext(
        MethodDefinition method,
        ModuleDefinition targetModule,
        IReadOnlyList<PatchInjectionPlan> allPlans,
        StateResolution stateResolution,
        bool needsResultLocal,
        bool needsException,
        IReadOnlyList<PatchInjectionPlan> prefixPlans,
        PatchForwarders forwarders)
    {
        var body = method.Body;
        var context = new EmitContext { Method = method, Module = targetModule, Forwarders = forwarders };
        bool isVoid = IsVoid(method.ReturnType);

        if (needsResultLocal && !isVoid)
        {
            context.ResultLocal = new VariableDefinition(targetModule.ImportReference(method.ReturnType));
            body.Variables.Add(context.ResultLocal);
        }

        foreach (var plan in allPlans)
        {
            foreach (var binding in plan.Bindings)
            {
                if (binding.Kind != InjectionParameterKind.Result ||
                    binding.PatchParameter.ParameterType is not ByReferenceType byRef ||
                    TypeCompat.IsSameType(byRef.ElementType, method.ReturnType) ||
                    TypeCompat.IsValueType(byRef.ElementType))
                {
                    continue;
                }

                string key = TypeCompat.Normalize(byRef.ElementType.FullName);
                if (!context.ResultTempLocals.ContainsKey(key))
                {
                    var local = new VariableDefinition(targetModule.ImportReference(byRef.ElementType));
                    body.Variables.Add(local);
                    context.ResultTempLocals[key] = local;
                }
            }
        }

        foreach (var plan in allPlans)
        {
            if (!plan.UsesState)
            {
                continue;
            }

            string key = StateKey(plan.Resolved.Info);
            if (context.StateLocals.ContainsKey(key) ||
                !stateResolution.StateTypesByClass.TryGetValue(key, out var stateType))
            {
                continue;
            }

            var local = new VariableDefinition(targetModule.ImportReference(stateType));
            body.Variables.Add(local);
            context.StateLocals[key] = local;
        }

        if (allPlans.Any(p => p.UsesArgs))
        {
            context.ArgsLocal = new VariableDefinition(new ArrayType(targetModule.TypeSystem.Object));
            body.Variables.Add(context.ArgsLocal);
        }

        if (prefixPlans.Any(p => p.PrefixReturnsBool || p.PrefixAffectsOriginal) ||
            allPlans.Any(p => p.UsesRunOriginal))
        {
            context.RunOriginalLocal = new VariableDefinition(targetModule.TypeSystem.Boolean);
            body.Variables.Add(context.RunOriginalLocal);
        }

        if (needsException)
        {
            var exceptionType = new TypeReference("System", "Exception", targetModule, targetModule.TypeSystem.CoreLibrary);
            context.ExceptionLocal = new VariableDefinition(exceptionType);
            body.Variables.Add(context.ExceptionLocal);
        }

        return context;
    }

    private static void InsertInitBlock(MethodBody body, EmitContext context)
    {
        var block = BuildInitBlock(context);
        if (block.Count == 0)
        {
            return;
        }

        if (body.Instructions.Count == 0)
        {
            foreach (var instruction in block)
            {
                body.Instructions.Add(instruction);
            }

            return;
        }

        InsertBefore(body, body.Instructions[0], block);
    }

    private static List<Instruction> BuildInitBlock(EmitContext context)
    {
        var block = new List<Instruction>();
        var module = context.Module;

        if (context.ResultLocal is not null)
        {
            EmitInitDefault(block, context.ResultLocal, module);
        }

        foreach (var local in context.StateLocals.Values)
        {
            EmitInitDefault(block, local, module);
        }

        if (context.RunOriginalLocal is not null)
        {
            block.Add(Instruction.Create(OpCodes.Ldc_I4_1));
            block.Add(Instruction.Create(OpCodes.Stloc, context.RunOriginalLocal));
        }

        if (context.ArgsLocal is not null)
        {
            EmitPrepareArgs(block, context);
        }

        return block;
    }

    private static void EmitInitDefault(ICollection<Instruction> block, VariableDefinition local, ModuleDefinition module)
    {
        var type = local.VariableType;
        if (TypeCompat.IsValueType(type))
        {
            block.Add(Instruction.Create(OpCodes.Ldloca, local));
            block.Add(Instruction.Create(OpCodes.Initobj, module.ImportReference(type)));
        }
        else
        {
            block.Add(Instruction.Create(OpCodes.Ldnull));
            block.Add(Instruction.Create(OpCodes.Stloc, local));
        }
    }

    private static void EmitPrepareArgs(ICollection<Instruction> block, EmitContext context)
    {
        var method = context.Method;
        var module = context.Module;

        foreach (var parameter in method.Parameters)
        {
            bool isOut = (parameter.Attributes & (ParameterAttributes.Out | ParameterAttributes.Retval)) != 0;
            if (!isOut)
            {
                continue;
            }

            if (parameter.ParameterType is ByReferenceType byRef)
            {
                block.Add(Instruction.Create(OpCodes.Ldarg, parameter));
                if (TypeCompat.IsValueType(byRef.ElementType))
                {
                    block.Add(Instruction.Create(OpCodes.Initobj, module.ImportReference(byRef.ElementType)));
                }
                else
                {
                    block.Add(Instruction.Create(OpCodes.Ldnull));
                    block.Add(Instruction.Create(OpCodes.Stind_Ref));
                }
            }
        }

        block.Add(Instruction.Create(OpCodes.Ldc_I4, method.Parameters.Count));
        block.Add(Instruction.Create(OpCodes.Newarr, module.TypeSystem.Object));
        for (int i = 0; i < method.Parameters.Count; i++)
        {
            var parameter = method.Parameters[i];
            var parameterType = parameter.ParameterType;
            block.Add(Instruction.Create(OpCodes.Dup));
            block.Add(Instruction.Create(OpCodes.Ldc_I4, i));
            block.Add(Instruction.Create(OpCodes.Ldarg, parameter));
            var valueType = parameterType;
            if (parameterType is ByReferenceType byRef)
            {
                valueType = byRef.ElementType;
                if (TypeCompat.IsValueType(valueType))
                {
                    block.Add(Instruction.Create(OpCodes.Ldobj, module.ImportReference(valueType)));
                }
                else
                {
                    block.Add(Instruction.Create(OpCodes.Ldind_Ref));
                }
            }

            if (TypeCompat.IsValueType(valueType))
            {
                block.Add(Instruction.Create(OpCodes.Box, module.ImportReference(valueType)));
            }

            block.Add(Instruction.Create(OpCodes.Stelem_Ref));
        }

        block.Add(Instruction.Create(OpCodes.Stloc, context.ArgsLocal!));
    }

    private static void EmitRestoreArgs(ICollection<Instruction> block, EmitContext context)
    {
        var method = context.Method;
        var module = context.Module;
        for (int i = 0; i < method.Parameters.Count; i++)
        {
            var parameter = method.Parameters[i];
            var parameterType = parameter.ParameterType;
            if (parameterType is ByReferenceType byRef)
            {
                var element = byRef.ElementType;
                block.Add(Instruction.Create(OpCodes.Ldarg, parameter));
                block.Add(Instruction.Create(OpCodes.Ldloc, context.ArgsLocal!));
                block.Add(Instruction.Create(OpCodes.Ldc_I4, i));
                block.Add(Instruction.Create(OpCodes.Ldelem_Ref));
                if (TypeCompat.IsValueType(element))
                {
                    block.Add(Instruction.Create(OpCodes.Unbox_Any, module.ImportReference(element)));
                    block.Add(Instruction.Create(OpCodes.Stobj, module.ImportReference(element)));
                }
                else
                {
                    block.Add(Instruction.Create(OpCodes.Castclass, module.ImportReference(element)));
                    block.Add(Instruction.Create(OpCodes.Stind_Ref));
                }
            }
            else
            {
                block.Add(Instruction.Create(OpCodes.Ldloc, context.ArgsLocal!));
                block.Add(Instruction.Create(OpCodes.Ldc_I4, i));
                block.Add(Instruction.Create(OpCodes.Ldelem_Ref));
                if (TypeCompat.IsValueType(parameterType))
                {
                    block.Add(Instruction.Create(OpCodes.Unbox_Any, module.ImportReference(parameterType)));
                }
                else
                {
                    block.Add(Instruction.Create(OpCodes.Castclass, module.ImportReference(parameterType)));
                }

                block.Add(Instruction.Create(OpCodes.Starg, parameter));
            }
        }
    }

    /// <summary>
    /// Rejects targets whose original <c>ret</c> sits inside a finally/fault handler (or a filter region)
    /// when the injection has to rewrite returns: leaving such a region with <c>leave</c> is invalid IL.
    /// </summary>
    public static bool ValidateTargetForInjection(MethodDefinition method, IReadOnlyList<PatchInjectionPlan> plans, out string reason)
    {
        reason = "";
        if (!method.HasBody || !method.Body.HasExceptionHandlers)
        {
            return true;
        }

        bool rewritesReturns = plans.Any(p => p.Resolved.Info.PatchKind is PatchKind.Postfix or PatchKind.Finalizer);
        if (!rewritesReturns)
        {
            return true;
        }

        MethodBody body = method.Body;
        var indexOf = new Dictionary<Instruction, int>(body.Instructions.Count);
        for (int i = 0; i < body.Instructions.Count; i++)
        {
            indexOf[body.Instructions[i]] = i;
        }

        foreach (Instruction ret in body.Instructions)
        {
            if (ret.OpCode.Code != Code.Ret || !indexOf.TryGetValue(ret, out int index))
            {
                continue;
            }

            foreach (ExceptionHandler handler in body.ExceptionHandlers)
            {
                bool inFinallyOrFault = handler.HandlerType is ExceptionHandlerType.Finally or ExceptionHandlerType.Fault &&
                    IsInRange(handler.HandlerStart, handler.HandlerEnd, index, indexOf);
                bool inFilter = handler.HandlerType == ExceptionHandlerType.Filter &&
                    IsInRange(handler.FilterStart, handler.HandlerStart, index, indexOf);
                if (inFinallyOrFault || inFilter)
                {
                    string kind = handler.HandlerType == ExceptionHandlerType.Filter ? "filter" : "finally/fault";
                    reason = $"target method '{FormatMethod(method)}' has a ret instruction inside a {kind} handler, which the offline patcher cannot rewrite";
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsInRange(Instruction? start, Instruction? end, int index, Dictionary<Instruction, int> indexOf)
    {
        if (start is null || !indexOf.TryGetValue(start, out int startIndex) || index < startIndex)
        {
            return false;
        }

        return end is null || !indexOf.TryGetValue(end, out int endIndex) || index < endIndex;
    }

    /// <summary>
    /// EH-aware emission for targets that already have exception handlers (9.9% of game methods, 37.5% of
    /// large ones): original <c>ret</c> instructions are rewritten in place (<c>stloc result; leave
    /// epilogue</c> without finalizers, <c>stloc result; postfixes; leave afterTry</c> with finalizers) and
    /// postfixes move to a single method-end epilogue outside all original regions (without finalizers) or
    /// stay inside one outer try/catch wrapping the whole body including its original handlers (with
    /// finalizers). Prefix blocks stay at method entry, which is before every original try start.
    /// In-place mutation keeps every EH boundary anchor and branch operand that referenced the old
    /// <c>ret</c> valid.
    /// </summary>
    private static int EmitForExceptionHandlers(
        MethodDefinition method,
        ModuleDefinition targetModule,
        IReadOnlyList<PatchInjectionPlan> prefixPlans,
        IReadOnlyList<PatchInjectionPlan> postfixPlans,
        IReadOnlyList<PatchInjectionPlan> finalizerPlans,
        StateResolution stateResolution,
        PatchForwarders forwarders)
    {
        MethodBody body = method.Body;
        body.InitLocals = true;

        bool isVoid = IsVoid(method.ReturnType);
        bool hasFinalizers = finalizerPlans.Count > 0;
        bool rewritesReturns = postfixPlans.Count > 0 || hasFinalizers;
        bool needsResultLocal = !isVoid && (prefixPlans.Count > 0 || postfixPlans.Count > 0 || hasFinalizers);
        var allPlans = prefixPlans.Concat(postfixPlans).Concat(finalizerPlans).ToList();
        var context = CreateContext(method, targetModule, allPlans, stateResolution, needsResultLocal, needsException: hasFinalizers, prefixPlans, forwarders);
        var exceptionType = new TypeReference("System", "Exception", targetModule, targetModule.TypeSystem.CoreLibrary);

        // The single join point after the original body: rets leave here; with finalizers it is the start
        // of the finalizer code (after the outer catch), otherwise the nop in front of the postfix epilogue.
        Instruction afterTry = Instruction.Create(OpCodes.Nop);

        // Original handlers that ran to the end of the method (null HandlerEnd) must stop where the original
        // body ends, before any appended epilogue/skip block/finalizer wrapper code. The anchor nop is appended
        // after the original instructions once prefixes are inserted; materializing it (instead of leaving the
        // ends null or pointing at afterTry) keeps EH boundaries as real instructions and prevents overlap with
        // the finalizer wrapper handler.
        Instruction originalEnd = Instruction.Create(OpCodes.Nop);
        foreach (ExceptionHandler handler in body.ExceptionHandlers)
        {
            handler.HandlerEnd ??= originalEnd;
            handler.TryEnd ??= originalEnd;
        }

        Instruction originalFirst = body.Instructions[0];

        // 1. Rewrite every original ret in place: mutate the ret object into the first instruction of its
        //    replacement and insert the rest right after it, so EH boundaries and branch operands that
        //    reference the old ret keep pointing at the same source position.
        int returnPoints = 0;
        if (rewritesReturns)
        {
            var replacements = new List<(Instruction Ret, List<Instruction> Block)>();
            foreach (Instruction ret in body.Instructions.Where(i => i.OpCode.Code == Code.Ret).ToList())
            {
                var block = new List<Instruction>();
                if (!isVoid)
                {
                    block.Add(Instruction.Create(OpCodes.Stloc, context.ResultLocal!));
                }

                returnPoints++;

                // With finalizers postfixes run at each ret inside the outer try (before the finalizer
                // wrapper sees the result); without finalizers they run once in the shared epilogue.
                if (hasFinalizers && postfixPlans.Count > 0)
                {
                    EmitPostfixCalls(block, postfixPlans, context);
                }

                block.Add(Instruction.Create(OpCodes.Leave, afterTry));
                replacements.Add((ret, block));
            }

            foreach ((Instruction ret, List<Instruction> block) in replacements)
            {
                int index = body.Instructions.IndexOf(ret);
                if (index < 0)
                {
                    throw new InvalidOperationException("Return instruction is not part of the method body.");
                }

                Instruction first = block[0];
                ret.OpCode = first.OpCode;
                ret.Operand = first.Operand;
                for (int k = 1; k < block.Count; k++)
                {
                    body.Instructions.Insert(index + k, block[k]);
                }
            }
        }

        // 2. Prefix blocks at method entry (before every original try start), in reverse so execution
        //    order matches the sorted plan order. A prefix whose PrefixAffectsOriginal is true is guarded
        //    by __runOriginal; bool prefixes store their return value there. After all prefixes the
        //    original body is skipped when __runOriginal is false (Harmony's MethodPatcher).
        for (int i = prefixPlans.Count - 1; i >= 0; i--)
        {
            InsertBefore(body, body.Instructions[0], BuildPrefixBlock(prefixPlans[i], context));
        }

        Instruction? skipBlockStart = null;
        List<Instruction>? skipBlock = null;
        bool guardNeeded = prefixPlans.Any(p => p.PrefixAffectsOriginal);
        if (guardNeeded)
        {
            if (hasFinalizers)
            {
                skipBlock = [];
                EmitPostfixCalls(skipBlock, postfixPlans, context);
                skipBlock.Add(Instruction.Create(OpCodes.Leave, afterTry));
                skipBlockStart = skipBlock[0];
            }
            else if (postfixPlans.Count > 0)
            {
                skipBlockStart = afterTry;
            }
            else
            {
                var returnBlock = new List<Instruction>();
                if (!isVoid)
                {
                    returnBlock.Add(Instruction.Create(OpCodes.Ldloc, context.ResultLocal!));
                }

                returnBlock.Add(Instruction.Create(OpCodes.Ret));
                skipBlock = returnBlock;
                skipBlockStart = returnBlock[0];
            }

            InsertBefore(
                body,
                originalFirst,
                [
                    Instruction.Create(OpCodes.Ldloc, context.RunOriginalLocal!),
                    Instruction.Create(OpCodes.Brfalse, skipBlockStart),
                ]);
        }

        // Materialize the end-of-original-body anchor after the original instructions (prefixes were inserted
        // at method entry, returns rewritten in place). Original null handler ends point here, outside the
        // appended epilogue/finalizer code.
        body.Instructions.Add(originalEnd);

        // 3. Epilogue / finalizer wrapper.
        bool lastCanFallThrough = body.Instructions.Count > 0 && CanFallThrough(body.Instructions[^1]);
        if (hasFinalizers)
        {
            Instruction handlerStart = Instruction.Create(OpCodes.Stloc, context.ExceptionLocal!);
            if (lastCanFallThrough)
            {
                body.Instructions.Add(Instruction.Create(OpCodes.Leave, afterTry));
            }

            if (skipBlock is not null)
            {
                foreach (var instruction in skipBlock)
                {
                    body.Instructions.Add(instruction);
                }
            }

            body.Instructions.Add(handlerStart);
            body.Instructions.Add(Instruction.Create(OpCodes.Leave, afterTry));
            body.Instructions.Add(afterTry);

            foreach (PatchInjectionPlan plan in finalizerPlans)
            {
                EmitPatchInvocation(body.Instructions, plan, context);

                if (plan.FinalizerReturnsException)
                {
                    body.Instructions.Add(Instruction.Create(OpCodes.Stloc, context.ExceptionLocal!));
                }
                // A void finalizer without ref __exception runs cleanup and leaves the original
                // exception in place (Harmony semantics); only returning null from an
                // Exception-returning finalizer or setting ref __exception = null/other swallows or
                // replaces it.
            }

            var returnLabel = isVoid
                ? Instruction.Create(OpCodes.Ret)
                : Instruction.Create(OpCodes.Ldloc, context.ResultLocal!);
            body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, context.ExceptionLocal!));
            body.Instructions.Add(Instruction.Create(OpCodes.Brfalse, returnLabel));
            body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, context.ExceptionLocal!));
            body.Instructions.Add(Instruction.Create(OpCodes.Throw));
            body.Instructions.Add(returnLabel);
            if (!isVoid)
            {
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            }

            InsertInitBlock(body, context);

            // Always start the outer try at a fresh nop: init/prefixes (when present) sit inside it and
            // original try anchors keep pointing at their original instructions.
            Instruction outerTryStart = Instruction.Create(OpCodes.Nop);
            body.Instructions.Insert(0, outerTryStart);

            body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                TryStart = outerTryStart,
                TryEnd = handlerStart,
                HandlerStart = handlerStart,
                HandlerEnd = afterTry,
                CatchType = exceptionType,
            });
        }
        else if (postfixPlans.Count > 0)
        {
            if (lastCanFallThrough)
            {
                body.Instructions.Add(Instruction.Create(OpCodes.Leave, afterTry));
            }

            body.Instructions.Add(afterTry);
            EmitPostfixCalls(body.Instructions, postfixPlans, context);
            if (!isVoid)
            {
                body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, context.ResultLocal!));
            }

            body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            InsertInitBlock(body, context);
        }
        else
        {
            InsertInitBlock(body, context);
            if (skipBlock is not null)
            {
                foreach (var instruction in skipBlock)
                {
                    body.Instructions.Add(instruction);
                }
            }
        }

        RedirectBranchesToFirstSafely(body, originalFirst, body.Instructions[0]);

        return returnPoints;
    }

    private static bool CanFallThrough(Instruction instruction) => instruction.OpCode.Code is not (
        Code.Ret or Code.Throw or Code.Rethrow or Code.Br or Code.Br_S or Code.Leave or Code.Leave_S or
        Code.Endfinally or Code.Endfilter or Code.Jmp);

    /// <summary>
    /// Redirects branch/switch operands that target the old first instruction to the new entry
    /// instruction, except branches that stay inside an original protected region (a <c>br</c> from inside
    /// a try to the try start must keep targeting the try start; only <c>leave</c> may leave a region).
    /// </summary>
    private static void RedirectBranchesToFirstSafely(MethodBody body, Instruction oldFirst, Instruction newFirst)
    {
        if (ReferenceEquals(oldFirst, newFirst))
        {
            return;
        }

        var indexOf = new Dictionary<Instruction, int>(body.Instructions.Count);
        for (int i = 0; i < body.Instructions.Count; i++)
        {
            indexOf[body.Instructions[i]] = i;
        }

        if (!indexOf.TryGetValue(oldFirst, out int firstOriginalIndex))
        {
            return;
        }

        bool IsProtected(Instruction instruction) =>
            indexOf.TryGetValue(instruction, out int index) &&
            body.ExceptionHandlers.Any(handler =>
                IsInRange(handler.TryStart, handler.TryEnd, index, indexOf) ||
                IsInRange(handler.HandlerStart, handler.HandlerEnd, index, indexOf) ||
                (handler.HandlerType == ExceptionHandlerType.Filter && IsInRange(handler.FilterStart, handler.HandlerStart, index, indexOf)));

        foreach (Instruction instruction in body.Instructions)
        {
            // Prefix/init blocks were inserted before the old first instruction and keep branching to the
            // original body; only branches in the original code are redirected.
            if (!indexOf.TryGetValue(instruction, out int instructionIndex) || instructionIndex < firstOriginalIndex)
            {
                continue;
            }

            bool isLeave = instruction.OpCode.Code is Code.Leave or Code.Leave_S;
            if (instruction.Operand is Instruction target && ReferenceEquals(target, oldFirst))
            {
                if (isLeave || !IsProtected(instruction))
                {
                    instruction.Operand = newFirst;
                }
            }
            else if (instruction.Operand is Instruction[] targets)
            {
                for (int i = 0; i < targets.Length; i++)
                {
                    if (ReferenceEquals(targets[i], oldFirst) && (isLeave || !IsProtected(instruction)))
                    {
                        targets[i] = newFirst;
                    }
                }
            }
        }
    }

    private static int EmitWithoutFinalizers(
        MethodDefinition method,
        ModuleDefinition targetModule,
        IReadOnlyList<PatchInjectionPlan> prefixPlans,
        IReadOnlyList<PatchInjectionPlan> postfixPlans,
        StateResolution stateResolution,
        PatchForwarders forwarders)
    {
        var body = method.Body;
        body.InitLocals = true;

        bool isVoid = IsVoid(method.ReturnType);
        bool needsResultLocal = !isVoid && (prefixPlans.Count > 0 || postfixPlans.Count > 0);
        var allPlans = prefixPlans.Concat(postfixPlans).ToList();
        var context = CreateContext(method, targetModule, allPlans, stateResolution, needsResultLocal, needsException: false, prefixPlans, forwarders);

        Instruction originalStart = body.Instructions[0];

        // Prefix blocks are prepended in reverse order so that the final execution
        // order matches the sorted plan order.
        for (int i = prefixPlans.Count - 1; i >= 0; i--)
        {
            InsertBefore(body, body.Instructions[0], BuildPrefixBlock(prefixPlans[i], context));
        }

        bool guardNeeded = prefixPlans.Any(p => p.PrefixAffectsOriginal);
        List<Instruction>? skipBlock = null;
        if (guardNeeded)
        {
            skipBlock = [];
            EmitPostfixCalls(skipBlock, postfixPlans, context);
            if (!isVoid)
            {
                skipBlock.Add(Instruction.Create(OpCodes.Ldloc, context.ResultLocal!));
            }

            skipBlock.Add(Instruction.Create(OpCodes.Ret));
            InsertBefore(
                body,
                originalStart,
                [
                    Instruction.Create(OpCodes.Ldloc, context.RunOriginalLocal!),
                    Instruction.Create(OpCodes.Brfalse, skipBlock[0]),
                ]);
        }

        int returnPoints = 0;
        if (postfixPlans.Count > 0)
        {
            var returnInstructions = body.Instructions.Where(i => i.OpCode.Code == Code.Ret).ToList();
            foreach (var ret in returnInstructions)
            {
                returnPoints++;
                var block = BuildPostfixBlock(postfixPlans, context, leaveTarget: null);
                var first = block[0];
                RedirectBranchTargets(body, ret, first);
                InsertBefore(body, ret, block);
            }
        }

        if (skipBlock is not null)
        {
            foreach (var instruction in skipBlock)
            {
                body.Instructions.Add(instruction);
            }
        }

        InsertInitBlock(body, context);
        return returnPoints;
    }

    /// <summary>
    /// Finalizer emission: wraps init, prefixes, the original body and postfixes in a
    /// try/catch, then runs finalizers with the caught exception (or null on the
    /// normal path). A finalizer returning <c>Exception</c> replaces the exception
    /// (null swallows); a <c>void</c> finalizer swallows; <c>ref Exception __exception</c>
    /// updates the exception directly. Swallowing returns the default/current result.
    /// </summary>
    private static int EmitWithFinalizers(
        MethodDefinition method,
        ModuleDefinition targetModule,
        IReadOnlyList<PatchInjectionPlan> prefixPlans,
        IReadOnlyList<PatchInjectionPlan> postfixPlans,
        IReadOnlyList<PatchInjectionPlan> finalizerPlans,
        StateResolution stateResolution,
        PatchForwarders forwarders)
    {
        var body = method.Body;
        body.InitLocals = true;

        bool isVoid = IsVoid(method.ReturnType);
        var allPlans = prefixPlans.Concat(postfixPlans).Concat(finalizerPlans).ToList();
        var context = CreateContext(method, targetModule, allPlans, stateResolution, needsResultLocal: !isVoid, needsException: true, prefixPlans, forwarders);
        var afterTry = Instruction.Create(OpCodes.Nop);

        // Rewrite every original ret: run postfixes (if any) with the result local,
        // then leave the protected try region instead of returning directly.
        var returnInstructions = body.Instructions.Where(i => i.OpCode.Code == Code.Ret).ToList();
        int returnPoints = 0;
        foreach (var ret in returnInstructions)
        {
            if (postfixPlans.Count > 0)
            {
                returnPoints++;
                var block = BuildPostfixBlock(postfixPlans, context, leaveTarget: afterTry);
                var first = block[0];
                RedirectBranchTargets(body, ret, first);
                InsertBefore(body, ret, block);
            }
            else if (!isVoid)
            {
                // leave empties the evaluation stack, so capture the original return value in the result local.
                var store = Instruction.Create(OpCodes.Stloc, context.ResultLocal!);
                RedirectBranchTargets(body, ret, store);
                InsertBefore(body, ret, [store]);
            }

            ret.OpCode = OpCodes.Leave;
            ret.Operand = afterTry;
        }

        Instruction bodyEntry = body.Instructions[0];

        // Prefix blocks are prepended in reverse order (same execution order as the
        // non-finalizer path).
        for (int i = prefixPlans.Count - 1; i >= 0; i--)
        {
            InsertBefore(body, body.Instructions[0], BuildPrefixBlock(prefixPlans[i], context));
        }

        bool guardNeeded = prefixPlans.Any(p => p.PrefixAffectsOriginal);
        List<Instruction>? skipBlock = null;
        if (guardNeeded)
        {
            skipBlock = [];
            EmitPostfixCalls(skipBlock, postfixPlans, context);
            skipBlock.Add(Instruction.Create(OpCodes.Leave, afterTry));
            InsertBefore(
                body,
                bodyEntry,
                [
                    Instruction.Create(OpCodes.Ldloc, context.RunOriginalLocal!),
                    Instruction.Create(OpCodes.Brfalse, skipBlock[0]),
                ]);
        }

        // Init block (result/state defaults, __args array, __runOriginal) runs before all prefixes.
        InsertInitBlock(body, context);

        if (skipBlock is not null)
        {
            foreach (var instruction in skipBlock)
            {
                body.Instructions.Add(instruction);
            }
        }

        // Catch handler for exceptions thrown by prefixes, the original body or postfixes.
        var handlerStart = Instruction.Create(OpCodes.Stloc, context.ExceptionLocal!);
        body.Instructions.Add(handlerStart);
        body.Instructions.Add(Instruction.Create(OpCodes.Leave, afterTry));
        body.Instructions.Add(afterTry);

        // Finalizers run on both the normal path (exceptionLocal == null) and the
        // exception path (exceptionLocal == caught exception), chained in sorted order.
        foreach (var plan in finalizerPlans)
        {
            EmitPatchInvocation(body.Instructions, plan, context);

            if (plan.FinalizerReturnsException)
            {
                body.Instructions.Add(Instruction.Create(OpCodes.Stloc, context.ExceptionLocal!));
            }
            // Void finalizer without ref __exception: runs cleanup and leaves the original exception in
            // place (Harmony semantics on every target shape, matching EmitForExceptionHandlers); only
            // returning null from an Exception-returning finalizer or setting ref __exception = null/other
            // swallows or replaces it.
        }

        var returnLabel = isVoid
            ? Instruction.Create(OpCodes.Ret)
            : Instruction.Create(OpCodes.Ldloc, context.ResultLocal!);
        body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, context.ExceptionLocal!));
        body.Instructions.Add(Instruction.Create(OpCodes.Brfalse, returnLabel));
        body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, context.ExceptionLocal!));
        body.Instructions.Add(Instruction.Create(OpCodes.Throw));
        body.Instructions.Add(returnLabel);
        if (!isVoid)
        {
            body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        }

        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
        {
            TryStart = body.Instructions[0],
            TryEnd = handlerStart,
            HandlerStart = handlerStart,
            HandlerEnd = afterTry,
            CatchType = context.ExceptionLocal!.VariableType,
        });

        return returnPoints;
    }

    private static List<Instruction> BuildPrefixBlock(PatchInjectionPlan plan, EmitContext context)
    {
        var block = new List<Instruction>();
        Instruction? skipLabel = null;
        if (plan.PrefixAffectsOriginal)
        {
            skipLabel = Instruction.Create(OpCodes.Nop);
            block.Add(Instruction.Create(OpCodes.Ldloc, context.RunOriginalLocal!));
            block.Add(Instruction.Create(OpCodes.Brfalse, skipLabel));
        }

        EmitPatchInvocation(block, plan, context);

        if (plan.PrefixReturnsBool)
        {
            block.Add(Instruction.Create(OpCodes.Stloc, context.RunOriginalLocal!));
        }

        if (skipLabel is not null)
        {
            block.Add(skipLabel);
        }

        return block;
    }

    private static List<Instruction> BuildPostfixBlock(
        IReadOnlyList<PatchInjectionPlan> postfixPlans,
        EmitContext context,
        Instruction? leaveTarget)
    {
        var block = new List<Instruction>();
        bool isVoid = IsVoid(context.Method.ReturnType);
        if (!isVoid)
        {
            block.Add(Instruction.Create(OpCodes.Stloc, context.ResultLocal!));
        }

        EmitPostfixCalls(block, postfixPlans, context);

        if (leaveTarget is not null)
        {
            block.Add(Instruction.Create(OpCodes.Leave, leaveTarget));
        }
        else if (!isVoid)
        {
            block.Add(Instruction.Create(OpCodes.Ldloc, context.ResultLocal!));
        }

        return block;
    }

    private static void EmitPostfixCalls(
        ICollection<Instruction> block,
        IReadOnlyList<PatchInjectionPlan> postfixPlans,
        EmitContext context)
    {
        foreach (PatchInjectionPlan plan in postfixPlans)
        {
            if (plan.PassThroughResult)
            {
                if (context.ResultLocal is null)
                {
                    throw new InvalidOperationException("Result local was not allocated for a pass-through postfix.");
                }

                block.Add(Instruction.Create(OpCodes.Ldloc, context.ResultLocal));
                EmitPatchInvocation(block, plan, context);
                block.Add(Instruction.Create(OpCodes.Stloc, context.ResultLocal));
            }
            else
            {
                EmitPatchInvocation(block, plan, context);
            }
        }
    }

    private static void EmitPatchInvocation(
        ICollection<Instruction> block,
        PatchInjectionPlan plan,
        EmitContext context)
    {
        foreach (ParameterBinding binding in plan.Bindings)
        {
            EmitLoad(block, binding, plan, context);
        }

        MethodReference patchReference = context.Forwarders.GetCallTarget(context.Module, plan.Resolved.ScannedPatch);
        block.Add(Instruction.Create(OpCodes.Call, patchReference));

        // Write back `ref Base __result` parameters through a temporary local of the base/interface type.
        foreach (ParameterBinding binding in plan.Bindings)
        {
            if (binding.Kind != InjectionParameterKind.Result ||
                binding.PatchParameter.ParameterType is not ByReferenceType byRef ||
                TypeCompat.IsSameType(byRef.ElementType, context.Method.ReturnType) ||
                context.ResultLocal is null)
            {
                continue;
            }

            string key = TypeCompat.Normalize(byRef.ElementType.FullName);
            if (!context.ResultTempLocals.TryGetValue(key, out var temp))
            {
                continue;
            }

            block.Add(Instruction.Create(OpCodes.Ldloc, temp));
            block.Add(Instruction.Create(OpCodes.Castclass, context.Module.ImportReference(context.Method.ReturnType)));
            block.Add(Instruction.Create(OpCodes.Stloc, context.ResultLocal));
        }

        if (plan.UsesArgs)
        {
            EmitRestoreArgs(block, context);
        }
    }

    private static void EmitLoad(
        ICollection<Instruction> block,
        ParameterBinding binding,
        PatchInjectionPlan plan,
        EmitContext context)
    {
        var targetMethod = context.Method;
        var targetModule = context.Module;
        switch (binding.Kind)
        {
            case InjectionParameterKind.Instance:
                block.Add(Instruction.Create(OpCodes.Ldarg_0));
                break;

            case InjectionParameterKind.InstanceAddress:
                block.Add(Instruction.Create(OpCodes.Ldarga, targetMethod.Body.ThisParameter));
                break;

            case InjectionParameterKind.InstanceNull:
                block.Add(Instruction.Create(OpCodes.Ldnull));
                break;

            case InjectionParameterKind.InstanceStructByValue:
                block.Add(Instruction.Create(OpCodes.Ldarg_0));
                block.Add(Instruction.Create(OpCodes.Ldobj, targetModule.ImportReference(targetMethod.DeclaringType)));
                break;

            case InjectionParameterKind.InstanceStructBoxed:
                block.Add(Instruction.Create(OpCodes.Ldarg_0));
                block.Add(Instruction.Create(OpCodes.Ldobj, targetModule.ImportReference(targetMethod.DeclaringType)));
                block.Add(Instruction.Create(OpCodes.Box, targetModule.ImportReference(targetMethod.DeclaringType)));
                break;

            case InjectionParameterKind.Result:
                if (context.ResultLocal is null)
                {
                    throw new InvalidOperationException("Result local was not allocated for __result injection.");
                }

                if (binding.PatchParameter.ParameterType is ByReferenceType resultByRef &&
                    !TypeCompat.IsSameType(resultByRef.ElementType, targetMethod.ReturnType))
                {
                    string resultKey = TypeCompat.Normalize(resultByRef.ElementType.FullName);
                    if (!context.ResultTempLocals.TryGetValue(resultKey, out var resultTemp))
                    {
                        throw new InvalidOperationException("Result temporary local was not allocated for widened __result injection.");
                    }

                    block.Add(Instruction.Create(OpCodes.Ldloc, context.ResultLocal));
                    block.Add(Instruction.Create(OpCodes.Castclass, targetModule.ImportReference(resultByRef.ElementType)));
                    block.Add(Instruction.Create(OpCodes.Stloc, resultTemp));
                    block.Add(Instruction.Create(OpCodes.Ldloca, resultTemp));
                    break;
                }

                block.Add(binding.PatchParameter.ParameterType is ByReferenceType
                    ? Instruction.Create(OpCodes.Ldloca, context.ResultLocal)
                    : Instruction.Create(OpCodes.Ldloc, context.ResultLocal));
                break;

            case InjectionParameterKind.State:
                if (!context.StateLocals.TryGetValue(StateKey(plan.Resolved.Info), out var stateLocal))
                {
                    throw new InvalidOperationException("State local was not allocated for __state injection.");
                }

                block.Add(binding.PatchParameter.ParameterType is ByReferenceType
                    ? Instruction.Create(OpCodes.Ldloca, stateLocal)
                    : Instruction.Create(OpCodes.Ldloc, stateLocal));
                break;

            case InjectionParameterKind.Exception:
                if (context.ExceptionLocal is null)
                {
                    throw new InvalidOperationException("Exception local was not allocated for __exception injection.");
                }

                block.Add(binding.PatchParameter.ParameterType is ByReferenceType
                    ? Instruction.Create(OpCodes.Ldloca, context.ExceptionLocal)
                    : Instruction.Create(OpCodes.Ldloc, context.ExceptionLocal));
                break;

            case InjectionParameterKind.Args:
                block.Add(Instruction.Create(OpCodes.Ldloc, context.ArgsLocal!));
                break;

            case InjectionParameterKind.RunOriginal:
                block.Add(Instruction.Create(OpCodes.Ldloc, context.RunOriginalLocal!));
                break;

            case InjectionParameterKind.OriginalMethod:
                block.Add(Instruction.Create(OpCodes.Ldtoken, targetModule.ImportReference(targetMethod)));
                context.GetMethodFromHandle ??= CreateGetMethodFromHandleReference(targetModule);
                block.Add(Instruction.Create(OpCodes.Call, context.GetMethodFromHandle));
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

                var targetParameter = targetMethod.Parameters[binding.ArgumentIndex];
                if (binding.PatchParameter.ParameterType is ByReferenceType &&
                    targetParameter.ParameterType is not ByReferenceType)
                {
                    // ref/out patch parameter bound to a by-value target argument: pass the address of the argument slot.
                    block.Add(Instruction.Create(OpCodes.Ldarga, targetParameter));
                }
                else if (binding.PatchParameter.ParameterType is not ByReferenceType &&
                         targetParameter.ParameterType is ByReferenceType targetByRefArgument)
                {
                    // By-value patch parameter bound to a ref/out target parameter: load the dereferenced value.
                    block.Add(Instruction.Create(OpCodes.Ldarg, targetParameter));
                    block.Add(Instruction.Create(OpCodes.Ldobj, targetModule.ImportReference(targetByRefArgument.ElementType)));
                }
                else
                {
                    block.Add(Instruction.Create(OpCodes.Ldarg, targetParameter));
                }

                break;

            default:
                throw new InvalidOperationException($"Unknown injection binding kind '{binding.Kind}'.");
        }
    }

    private static MethodReference CreateGetMethodFromHandleReference(ModuleDefinition module)
    {
        var coreLibrary = module.TypeSystem.CoreLibrary;
        var methodBase = new TypeReference("System.Reflection", "MethodBase", module, coreLibrary);
        var handle = new TypeReference("System", "RuntimeMethodHandle", module, coreLibrary) { IsValueType = true };
        var reference = new MethodReference("GetMethodFromHandle", methodBase, methodBase)
        {
            HasThis = false,
            ExplicitThis = false,
        };
        reference.Parameters.Add(new ParameterDefinition(handle));
        return reference;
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

    /// <summary>
    /// Resolves a non-special patch parameter to a target parameter index, following Harmony's
    /// <c>PatchArgumentExtensions.GetArgumentIndex</c>: a <c>[HarmonyArgument]</c> on the parameter
    /// first, then a <c>[HarmonyArgument(..., newName)]</c> on the patch method, then on the patch type,
    /// then the parameter name itself.
    /// </summary>
    private static int ResolveArgumentIndex(MethodDefinition patchMethod, ParameterDefinition parameter, MethodDefinition targetMethod)
    {
        foreach (var attribute in parameter.CustomAttributes)
        {
            if (attribute.AttributeType.FullName == HarmonyArgumentAttributeName &&
                TryReadHarmonyArgument(attribute, out var originalName, out var index))
            {
                if (originalName is not null)
                {
                    int byName = FindParameterByName(targetMethod, originalName);
                    if (byName >= 0)
                    {
                        return byName;
                    }
                }

                if (index >= 0)
                {
                    return index < targetMethod.Parameters.Count ? index : -1;
                }
            }
        }

        var parameterName = parameter.Name ?? "";
        foreach (var attribute in patchMethod.CustomAttributes)
        {
            if (attribute.AttributeType.FullName == HarmonyArgumentAttributeName &&
                TryReadHarmonyArgument(attribute, out var originalName, out var index, out var newName) &&
                string.Equals(newName, parameterName, StringComparison.Ordinal))
            {
                return ResolveHarmonyArgumentTarget(targetMethod, originalName, index);
            }
        }

        var declaringType = patchMethod.DeclaringType;
        if (declaringType is not null)
        {
            foreach (var attribute in declaringType.CustomAttributes)
            {
                if (attribute.AttributeType.FullName == HarmonyArgumentAttributeName &&
                    TryReadHarmonyArgument(attribute, out var originalName, out var index, out var newName) &&
                    string.Equals(newName, parameterName, StringComparison.Ordinal))
                {
                    return ResolveHarmonyArgumentTarget(targetMethod, originalName, index);
                }
            }
        }

        return FindParameterByName(targetMethod, parameterName);
    }

    private const string HarmonyArgumentAttributeName = "HarmonyLib.HarmonyArgument";

    private static int ResolveHarmonyArgumentTarget(MethodDefinition targetMethod, string? originalName, int index)
    {
        if (!string.IsNullOrEmpty(originalName))
        {
            int byName = FindParameterByName(targetMethod, originalName);
            if (byName >= 0)
            {
                return byName;
            }
        }

        return index >= 0 && index < targetMethod.Parameters.Count ? index : -1;
    }

    private static bool TryReadHarmonyArgument(
        CustomAttribute attribute,
        out string? originalName,
        out int index) => TryReadHarmonyArgument(attribute, out originalName, out index, out _);

    private static bool TryReadHarmonyArgument(
        CustomAttribute attribute,
        out string? originalName,
        out int index,
        out string? newName)
    {
        originalName = null;
        newName = null;
        index = -1;
        var constructor = attribute.Constructor;
        var args = attribute.ConstructorArguments;
        if (constructor is null || args.Count == 0)
        {
            return false;
        }

        var parameterTypes = constructor.Parameters.Select(p => p.ParameterType.FullName).ToList();
        if (parameterTypes[0] == "System.String")
        {
            originalName = args[0].Value as string;
        }
        else if (TryGetInt(args[0].Value, out int parsedIndex))
        {
            index = parsedIndex;
        }
        else
        {
            return false;
        }

        if (args.Count > 1 && parameterTypes.Count > 1 && parameterTypes[1] == "System.String")
        {
            newName = args[1].Value as string;
        }

        return true;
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

        if (!IsAllDigits(name.AsSpan(2)))
        {
            return false;
        }

        return int.TryParse(name.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }

    private static bool IsAllDigits(string text) => IsAllDigits(text.AsSpan());

    private static bool IsAllDigits(ReadOnlySpan<char> text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        foreach (char c in text)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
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

    private static (TypeReference? ElementType, bool IsByReference, string Reason) ValidateStateParameterType(TypeReference parameterType)
    {
        bool isByRef = parameterType is ByReferenceType;
        var elementType = parameterType is ByReferenceType byRef ? byRef.ElementType : parameterType;
        if (elementType is ByReferenceType or PointerType or FunctionPointerType or GenericParameter ||
            elementType.FullName == "System.Void")
        {
            return (null, isByRef, $"__state type '{parameterType.FullName}' is not supported (must be a concrete non-pointer, non-generic, non-void type)");
        }

        return (elementType, isByRef, "");
    }

    private static bool IsExceptionParameterCompatible(TypeReference parameterType) => parameterType switch
    {
        ByReferenceType byRef => byRef.ElementType.FullName == "System.Exception",
        _ => parameterType.FullName is "System.Exception" or "System.Object",
    };

    private static void AddAccessibilityWarnings(ResolvedPatch resolved)
    {
        var patchMethod = resolved.ScannedPatch.Method;
        var patchType = patchMethod.DeclaringType;
        if (!patchMethod.IsPublic || !IsEffectivelyPublic(patchType))
        {
            resolved.Entry.Warnings.Add(
                $"patch method '{patchType.FullName}::{patchMethod.Name}' is not public; injected calls target a generated public forwarder in the mod assembly (original visibility kept for mod reflection)");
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
