using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 2: replaces the Force.DeepCloner call in GameRunner.SetInstanceDefaults so the default value is
/// assigned directly instead of being deep-cloned through expression compilation.
/// </summary>
internal sealed class DisableDeepClonerPass : IGamePatchPass
{
    private const string GameRunnerType = "StardewValley.GameRunner";
    private const string DeepClonerExtensionsType = "Force.DeepCloner.DeepClonerExtensions";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.DisableDeepClonerId,
        "Disable Force.DeepCloner in GameRunner.SetInstanceDefaults",
        "Replaces the Force.DeepCloner.DeepClonerExtensions.DeepClone<object> call in GameRunner.SetInstanceDefaults with a nop so the existing static default object is assigned directly instead of being deep-cloned with LambdaExpression.Compile.",
        "StardewValley.GameRunner.SetInstanceDefaults(StardewValley.InstanceGame)",
        GamePatchRisk.Low,
        "The deep clone only protects split-screen instances from sharing static default objects; single-player assigns the defaults directly. Force.DeepCloner types stay in the assembly but become unreachable from startup.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? gameRunner = module.GetType(GameRunnerType);
        if (gameRunner is null)
        {
            return execution.Skipped($"Target type '{GameRunnerType}' was not found in this assembly.");
        }

        MethodDefinition? setInstanceDefaults = CecilMatch.FindMethod(
            gameRunner,
            "SetInstanceDefaults",
            static method => method.IsStatic && method.Parameters.Count == 1);
        if (setInstanceDefaults is null)
        {
            return execution.Skipped($"Target method '{GameRunnerType}.SetInstanceDefaults(InstanceGame)' was not found in this assembly.");
        }

        if (!setInstanceDefaults.HasBody || setInstanceDefaults.ReturnType.MetadataType != MetadataType.Void)
        {
            return execution.Unsupported("GameRunner.SetInstanceDefaults has an unexpected signature; expected static void SetInstanceDefaults(InstanceGame).");
        }

        if (CecilMatch.IsRetOnly(setInstanceDefaults))
        {
            return execution.Skipped("Already patched: GameRunner.SetInstanceDefaults is a no-op (ret).");
        }

        var deepCloneCalls = new List<Instruction>();
        foreach (Instruction instruction in setInstanceDefaults.Body.Instructions)
        {
            if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt))
            {
                continue;
            }

            if (instruction.Operand is not MethodReference method
                || method.DeclaringType.FullName != DeepClonerExtensionsType
                || method.Name != "DeepClone")
            {
                continue;
            }

            if (method.Parameters.Count != 1 || method.ReturnType.MetadataType == MetadataType.Void)
            {
                return execution.Unsupported($"Unexpected Force.DeepCloner.DeepClone signature ('{CecilMatch.Describe(instruction)}'); refusing to patch.");
            }

            deepCloneCalls.Add(instruction);
        }

        if (deepCloneCalls.Count == 0)
        {
            return execution.Skipped("No Force.DeepCloner.DeepClone call was found in GameRunner.SetInstanceDefaults (target not present, already patched, or a different game version).");
        }

        execution.CommitEdit(
            setInstanceDefaults,
            "Replace Force.DeepCloner.DeepClone<object>(...) with nop (direct assignment of the existing default value; no expression compilation).",
            editor =>
            {
                foreach (Instruction call in deepCloneCalls)
                {
                    editor.SetNop(call);
                }
            });
        execution.AddDetail("SetInstanceDefaults still restores each static default and calls SaveInstance, but assigns the existing object instead of deep-cloning it.");
        return execution.Applied($"{deepCloneCalls.Count} Force.DeepCloner.DeepClone call(s) in GameRunner.SetInstanceDefaults replaced with nop; defaults are assigned directly without LambdaExpression.Compile.");
    }
}
