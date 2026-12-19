using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 1: neutralises LocalMultiplayer dynamic-code initialization (AssemblyBuilder/DynamicMethod) and the
/// StaticVarHolderType activation that depends on it.
/// </summary>
internal sealed class DisableLocalMultiplayerInitPass : IGamePatchPass
{
    private const string LocalMultiplayerType = "StardewValley.LocalMultiplayer";
    private const string GameRunnerType = "StardewValley.GameRunner";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.DisableLocalMultiplayerInitId,
        "Disable LocalMultiplayer dynamic-code initialization",
        "Replaces StardewValley.LocalMultiplayer.Initialize() with a no-op (ret), nops its call in GameRunner..ctor, and replaces Activator.CreateInstance(LocalMultiplayer.StaticVarHolderType) with null while dropping the SetInstanceDefaults call in GameRunner.AddGameInstance so startup never runs AssemblyBuilder, DynamicMethod or Reflection.Emit code.",
        "StardewValley.LocalMultiplayer.Initialize(); call site in StardewValley.GameRunner..ctor(); StaticVarHolderType activation and SetInstanceDefaults call in StardewValley.GameRunner.AddGameInstance(PlayerIndex)",
        GamePatchRisk.High,
        "Single-player only. LocalMultiplayer static fields are never captured and StaticSave/StaticLoad must not be invoked; GameRunner.SaveInstance/LoadInstance still return early while gameInstances.Count == 1. Split-screen is unsupported.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? localMultiplayer = module.GetType(LocalMultiplayerType);
        TypeDefinition? gameRunner = module.GetType(GameRunnerType);
        if (localMultiplayer is null || gameRunner is null)
        {
            string missingType = localMultiplayer is null ? LocalMultiplayerType : GameRunnerType;
            return execution.Skipped($"Target type '{missingType}' was not found in this assembly.");
        }

        MethodDefinition? initialize = CecilMatch.FindMethod(localMultiplayer, "Initialize", static method => method.IsStatic && method.Parameters.Count == 0);
        MethodDefinition? constructor = CecilMatch.FindMethod(gameRunner, ".ctor", static method => !method.IsStatic && method.Parameters.Count == 0);
        MethodDefinition? addGameInstance = CecilMatch.FindMethod(gameRunner, "AddGameInstance", static method => !method.IsStatic && method.Parameters.Count == 1);
        if (initialize is null || constructor is null || addGameInstance is null)
        {
            var missing = new List<string>();
            if (initialize is null)
            {
                missing.Add("StardewValley.LocalMultiplayer.Initialize()");
            }

            if (constructor is null)
            {
                missing.Add("StardewValley.GameRunner..ctor()");
            }

            if (addGameInstance is null)
            {
                missing.Add("StardewValley.GameRunner.AddGameInstance(PlayerIndex)");
            }

            return execution.Skipped($"Target method(s) not found in this assembly: {string.Join(", ", missing)}.");
        }

        if (!initialize.HasBody || !constructor.HasBody || !addGameInstance.HasBody)
        {
            return execution.Unsupported("A target method of disable-local-multiplayer-init has no IL body.");
        }

        if (initialize.ReturnType.MetadataType != MetadataType.Void)
        {
            return execution.Unsupported($"'{IlFormatting.MethodDisplayName(initialize)}' has an unexpected return type; expected void.");
        }

        var initializeCalls = new List<Instruction>();
        foreach (Instruction instruction in constructor.Body.Instructions)
        {
            if (!CecilMatch.IsMethodCall(instruction, LocalMultiplayerType, "Initialize"))
            {
                continue;
            }

            if (instruction.OpCode.Code != Code.Call
                || instruction.Operand is not MethodReference callTarget
                || callTarget.Parameters.Count != 0)
            {
                return execution.Unsupported($"Unexpected call shape to LocalMultiplayer.Initialize in GameRunner..ctor ('{CecilMatch.Describe(instruction)}'); refusing to patch.");
            }

            initializeCalls.Add(instruction);
        }

        Mono.Collections.Generic.Collection<Instruction> addInstructions = addGameInstance.Body.Instructions;
        var holderActivations = new List<(Instruction TypeLoad, Instruction CreateInstance)>();
        var setDefaultsCalls = new List<Instruction>();
        for (int i = 0; i < addInstructions.Count; i++)
        {
            Instruction instruction = addInstructions[i];
            if (CecilMatch.IsStaticFieldLoad(instruction, LocalMultiplayerType, "StaticVarHolderType"))
            {
                int next = i + 1;
                while (next < addInstructions.Count && addInstructions[next].OpCode.Code == Code.Nop)
                {
                    next++;
                }

                if (next < addInstructions.Count
                    && addInstructions[next].OpCode.Code == Code.Call
                    && addInstructions[next].Operand is MethodReference createInstance
                    && createInstance.DeclaringType.FullName == "System.Activator"
                    && createInstance.Name == "CreateInstance"
                    && createInstance.Parameters.Count == 1)
                {
                    holderActivations.Add((instruction, addInstructions[next]));
                }
                else
                {
                    return execution.Unsupported(
                        $"Unexpected use of LocalMultiplayer.StaticVarHolderType in GameRunner.AddGameInstance (instruction #{i}: '{CecilMatch.Describe(instruction)}'); refusing to patch.");
                }
            }
            else if (CecilMatch.IsMethodCall(instruction, GameRunnerType, "SetInstanceDefaults"))
            {
                if (instruction.OpCode.Code != Code.Call)
                {
                    return execution.Unsupported($"Unexpected call shape to GameRunner.SetInstanceDefaults in AddGameInstance ('{CecilMatch.Describe(instruction)}'); refusing to patch.");
                }

                setDefaultsCalls.Add(instruction);
            }
        }

        bool initializeAlreadyPatched = CecilMatch.IsRetOnly(initialize);
        if (initializeAlreadyPatched && initializeCalls.Count == 0 && holderActivations.Count == 0 && setDefaultsCalls.Count == 0)
        {
            return execution.Skipped("Already patched: LocalMultiplayer.Initialize is a no-op and GameRunner no longer activates StaticVarHolderType or calls SetInstanceDefaults.");
        }

        if (!initializeAlreadyPatched)
        {
            execution.CommitEdit(
                initialize,
                "Replace LocalMultiplayer.Initialize() with ret (no static-field scan, no AssemblyBuilder/DynamicMethod generation).",
                static editor => editor.ReplaceBodyWithRet());
            execution.AddDetail("LocalMultiplayer.Initialize() is now a no-op (ret); StaticVarHolderType and StaticSave/StaticLoad stay null.");
        }

        if (initializeCalls.Count > 0)
        {
            execution.CommitEdit(
                constructor,
                "Nop the LocalMultiplayer.Initialize() call in GameRunner..ctor.",
                editor =>
                {
                    foreach (Instruction call in initializeCalls)
                    {
                        editor.SetNop(call);
                    }
                });
            execution.AddDetail("GameRunner..ctor no longer calls LocalMultiplayer.Initialize().");
        }

        if (holderActivations.Count > 0 || setDefaultsCalls.Count > 0)
        {
            execution.CommitEdit(
                addGameInstance,
                "Assign null to staticVarHolder instead of Activator.CreateInstance(LocalMultiplayer.StaticVarHolderType) and pop the SetInstanceDefaults argument in GameRunner.AddGameInstance.",
                editor =>
                {
                    foreach ((Instruction typeLoad, Instruction createInstance) in holderActivations)
                    {
                        editor.Set(typeLoad, OpCodes.Ldnull);
                        editor.SetNop(createInstance);
                    }

                    foreach (Instruction call in setDefaultsCalls)
                    {
                        editor.Set(call, OpCodes.Pop);
                    }
                });
            execution.AddDetail("GameRunner.AddGameInstance leaves staticVarHolder null and skips SetInstanceDefaults; LoadInstance/SaveInstance still return early while gameInstances.Count == 1.");
        }

        return execution.Applied("Startup no longer runs LocalMultiplayer dynamic-code generation (AssemblyBuilder/DynamicMethod) or activates LocalMultiplayer.StaticVarHolderType. Split-screen is unsupported.");
    }
}
