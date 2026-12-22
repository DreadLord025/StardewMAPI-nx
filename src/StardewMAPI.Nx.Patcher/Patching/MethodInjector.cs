using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;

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
        TypeReference? stateParameterType = null;
        TypeReference? stateElementType = null;
        bool stateIsByReference = false;
        bool returnsBool = resolved.Info.PatchKind == PatchKind.Prefix &&
                           patchMethod.ReturnType.FullName == "System.Boolean";
        bool isFinalizer = resolved.Info.PatchKind == PatchKind.Finalizer;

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
                reason = $"unsupported Harmony argument '{name}' (supported: __instance, __result, __state, __exception (finalizers), ___field, __0.. positionals, original parameters by name)";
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
            UsesState = usesState,
            UsesException = usesException,
            FinalizerReturnsException = isFinalizer && patchMethod.ReturnType.FullName == "System.Exception",
            FinalizerHasByRefException = usesException &&
                bindings.Any(b => b.Kind == InjectionParameterKind.Exception && b.PatchParameter.ParameterType is ByReferenceType),
            StateParameterType = stateParameterType,
            StateElementType = stateElementType,
            StateIsByReference = stateIsByReference,
            Bindings = bindings,
        };
        return true;
    }

    /// <summary>
    /// Resolves the single <c>__state</c> local type for a target method's sorted
    /// patch plans and reports plans whose <c>__state</c> type is incompatible.
    /// The first prefix declaring <c>__state</c> defines the type (Harmony shares one
    /// state value per target; the last prefix that runs wins), falling back to the
    /// first postfix/finalizer declaring it when there is no state-writing prefix.
    /// </summary>
    public static StateResolution ResolveState(IReadOnlyList<PatchInjectionPlan> sortedPlans)
    {
        ArgumentNullException.ThrowIfNull(sortedPlans);
        var statePlans = sortedPlans.Where(p => p.UsesState).ToList();
        if (statePlans.Count == 0)
        {
            return StateResolution.None;
        }

        var canonicalPlan = statePlans.FirstOrDefault(p => p.Resolved.Info.PatchKind == PatchKind.Prefix) ?? statePlans[0];
        var canonicalType = canonicalPlan.StateElementType!;
        var rejections = new List<StateRejection>();

        foreach (var plan in statePlans)
        {
            if (ReferenceEquals(plan, canonicalPlan))
            {
                continue;
            }

            var elementType = plan.StateElementType!;
            bool compatible = plan.StateIsByReference
                ? TypeCompat.IsSameType(elementType, canonicalType)
                : TypeCompat.IsAssignable(canonicalType, elementType);

            if (!compatible)
            {
                var declared = plan.StateParameterType?.FullName ?? elementType.FullName;
                rejections.Add(new StateRejection(
                    plan,
                    $"__state type '{declared}' is not compatible with the target method's __state type '{canonicalType.FullName}' (declared by '{canonicalPlan.Resolved.Info.SourceType}::{canonicalPlan.Resolved.Info.SourceMethod}')"));
            }
        }

        return new StateResolution(canonicalType, rejections);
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
        TypeReference? stateType)
    {
        if (method.Body.HasExceptionHandlers)
        {
            return EmitForExceptionHandlers(method, targetModule, prefixPlans, postfixPlans, finalizerPlans, stateType);
        }

        return finalizerPlans.Count > 0
            ? EmitWithFinalizers(method, targetModule, prefixPlans, postfixPlans, finalizerPlans, stateType)
            : EmitWithoutFinalizers(method, targetModule, prefixPlans, postfixPlans, stateType);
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
        TypeReference? stateType)
    {
        MethodBody body = method.Body;
        body.InitLocals = true;

        bool isVoid = IsVoid(method.ReturnType);
        bool hasFinalizers = finalizerPlans.Count > 0;
        bool rewritesReturns = postfixPlans.Count > 0 || hasFinalizers;
        bool needsResultLocal = !isVoid && (prefixPlans.Any(p => p.PrefixReturnsBool || p.UsesResult) || postfixPlans.Count > 0 || hasFinalizers);

        VariableDefinition? resultLocal = null;
        if (needsResultLocal)
        {
            resultLocal = new VariableDefinition(targetModule.ImportReference(method.ReturnType));
            body.Variables.Add(resultLocal);
        }

        VariableDefinition? stateLocal = CreateStateLocal(body, targetModule, prefixPlans.Concat(postfixPlans).Concat(finalizerPlans), stateType);

        var exceptionType = new TypeReference("System", "Exception", targetModule, targetModule.TypeSystem.CoreLibrary);
        VariableDefinition? exceptionLocal = null;
        if (hasFinalizers)
        {
            exceptionLocal = new VariableDefinition(exceptionType);
            body.Variables.Add(exceptionLocal);
        }

        // The single join point after the original body: rets leave here; with finalizers it is the start
        // of the finalizer code (after the outer catch), otherwise the nop in front of the postfix epilogue.
        Instruction afterTry = Instruction.Create(OpCodes.Nop);

        // Original handlers that ran to the end of the method (null HandlerEnd) must stop at afterTry so
        // they do not swallow the epilogue/finalizer code appended later.
        foreach (ExceptionHandler handler in body.ExceptionHandlers)
        {
            handler.HandlerEnd ??= afterTry;
            handler.TryEnd ??= afterTry;
        }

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
                    block.Add(Instruction.Create(OpCodes.Stloc, resultLocal!));
                }

                returnPoints++;

                // With finalizers postfixes run at each ret inside the outer try (before the finalizer
                // wrapper sees the result); without finalizers they run once in the shared epilogue.
                if (hasFinalizers && postfixPlans.Count > 0)
                {
                    AppendPostfixCalls(block, postfixPlans, method, targetModule, resultLocal, stateLocal, null);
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
        //    order matches the sorted plan order. When returns are rewritten, the bool-prefix skip path
        //    runs postfixes and leaves for the shared join point (matching non-EH and Harmony semantics).
        Instruction originalFirst = body.Instructions[0];
        for (int i = prefixPlans.Count - 1; i >= 0; i--)
        {
            PatchInjectionPlan plan = prefixPlans[i];
            Instruction next = body.Instructions[0];
            List<Instruction> block;
            if (hasFinalizers)
            {
                // Skip path runs postfixes and leaves for the finalizer wrapper.
                block = BuildPrefixBlockForFinalizer(plan, next, postfixPlans, resultLocal, stateLocal, targetModule, method, afterTry);
                if (plan.PrefixReturnsBool && postfixPlans.Count > 0)
                {
                    returnPoints++;
                }
            }
            else if (postfixPlans.Count > 0)
            {
                // Skip path leaves for the shared epilogue, which runs postfixes once and returns.
                block = BuildPrefixBlockForEpilogue(plan, next, resultLocal, stateLocal, targetModule, method, afterTry);
            }
            else
            {
                block = BuildPrefixBlock(plan, next, resultLocal, stateLocal, null, targetModule, method);
            }

            InsertBefore(body, next, block);
        }

        Instruction firstPrefix = body.Instructions[0];
        if (prefixPlans.Count > 0)
        {
            RedirectBranchesToFirstSafely(body, originalFirst, firstPrefix);
        }

        Instruction outerTryStart = hasFinalizers ? Instruction.Create(OpCodes.Nop) : firstPrefix;

        // 3. Epilogue / finalizer wrapper.
        bool lastCanFallThrough = body.Instructions.Count > 0 && CanFallThrough(body.Instructions[^1]);
        if (hasFinalizers)
        {
            Instruction handlerStart = Instruction.Create(OpCodes.Stloc, exceptionLocal!);
            Instruction handlerLeave = Instruction.Create(OpCodes.Leave, afterTry);
            if (lastCanFallThrough)
            {
                body.Instructions.Add(Instruction.Create(OpCodes.Leave, afterTry));
            }

            body.Instructions.Add(handlerStart);
            body.Instructions.Add(handlerLeave);
            body.Instructions.Add(afterTry);

            foreach (PatchInjectionPlan plan in finalizerPlans)
            {
                foreach (ParameterBinding binding in plan.Bindings)
                {
                    EmitLoad(body.Instructions, binding, method, targetModule, resultLocal, stateLocal, exceptionLocal);
                }

                MethodReference patchReference = targetModule.ImportReference(plan.Resolved.ScannedPatch.Method);
                body.Instructions.Add(Instruction.Create(OpCodes.Call, patchReference));

                if (plan.FinalizerReturnsException)
                {
                    body.Instructions.Add(Instruction.Create(OpCodes.Stloc, exceptionLocal!));
                }
                else if (!plan.FinalizerHasByRefException)
                {
                    // void finalizer without ref __exception swallows any exception.
                    body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
                    body.Instructions.Add(Instruction.Create(OpCodes.Stloc, exceptionLocal!));
                }
            }

            var returnLabel = isVoid
                ? Instruction.Create(OpCodes.Ret)
                : Instruction.Create(OpCodes.Ldloc, resultLocal!);
            body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, exceptionLocal!));
            body.Instructions.Add(Instruction.Create(OpCodes.Brfalse, returnLabel));
            body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, exceptionLocal!));
            body.Instructions.Add(Instruction.Create(OpCodes.Throw));
            body.Instructions.Add(returnLabel);
            if (!isVoid)
            {
                body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            }

            // Always start the outer try at a fresh nop: prefixes (when present) sit inside it and original
            // try anchors keep pointing at their original instructions.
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
            AppendPostfixCalls(body.Instructions, postfixPlans, method, targetModule, resultLocal, stateLocal, null);
            if (!isVoid)
            {
                body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, resultLocal!));
            }

            body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        }

        return returnPoints;
    }

    /// <summary>
    /// Prefix block for the EH-aware epilogue path (no finalizers): a false bool prefix leaves for the
    /// shared epilogue without running postfixes, because the epilogue runs them exactly once for both
    /// the normal and the skipped path.
    /// </summary>
    private static List<Instruction> BuildPrefixBlockForEpilogue(
        PatchInjectionPlan plan,
        Instruction nextInstruction,
        VariableDefinition? resultLocal,
        VariableDefinition? stateLocal,
        ModuleDefinition targetModule,
        MethodDefinition targetMethod,
        Instruction afterTry)
    {
        var block = new List<Instruction>();
        foreach (var binding in plan.Bindings)
        {
            EmitLoad(block, binding, targetMethod, targetModule, resultLocal, stateLocal, null);
        }

        var patchReference = targetModule.ImportReference(plan.Resolved.ScannedPatch.Method);
        block.Add(Instruction.Create(OpCodes.Call, patchReference));

        if (plan.PrefixReturnsBool)
        {
            block.Add(Instruction.Create(OpCodes.Brtrue, nextInstruction));
            block.Add(Instruction.Create(OpCodes.Leave, afterTry));
        }

        return block;
    }

    private static void AppendPostfixCalls(
        ICollection<Instruction> block,
        IReadOnlyList<PatchInjectionPlan> postfixPlans,
        MethodDefinition method,
        ModuleDefinition targetModule,
        VariableDefinition? resultLocal,
        VariableDefinition? stateLocal,
        VariableDefinition? exceptionLocal)
    {
        foreach (PatchInjectionPlan plan in postfixPlans)
        {
            foreach (ParameterBinding binding in plan.Bindings)
            {
                EmitLoad(block, binding, method, targetModule, resultLocal, stateLocal, exceptionLocal);
            }

            MethodReference patchReference = targetModule.ImportReference(plan.Resolved.ScannedPatch.Method);
            block.Add(Instruction.Create(OpCodes.Call, patchReference));
        }
    }

    private static bool CanFallThrough(Instruction instruction) => instruction.OpCode.Code is not (
        Code.Ret or Code.Throw or Code.Rethrow or Code.Br or Code.Br_S or Code.Leave or Code.Leave_S or
        Code.Endfinally or Code.Endfilter or Code.Jmp);

    /// <summary>
    /// Redirects branch/switch operands that target the old first instruction to the first prefix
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
            // Prefix blocks were inserted before the old first instruction and keep branching to it
            // (jump to the original body); only branches in the original code are redirected.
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
        TypeReference? stateType)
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

        var stateLocal = CreateStateLocal(body, targetModule, prefixPlans.Concat(postfixPlans), stateType);

        // Prefix blocks are prepended in reverse order so that the final execution
        // order matches the sorted plan order. Each block's "run original" branch
        // targets the start of the next block (or the original first instruction).
        for (int i = prefixPlans.Count - 1; i >= 0; i--)
        {
            var plan = prefixPlans[i];
            var next = body.Instructions[0];
            var block = BuildPrefixBlock(plan, next, resultLocal, stateLocal, null, targetModule, method);
            InsertBefore(body, next, block);
        }

        int returnPoints = 0;
        if (postfixPlans.Count > 0)
        {
            var returnInstructions = body.Instructions.Where(i => i.OpCode.Code == Code.Ret).ToList();
            foreach (var ret in returnInstructions)
            {
                returnPoints++;
                var block = BuildPostfixBlock(postfixPlans, resultLocal, stateLocal, targetModule, method, leaveTarget: null);
                var first = block[0];
                RedirectBranchTargets(body, ret, first);
                InsertBefore(body, ret, block);
            }
        }

        return returnPoints;
    }

    /// <summary>
    /// Finalizer emission: wraps prefixes, the original body and postfixes in a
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
        TypeReference? stateType)
    {
        var body = method.Body;
        body.InitLocals = true;

        bool isVoid = IsVoid(method.ReturnType);
        var exceptionType = new TypeReference("System", "Exception", targetModule, targetModule.TypeSystem.CoreLibrary);
        var exceptionLocal = new VariableDefinition(exceptionType);
        VariableDefinition? resultLocal = null;
        if (!isVoid)
        {
            resultLocal = new VariableDefinition(targetModule.ImportReference(method.ReturnType));
            body.Variables.Add(resultLocal);
        }

        body.Variables.Add(exceptionLocal);
        var stateLocal = CreateStateLocal(body, targetModule, prefixPlans.Concat(postfixPlans).Concat(finalizerPlans), stateType);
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
                var block = BuildPostfixBlock(postfixPlans, resultLocal, stateLocal, targetModule, method, leaveTarget: afterTry);
                var first = block[0];
                RedirectBranchTargets(body, ret, first);
                InsertBefore(body, ret, block);
            }
            else if (!isVoid)
            {
                // leave empties the evaluation stack, so capture the original return value in the result local.
                var store = Instruction.Create(OpCodes.Stloc, resultLocal!);
                RedirectBranchTargets(body, ret, store);
                InsertBefore(body, ret, [store]);
            }

            ret.OpCode = OpCodes.Leave;
            ret.Operand = afterTry;
        }

        // Prefix blocks are prepended in reverse order (same execution order as the
        // non-finalizer path). The bool-prefix skip path runs postfixes and leaves.
        for (int i = prefixPlans.Count - 1; i >= 0; i--)
        {
            var plan = prefixPlans[i];
            var next = body.Instructions[0];
            var block = BuildPrefixBlockForFinalizer(plan, next, postfixPlans, resultLocal, stateLocal, targetModule, method, afterTry);
            if (plan.PrefixReturnsBool && postfixPlans.Count > 0)
            {
                returnPoints++;
            }

            InsertBefore(body, next, block);
        }

        // Catch handler for exceptions thrown by prefixes, the original body or postfixes.
        var handlerStart = Instruction.Create(OpCodes.Stloc, exceptionLocal);
        var handlerLeave = Instruction.Create(OpCodes.Leave, afterTry);
        body.Instructions.Add(handlerStart);
        body.Instructions.Add(handlerLeave);
        body.Instructions.Add(afterTry);

        // Finalizers run on both the normal path (exceptionLocal == null) and the
        // exception path (exceptionLocal == caught exception), chained in sorted order.
        foreach (var plan in finalizerPlans)
        {
            foreach (var binding in plan.Bindings)
            {
                EmitLoad(body.Instructions, binding, targetMethod: method, targetModule, resultLocal, stateLocal, exceptionLocal);
            }

            var patchReference = targetModule.ImportReference(plan.Resolved.ScannedPatch.Method);
            body.Instructions.Add(Instruction.Create(OpCodes.Call, patchReference));

            if (plan.FinalizerReturnsException)
            {
                body.Instructions.Add(Instruction.Create(OpCodes.Stloc, exceptionLocal));
            }
            else if (!plan.FinalizerHasByRefException)
            {
                // void finalizer without ref __exception swallows any exception.
                body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
                body.Instructions.Add(Instruction.Create(OpCodes.Stloc, exceptionLocal));
            }
        }

        var returnLabel = isVoid
            ? Instruction.Create(OpCodes.Ret)
            : Instruction.Create(OpCodes.Ldloc, resultLocal!);
        body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, exceptionLocal));
        body.Instructions.Add(Instruction.Create(OpCodes.Brfalse, returnLabel));
        body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, exceptionLocal));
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
            CatchType = exceptionType,
        });

        return returnPoints;
    }

    private static VariableDefinition? CreateStateLocal(
        Mono.Cecil.Cil.MethodBody body,
        ModuleDefinition targetModule,
        IEnumerable<PatchInjectionPlan> plans,
        TypeReference? stateType)
    {
        if (stateType is null || !plans.Any(p => p.UsesState))
        {
            return null;
        }

        var stateLocal = new VariableDefinition(targetModule.ImportReference(stateType));
        body.Variables.Add(stateLocal);
        return stateLocal;
    }

    private static List<Instruction> BuildPrefixBlock(
        PatchInjectionPlan plan,
        Instruction nextInstruction,
        VariableDefinition? resultLocal,
        VariableDefinition? stateLocal,
        VariableDefinition? exceptionLocal,
        ModuleDefinition targetModule,
        MethodDefinition targetMethod)
    {
        var block = new List<Instruction>();
        foreach (var binding in plan.Bindings)
        {
            EmitLoad(block, binding, targetMethod, targetModule, resultLocal, stateLocal, exceptionLocal);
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

    private static List<Instruction> BuildPrefixBlockForFinalizer(
        PatchInjectionPlan plan,
        Instruction nextInstruction,
        IReadOnlyList<PatchInjectionPlan> postfixPlans,
        VariableDefinition? resultLocal,
        VariableDefinition? stateLocal,
        ModuleDefinition targetModule,
        MethodDefinition targetMethod,
        Instruction afterTry)
    {
        var block = new List<Instruction>();
        foreach (var binding in plan.Bindings)
        {
            EmitLoad(block, binding, targetMethod, targetModule, resultLocal, stateLocal, null);
        }

        var patchReference = targetModule.ImportReference(plan.Resolved.ScannedPatch.Method);
        block.Add(Instruction.Create(OpCodes.Call, patchReference));

        if (plan.PrefixReturnsBool)
        {
            block.Add(Instruction.Create(OpCodes.Brtrue, nextInstruction));

            // Skip path: the result local already holds whatever the prefix set via
            // ref __result, so run postfixes against it and leave the try region.
            foreach (var postfix in postfixPlans)
            {
                foreach (var binding in postfix.Bindings)
                {
                    EmitLoad(block, binding, targetMethod, targetModule, resultLocal, stateLocal, null);
                }

                var postfixReference = targetModule.ImportReference(postfix.Resolved.ScannedPatch.Method);
                block.Add(Instruction.Create(OpCodes.Call, postfixReference));
            }

            block.Add(Instruction.Create(OpCodes.Leave, afterTry));
        }

        return block;
    }

    private static List<Instruction> BuildPostfixBlock(
        IReadOnlyList<PatchInjectionPlan> postfixPlans,
        VariableDefinition? resultLocal,
        VariableDefinition? stateLocal,
        ModuleDefinition targetModule,
        MethodDefinition targetMethod,
        Instruction? leaveTarget)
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
                EmitLoad(block, binding, targetMethod, targetModule, resultLocal, stateLocal, null);
            }

            var patchReference = targetModule.ImportReference(plan.Resolved.ScannedPatch.Method);
            block.Add(Instruction.Create(OpCodes.Call, patchReference));
        }

        if (leaveTarget is not null)
        {
            block.Add(Instruction.Create(OpCodes.Leave, leaveTarget));
        }
        else if (!isVoid)
        {
            block.Add(Instruction.Create(OpCodes.Ldloc, resultLocal!));
        }

        return block;
    }

    private static void EmitLoad(
        ICollection<Instruction> block,
        ParameterBinding binding,
        MethodDefinition targetMethod,
        ModuleDefinition targetModule,
        VariableDefinition? resultLocal,
        VariableDefinition? stateLocal,
        VariableDefinition? exceptionLocal)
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

            case InjectionParameterKind.State:
                if (stateLocal is null)
                {
                    throw new InvalidOperationException("State local was not allocated for __state injection.");
                }

                block.Add(binding.PatchParameter.ParameterType is ByReferenceType
                    ? Instruction.Create(OpCodes.Ldloca, stateLocal)
                    : Instruction.Create(OpCodes.Ldloc, stateLocal));
                break;

            case InjectionParameterKind.Exception:
                if (exceptionLocal is null)
                {
                    throw new InvalidOperationException("Exception local was not allocated for __exception injection.");
                }

                block.Add(binding.PatchParameter.ParameterType is ByReferenceType
                    ? Instruction.Create(OpCodes.Ldloca, exceptionLocal)
                    : Instruction.Create(OpCodes.Ldloc, exceptionLocal));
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
                else
                {
                    block.Add(Instruction.Create(OpCodes.Ldarg, targetParameter));
                }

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
