using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 2: replaces every Force.DeepCloner <c>DeepClone&lt;T&gt;</c> call in game code (excluding the
/// Force.DeepCloner assembly-internal types) with a nop so the existing value on the stack is used directly
/// instead of being deep-cloned through expression compilation. In Stardew Valley 1.6.15 the only call site is
/// <c>GameRunner.SetInstanceDefaults</c>; the pass scans the whole module so any additional call site is covered.
/// </summary>
internal sealed class DisableDeepClonerPass : IGamePatchPass
{
    private const string GameRunnerType = "StardewValley.GameRunner";
    private const string DeepClonerExtensionsType = "Force.DeepCloner.DeepClonerExtensions";
    private const string DeepClonerNamespacePrefix = "Force.DeepCloner";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.DisableDeepClonerId,
        "Disable Force.DeepCloner in game code",
        "Replaces every Force.DeepCloner.DeepClonerExtensions.DeepClone<T>(T) call in game code (excluding Force.DeepCloner's own types) with a nop so the existing value on the stack is assigned directly instead of being deep-cloned with LambdaExpression.Compile. In 1.6.15 the only call site is GameRunner.SetInstanceDefaults.",
        "All Force.DeepCloner.DeepClonerExtensions.DeepClone<T> call sites in game code (1.6.15: StardewValley.GameRunner.SetInstanceDefaults(StardewValley.InstanceGame))",
        GamePatchRisk.Low,
        "The deep clone only protects split-screen instances from sharing static default objects; single-player assigns the defaults directly. Force.DeepCloner types stay in the assembly but become unreachable from game code.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? gameRunner = module.GetType(GameRunnerType);
        MethodDefinition? setInstanceDefaults = gameRunner is null
            ? null
            : CecilMatch.FindMethod(
                gameRunner,
                "SetInstanceDefaults",
                static method => method.IsStatic && method.Parameters.Count == 1);

        if (gameRunner is not null && setInstanceDefaults is not null && !CecilMatch.IsRetOnly(setInstanceDefaults))
        {
            if (!setInstanceDefaults.HasBody || setInstanceDefaults.ReturnType.MetadataType != MetadataType.Void)
            {
                return execution.Unsupported("GameRunner.SetInstanceDefaults has an unexpected signature; expected static void SetInstanceDefaults(InstanceGame).");
            }
        }

        var planned = new List<(MethodDefinition Method, Instruction Call)>();
        foreach (TypeDefinition type in module.GetTypes())
        {
            if (IsDeepClonerType(type))
            {
                continue;
            }

            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody)
                {
                    continue;
                }

                foreach (Instruction instruction in method.Body.Instructions)
                {
                    if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt)
                        || instruction.Operand is not MethodReference target
                        || target.DeclaringType.FullName != DeepClonerExtensionsType
                        || target.Name != "DeepClone")
                    {
                        continue;
                    }

                    if (target.Parameters.Count != 1 || target.ReturnType.MetadataType == MetadataType.Void)
                    {
                        return execution.Unsupported(
                            $"Unexpected Force.DeepCloner.DeepClone signature in '{IlFormatting.MethodDisplayName(method)}' ('{CecilMatch.Describe(instruction)}'); refusing to patch.");
                    }

                    planned.Add((method, instruction));
                }
            }
        }

        if (planned.Count == 0)
        {
            if (gameRunner is null)
            {
                return execution.Skipped($"Target type '{GameRunnerType}' was not found in this assembly.");
            }

            if (setInstanceDefaults is null)
            {
                return execution.Unsupported($"Target method '{GameRunnerType}.SetInstanceDefaults(InstanceGame)' was not found in this assembly; the game version shape changed and the DeepClone call site cannot be patched.");
            }

            if (CecilMatch.IsRetOnly(setInstanceDefaults))
            {
                return execution.Skipped("Already patched: GameRunner.SetInstanceDefaults is a no-op (ret) and no Force.DeepCloner.DeepClone call remains in game code.");
            }

            if (GamePatchExecution.HasAppliedMarker(module, execution.Definition.Id))
            {
                return execution.Skipped("Already patched: this assembly carries the disable-deepcloner marker and no Force.DeepCloner.DeepClone call remains in game code.");
            }

            return execution.Unsupported("No Force.DeepCloner.DeepClone call was found in GameRunner.SetInstanceDefaults (expected IL anchor absent, likely a different game version); refusing to report success without patching.");
        }

        int patchedCalls = 0;
        foreach (IGrouping<MethodDefinition, (MethodDefinition Method, Instruction Call)> group in planned.GroupBy(entry => entry.Method))
        {
            List<Instruction> calls = group.Select(entry => entry.Call).ToList();
            execution.CommitEdit(
                group.Key,
                $"Replace {calls.Count} Force.DeepCloner.DeepClone call(s) with nop (direct assignment of the existing value; no expression compilation).",
                editor =>
                {
                    foreach (Instruction call in calls)
                    {
                        editor.SetNop(call);
                    }
                });
            patchedCalls += calls.Count;
        }

        bool includesSetInstanceDefaults = planned.Any(entry => entry.Method == setInstanceDefaults);
        if (includesSetInstanceDefaults)
        {
            execution.AddDetail("SetInstanceDefaults still restores each static default and calls SaveInstance, but assigns the existing object instead of deep-cloning it.");
        }

        execution.AddDetail($"Module-wide scan of game code (excluding Force.DeepCloner types) found {patchedCalls} DeepClone call(s) in {planned.Select(entry => entry.Method).Distinct().Count()} method(s); all were replaced with nop.");
        execution.MarkApplied();
        return execution.Applied($"{patchedCalls} Force.DeepCloner.DeepClone call(s) in game code replaced with nop; defaults are assigned directly without LambdaExpression.Compile.");
    }

    private static bool IsDeepClonerType(TypeDefinition type) =>
        type.FullName == DeepClonerNamespacePrefix
        || type.FullName.StartsWith(DeepClonerNamespacePrefix + ".", StringComparison.Ordinal)
        || type.FullName.StartsWith(DeepClonerNamespacePrefix + "/", StringComparison.Ordinal);
}
