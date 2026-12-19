using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 10 (target assembly <c>Newtonsoft.Json</c>): forces Json.NET to use the late-bound reflection
/// delegate factory instead of compiled expression trees or Reflection.Emit dynamic methods (report G11).
/// Patches <c>JsonTypeReflector.get_ReflectionDelegateFactory</c> to return
/// <c>LateBoundReflectionDelegateFactory.Instance</c>, makes <c>JsonTypeReflector.DynamicCodeGeneration</c>
/// return false, makes <c>DefaultContractResolver.CreateMemberValueProvider</c> construct
/// <c>ReflectionValueProvider</c> and redirects <c>ExpressionValueProvider</c> to the late-bound factory.
/// Supports both the Newtonsoft.Json 13.0.4 net6.0 shape (DynamicCodeGeneration branch) and the
/// netstandard2.0 shape (unconditional ExpressionReflectionDelegateFactory).
/// </summary>
internal sealed class DisableNewtonsoftDynamicDelegatesPass : IGamePatchPass
{
    private const string ReflectionDelegateFactoryType = "Newtonsoft.Json.Utilities.ReflectionDelegateFactory";
    private const string JsonTypeReflectorType = "Newtonsoft.Json.Serialization.JsonTypeReflector";
    private const string DefaultContractResolverType = "Newtonsoft.Json.Serialization.DefaultContractResolver";
    private const string IValueProviderType = "Newtonsoft.Json.Serialization.IValueProvider";
    private const string ExpressionValueProviderType = "Newtonsoft.Json.Serialization.ExpressionValueProvider";
    private const string DynamicValueProviderType = "Newtonsoft.Json.Serialization.DynamicValueProvider";
    private const string ReflectionValueProviderType = "Newtonsoft.Json.Serialization.ReflectionValueProvider";
    private const string LateBoundFactoryType = "Newtonsoft.Json.Utilities.LateBoundReflectionDelegateFactory";
    private const string ExpressionFactoryType = "Newtonsoft.Json.Utilities.ExpressionReflectionDelegateFactory";
    private const string DynamicFactoryType = "Newtonsoft.Json.Utilities.DynamicReflectionDelegateFactory";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.DisableNewtonsoftDynamicDelegatesId,
        "Force Newtonsoft.Json late-bound reflection delegates",
        "Rewrites Newtonsoft.Json.Serialization.JsonTypeReflector.get_ReflectionDelegateFactory() to return LateBoundReflectionDelegateFactory.Instance, makes JsonTypeReflector.get_DynamicCodeGeneration() return false, makes DefaultContractResolver.CreateMemberValueProvider construct ReflectionValueProvider instead of DynamicValueProvider/ExpressionValueProvider, and redirects ExpressionValueProvider.GetValue/SetValue to the late-bound factory, so the JSON serializer path never calls LambdaExpression.Compile or Reflection.Emit DynamicMethod.",
        "Newtonsoft.Json.dll: JsonTypeReflector.get_ReflectionDelegateFactory/get_DynamicCodeGeneration; DefaultContractResolver.CreateMemberValueProvider; ExpressionValueProvider.GetValue/SetValue",
        GamePatchRisk.Low,
        "Serialization/deserialization uses MethodBase.Invoke/FieldInfo/PropertyInfo reflection instead of compiled delegates (slower, no dynamic code generation). ExpressionReflectionDelegateFactory and DynamicReflectionDelegateFactory remain in metadata as unreachable dead code. Covers Newtonsoft.Json 13.0.4 net6.0 and netstandard2.0 builds; other shapes are reported Unsupported.",
        GamePatchCatalog.NewtonsoftJsonAssemblyName);

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? reflector = module.GetType(JsonTypeReflectorType);
        if (reflector is null)
        {
            return execution.Skipped($"Target type '{JsonTypeReflectorType}' was not found in this assembly.");
        }

        TypeDefinition? lateBound = module.GetType(LateBoundFactoryType);
        if (lateBound is null)
        {
            return execution.Unsupported($"Type '{LateBoundFactoryType}' was not found; cannot force late-bound reflection delegates.");
        }

        if (!CecilMatch.DerivesFrom(lateBound, ReflectionDelegateFactoryType))
        {
            return execution.Unsupported($"Type '{LateBoundFactoryType}' does not derive from '{ReflectionDelegateFactoryType}'; refusing to patch.");
        }

        MethodDefinition? lateBoundInstance = CecilMatch.FindMethod(
            lateBound,
            "get_Instance",
            static method => method.IsStatic && method.Parameters.Count == 0);
        if (lateBoundInstance is null
            || !lateBoundInstance.HasBody
            || lateBoundInstance.ReturnType.FullName != ReflectionDelegateFactoryType)
        {
            return execution.Unsupported($"Target method '{LateBoundFactoryType}.get_Instance()' was not found with the expected ReflectionDelegateFactory return type; refusing to patch.");
        }

        // 1. JsonTypeReflector.get_ReflectionDelegateFactory
        MethodDefinition? getter = CecilMatch.FindMethod(
            reflector,
            "get_ReflectionDelegateFactory",
            static method => method.IsStatic && method.Parameters.Count == 0);
        if (getter is null)
        {
            return execution.Unsupported($"Target method '{JsonTypeReflectorType}.get_ReflectionDelegateFactory()' was not found; refusing to patch.");
        }

        if (!getter.HasBody
            || !getter.IsStatic
            || getter.Parameters.Count != 0
            || getter.ReturnType.FullName != ReflectionDelegateFactoryType)
        {
            return execution.Unsupported($"{JsonTypeReflectorType}.get_ReflectionDelegateFactory has an unexpected signature; expected static ReflectionDelegateFactory get_ReflectionDelegateFactory().");
        }

        Mono.Collections.Generic.Collection<Instruction> getterInstructions = getter.Body.Instructions;
        bool getterNoHandlers = getter.Body.ExceptionHandlers.Count == 0;
        bool getterAlreadyPatched = getterNoHandlers
            && getterInstructions.Count == 2
            && IsGetInstanceCall(getterInstructions[0], LateBoundFactoryType)
            && getterInstructions[1].OpCode.Code == Code.Ret;
        bool getterExpressionShape = getterNoHandlers
            && getterInstructions.Count == 2
            && IsGetInstanceCall(getterInstructions[0], ExpressionFactoryType)
            && getterInstructions[1].OpCode.Code == Code.Ret;
        bool getterDynamicShape = getterNoHandlers
            && getterInstructions.Count == 6
            && getterInstructions[0].OpCode.Code == Code.Call
            && getterInstructions[0].Operand is MethodReference dynamicCodeGetterCall
            && dynamicCodeGetterCall.DeclaringType.FullName == JsonTypeReflectorType
            && dynamicCodeGetterCall.Name == "get_DynamicCodeGeneration"
            && dynamicCodeGetterCall.Parameters.Count == 0
            && getterInstructions[1].OpCode.Code is Code.Brfalse or Code.Brfalse_S or Code.Brtrue or Code.Brtrue_S
            && getterInstructions[1].Operand is Instruction branchTarget
            && ReferenceEquals(branchTarget, getterInstructions[4])
            && getterInstructions[3].OpCode.Code == Code.Ret
            && getterInstructions[5].OpCode.Code == Code.Ret
            && (getterInstructions[1].OpCode.Code is Code.Brfalse or Code.Brfalse_S
                ? IsGetInstanceCall(getterInstructions[2], DynamicFactoryType) && IsGetInstanceCall(getterInstructions[4], LateBoundFactoryType)
                : IsGetInstanceCall(getterInstructions[2], LateBoundFactoryType) && IsGetInstanceCall(getterInstructions[4], DynamicFactoryType));
        if (!getterAlreadyPatched && !getterExpressionShape && !getterDynamicShape)
        {
            return execution.Unsupported($"{JsonTypeReflectorType}.get_ReflectionDelegateFactory has an unexpected shape (expected the DynamicCodeGeneration branch or ExpressionReflectionDelegateFactory return); refusing to patch.");
        }

        // 2. JsonTypeReflector.get_DynamicCodeGeneration (present in both 13.0.4 builds; optional guard).
        MethodDefinition? dynamicCodeGetter = CecilMatch.FindMethod(
            reflector,
            "get_DynamicCodeGeneration",
            static method => method.IsStatic && method.Parameters.Count == 0);
        bool dynamicCodeGetterPatched = true;
        if (dynamicCodeGetter is not null)
        {
            if (!dynamicCodeGetter.HasBody || dynamicCodeGetter.ReturnType.MetadataType != MetadataType.Boolean)
            {
                return execution.Unsupported($"{JsonTypeReflectorType}.get_DynamicCodeGeneration has an unexpected signature; expected static bool get_DynamicCodeGeneration().");
            }

            dynamicCodeGetterPatched = CecilMatch.IsLdcI4ZeroRet(dynamicCodeGetter);
        }

        // 3. DefaultContractResolver.CreateMemberValueProvider
        TypeDefinition? contractResolver = module.GetType(DefaultContractResolverType);
        if (contractResolver is null)
        {
            return execution.Unsupported($"Target type '{DefaultContractResolverType}' was not found; refusing to patch.");
        }

        TypeDefinition? reflectionValueProvider = module.GetType(ReflectionValueProviderType);
        if (reflectionValueProvider is null)
        {
            return execution.Unsupported($"Type '{ReflectionValueProviderType}' was not found; cannot force reflection member value access.");
        }

        MethodDefinition? reflectionValueProviderConstructor = CecilMatch.FindMethod(
            reflectionValueProvider,
            ".ctor",
            static method => !method.IsStatic
                && method.Parameters.Count == 1
                && method.Parameters[0].ParameterType.FullName == "System.Reflection.MemberInfo");
        if (reflectionValueProviderConstructor is null)
        {
            return execution.Unsupported($"Type '{ReflectionValueProviderType}' has no (MemberInfo) constructor; refusing to patch.");
        }

        MethodDefinition? createMemberValueProvider = CecilMatch.FindMethod(
            contractResolver,
            "CreateMemberValueProvider",
            static method => !method.IsStatic && method.Parameters.Count == 1);
        if (createMemberValueProvider is null)
        {
            return execution.Unsupported($"Target method '{DefaultContractResolverType}.CreateMemberValueProvider(MemberInfo)' was not found; refusing to patch.");
        }

        if (!createMemberValueProvider.HasBody
            || createMemberValueProvider.IsStatic
            || createMemberValueProvider.Parameters.Count != 1
            || createMemberValueProvider.Parameters[0].ParameterType.FullName != "System.Reflection.MemberInfo"
            || createMemberValueProvider.ReturnType.FullName != IValueProviderType)
        {
            return execution.Unsupported($"{DefaultContractResolverType}.CreateMemberValueProvider has an unexpected signature; expected IValueProvider CreateMemberValueProvider(MemberInfo).");
        }

        var dynamicOrExpressionProviderNewobjs = new List<Instruction>();
        var reflectionProviderNewobjs = new List<Instruction>();
        foreach (Instruction instruction in createMemberValueProvider.Body.Instructions)
        {
            if (instruction.OpCode.Code != Code.Newobj
                || instruction.Operand is not MethodReference constructor
                || constructor.Name != ".ctor"
                || constructor.Parameters.Count != 1
                || constructor.Parameters[0].ParameterType.FullName != "System.Reflection.MemberInfo")
            {
                continue;
            }

            string declaringType = constructor.DeclaringType.FullName;
            if (declaringType == DynamicValueProviderType || declaringType == ExpressionValueProviderType)
            {
                dynamicOrExpressionProviderNewobjs.Add(instruction);
            }
            else if (declaringType == ReflectionValueProviderType)
            {
                reflectionProviderNewobjs.Add(instruction);
            }
        }

        bool valueProviderAlreadyPatched;
        if (dynamicOrExpressionProviderNewobjs.Count == 0 && reflectionProviderNewobjs.Count >= 1)
        {
            valueProviderAlreadyPatched = true;
        }
        else if (dynamicOrExpressionProviderNewobjs.Count == 1 && reflectionProviderNewobjs.Count <= 1)
        {
            valueProviderAlreadyPatched = false;
        }
        else
        {
            return execution.Unsupported(
                $"{DefaultContractResolverType}.CreateMemberValueProvider has an unexpected shape (found {dynamicOrExpressionProviderNewobjs.Count} Dynamic/Expression and {reflectionProviderNewobjs.Count} ReflectionValueProvider constructions); refusing to patch.");
        }

        // 4. ExpressionValueProvider.GetValue/SetValue: redirect ExpressionReflectionDelegateFactory.Instance to the late-bound factory.
        var expressionValueProviderRedirects = new List<(MethodDefinition Method, Instruction Call)>();
        TypeDefinition? expressionValueProvider = module.GetType(ExpressionValueProviderType);
        if (expressionValueProvider is not null)
        {
            foreach ((string methodName, int parameterCount, bool returnsObject) in new[]
            {
                ("GetValue", 1, true),
                ("SetValue", 2, false),
            })
            {
                List<MethodDefinition> candidates = expressionValueProvider.Methods
                    .Where(method => method.Name == methodName && !method.IsStatic && method.Parameters.Count == parameterCount)
                    .ToList();
                if (candidates.Count != 1)
                {
                    return execution.Unsupported($"{ExpressionValueProviderType}.{methodName} was not found with the expected signature; refusing to patch.");
                }

                MethodDefinition method = candidates[0];
                bool signatureValid = method.Parameters.All(parameter => parameter.ParameterType.FullName == "System.Object")
                    && (returnsObject ? method.ReturnType.FullName == "System.Object" : method.ReturnType.MetadataType == MetadataType.Void);
                if (!method.HasBody || !signatureValid)
                {
                    return execution.Unsupported($"{ExpressionValueProviderType}.{methodName} has an unexpected signature or no IL body; refusing to patch.");
                }

                var expressionCalls = new List<Instruction>();
                var lateBoundCalls = new List<Instruction>();
                foreach (Instruction instruction in method.Body.Instructions)
                {
                    if (IsGetInstanceCall(instruction, ExpressionFactoryType))
                    {
                        expressionCalls.Add(instruction);
                    }
                    else if (IsGetInstanceCall(instruction, LateBoundFactoryType))
                    {
                        lateBoundCalls.Add(instruction);
                    }
                }

                if (lateBoundCalls.Count == 1 && expressionCalls.Count == 0)
                {
                    continue;
                }

                if (expressionCalls.Count == 1 && lateBoundCalls.Count == 0)
                {
                    expressionValueProviderRedirects.Add((method, expressionCalls[0]));
                    continue;
                }

                return execution.Unsupported(
                    $"{ExpressionValueProviderType}.{methodName} has an unexpected factory selection shape ({expressionCalls.Count} ExpressionReflectionDelegateFactory and {lateBoundCalls.Count} LateBoundReflectionDelegateFactory calls); refusing to patch.");
            }
        }

        bool anyPendingEdit = !getterAlreadyPatched
            || (dynamicCodeGetter is not null && !dynamicCodeGetterPatched)
            || !valueProviderAlreadyPatched
            || expressionValueProviderRedirects.Count > 0;
        if (!anyPendingEdit)
        {
            return execution.Skipped(
                "Already patched: Newtonsoft.Json uses LateBoundReflectionDelegateFactory, ReflectionValueProvider and no expression/dynamic delegate factory on the default path.");
        }

        int editCount = 0;
        if (!getterAlreadyPatched)
        {
            string sourceShape = getterDynamicShape ? "DynamicCodeGeneration branch (DynamicReflectionDelegateFactory/LateBoundReflectionDelegateFactory)" : "ExpressionReflectionDelegateFactory.Instance";
            execution.CommitEdit(
                getter,
                $"Replace JsonTypeReflector.get_ReflectionDelegateFactory() body ({sourceShape}) with 'call LateBoundReflectionDelegateFactory::get_Instance(); ret'.",
                editor => editor.ReplaceBody(
                    Instruction.Create(OpCodes.Call, lateBoundInstance),
                    Instruction.Create(OpCodes.Ret)));
            execution.AddDetail("JsonTypeReflector.get_ReflectionDelegateFactory() now always returns LateBoundReflectionDelegateFactory.Instance; ExpressionReflectionDelegateFactory/DynamicReflectionDelegateFactory are no longer selected.");
            editCount++;
        }

        if (dynamicCodeGetter is not null && !dynamicCodeGetterPatched)
        {
            execution.CommitEdit(
                dynamicCodeGetter,
                "Replace JsonTypeReflector.get_DynamicCodeGeneration() with 'ldc.i4.0; ret' so no Json.NET code path selects dynamic delegates or DynamicValueProvider.",
                static editor => editor.ReplaceBody(
                    Instruction.Create(OpCodes.Ldc_I4_0),
                    Instruction.Create(OpCodes.Ret)));
            execution.AddDetail("JsonTypeReflector.get_DynamicCodeGeneration() returns false unconditionally.");
            editCount++;
        }

        if (!valueProviderAlreadyPatched)
        {
            execution.CommitEdit(
                createMemberValueProvider,
                "Replace newobj DynamicValueProvider/ExpressionValueProvider with newobj ReflectionValueProvider(MemberInfo) in DefaultContractResolver.CreateMemberValueProvider.",
                editor =>
                {
                    foreach (Instruction constructorCall in dynamicOrExpressionProviderNewobjs)
                    {
                        editor.SetOperand(constructorCall, reflectionValueProviderConstructor);
                    }
                });
            execution.AddDetail("DefaultContractResolver.CreateMemberValueProvider constructs ReflectionValueProvider (reflection GetValue/SetValue) for every serialized member.");
            editCount++;
        }

        foreach ((MethodDefinition method, Instruction call) in expressionValueProviderRedirects)
        {
            execution.CommitEdit(
                method,
                $"Replace call ExpressionReflectionDelegateFactory::get_Instance() with call LateBoundReflectionDelegateFactory::get_Instance() in ExpressionValueProvider.{method.Name}.",
                editor => editor.SetOperand(call, lateBoundInstance));
            editCount++;
        }

        if (expressionValueProviderRedirects.Count > 0)
        {
            execution.AddDetail("ExpressionValueProvider.GetValue/SetValue (when instantiated directly) also use the late-bound reflection factory.");
        }

        return execution.Applied(
            $"{editCount} edit(s): Newtonsoft.Json now selects LateBoundReflectionDelegateFactory and ReflectionValueProvider on the JSON serialization path; no LambdaExpression.Compile or DynamicMethod is reachable from the default serializer, contract resolver or value providers.");
    }

    private static bool IsGetInstanceCall(Instruction instruction, string declaringTypeFullName) =>
        instruction.OpCode.Code == Code.Call
        && instruction.Operand is MethodReference method
        && method.DeclaringType.FullName == declaringTypeFullName
        && method.Name == "get_Instance"
        && method.Parameters.Count == 0;
}
