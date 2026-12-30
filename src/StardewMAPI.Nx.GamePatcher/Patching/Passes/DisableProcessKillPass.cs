using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 4: neutralises Process.GetCurrentProcess().Kill() in the GameRunner exit handler so the game can
/// shut down through MonoGame/host cleanup instead of terminating the process.
/// </summary>
internal sealed class DisableProcessKillPass : IGamePatchPass
{
    private const string GameRunnerType = "StardewValley.GameRunner";
    private const string ProcessType = "System.Diagnostics.Process";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.DisableProcessKillId,
        "Disable Process.Kill in the GameRunner exit handler",
        "Replaces the Process.GetCurrentProcess() and Process.Kill() calls in the compiler-generated GameRunner exit handler (Exiting lambda) with nop, so exiting runs the instance exit events and returns through the normal MonoGame shutdown path.",
        "StardewValley.GameRunner exit handler method containing System.Diagnostics.Process.GetCurrentProcess().Kill() (1.6.15: '<.ctor>b__11_1')",
        GamePatchRisk.Low,
        "The handler still calls ExecuteForInstances(instance => instance.exitEvent(...)) before returning. The host/launcher is responsible for final process teardown after Game.Run returns.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? gameRunner = module.GetType(GameRunnerType);
        if (gameRunner is null)
        {
            return execution.Skipped($"Target type '{GameRunnerType}' was not found in this assembly.");
        }

        var planned = new List<(MethodDefinition Method, Instruction GetCurrentProcess, Instruction Kill)>();
        foreach (MethodDefinition method in gameRunner.Methods)
        {
            if (!method.HasBody)
            {
                continue;
            }

            Mono.Collections.Generic.Collection<Instruction> instructions = method.Body.Instructions;
            for (int i = 0; i < instructions.Count; i++)
            {
                Instruction instruction = instructions[i];
                if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt)
                    || instruction.Operand is not MethodReference kill
                    || kill.DeclaringType.FullName != ProcessType
                    || kill.Name != "Kill"
                    || kill.Parameters.Count != 0)
                {
                    continue;
                }

                int previous = i - 1;
                while (previous >= 0 && instructions[previous].OpCode.Code == Code.Nop)
                {
                    previous--;
                }

                if (previous >= 0
                    && instructions[previous].OpCode.Code == Code.Call
                    && instructions[previous].Operand is MethodReference getCurrentProcess
                    && getCurrentProcess.DeclaringType.FullName == ProcessType
                    && getCurrentProcess.Name == "GetCurrentProcess"
                    && getCurrentProcess.Parameters.Count == 0)
                {
                    planned.Add((method, instructions[previous], instruction));
                }
                else
                {
                    return execution.Unsupported(
                        $"Unexpected Process.Kill() call shape in '{IlFormatting.MethodDisplayName(method)}' without a preceding Process.GetCurrentProcess() call; refusing to patch.");
                }
            }
        }

        if (planned.Count == 0)
        {
            if (GamePatchExecution.HasAppliedMarker(module, execution.Definition.Id))
            {
                return execution.Skipped("Already patched: this assembly carries the disable-process-kill marker and no Process.GetCurrentProcess().Kill() call remains in GameRunner.");
            }

            return execution.Unsupported("No Process.GetCurrentProcess().Kill() call was found in StardewValley.GameRunner methods (expected IL anchor absent, likely a different game version); refusing to report success without patching.");
        }

        foreach (IGrouping<MethodDefinition, (MethodDefinition Method, Instruction GetCurrentProcess, Instruction Kill)> group in planned.GroupBy(entry => entry.Method))
        {
            List<Instruction> instructionsToNop = group
                .SelectMany(entry => new[] { entry.GetCurrentProcess, entry.Kill })
                .ToList();
            execution.CommitEdit(
                group.Key,
                "Nop Process.GetCurrentProcess() and Process.Kill() in the GameRunner exit handler.",
                editor =>
                {
                    foreach (Instruction instruction in instructionsToNop)
                    {
                        editor.SetNop(instruction);
                    }
                });
            execution.AddDetail($"'{IlFormatting.MethodDisplayName(group.Key)}' now runs only ExecuteForInstances and returns; Process.Kill is no longer called.");
        }

        execution.MarkApplied();
        return execution.Applied($"{planned.Count} Process.GetCurrentProcess().Kill() call(s) in the GameRunner exit path replaced with nop; the exit handler lets Game.Run return normally.");
    }
}
