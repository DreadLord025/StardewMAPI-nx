using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching.Passes;

/// <summary>
/// Pass 3: makes KeyboardInput.Initialize a no-op so the Win32 IME/window-proc hook (Imm32.dll/user32.dll
/// P/Invokes and Marshal.GetFunctionPointerForDelegate) never runs.
/// </summary>
internal sealed class DisableKeyboardDispatcherPass : IGamePatchPass
{
    private const string KeyboardInputType = "StardewValley.KeyboardInput";

    public GamePatchDefinition Definition { get; } = new(
        GamePatchCatalog.DisableKeyboardDispatcherId,
        "Disable the Win32 keyboard dispatcher hook",
        "Replaces StardewValley.KeyboardInput.Initialize(GameWindow) with ret so KeyboardDispatcher construction stays harmless and never creates a WndProc delegate, calls Marshal.GetFunctionPointerForDelegate, or P/Invokes Imm32.dll/user32.dll.",
        "StardewValley.KeyboardInput.Initialize(Microsoft.Xna.Framework.GameWindow)",
        GamePatchRisk.Low,
        "MonoGame/SDL text input remains available; the Win32 IME and window-procedure hook is not installed. Replace text input with the Switch on-screen keyboard (libnx swkbd) at runtime.");

    public GamePatchResult Execute(GamePatchExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ModuleDefinition module = execution.Module;
        TypeDefinition? keyboardInput = module.GetType(KeyboardInputType);
        if (keyboardInput is null)
        {
            return execution.Skipped($"Target type '{KeyboardInputType}' was not found in this assembly.");
        }

        List<MethodDefinition> candidates = keyboardInput.Methods
            .Where(method => method.Name == "Initialize")
            .ToList();
        if (candidates.Count == 0)
        {
            return execution.Skipped($"Target method '{KeyboardInputType}.Initialize(GameWindow)' was not found in this assembly.");
        }

        MethodDefinition? initialize = candidates.FirstOrDefault(method => method.IsStatic && method.Parameters.Count == 1);
        if (initialize is null)
        {
            return execution.Unsupported(
                $"KeyboardInput.Initialize has an unexpected signature; expected static void Initialize(GameWindow). Found: {string.Join(", ", candidates.Select(IlFormatting.MethodDisplayName))}.");
        }

        if (!initialize.HasBody
            || initialize.ReturnType.MetadataType != MetadataType.Void
            || initialize.Parameters[0].ParameterType.MetadataType == MetadataType.Void)
        {
            return execution.Unsupported("KeyboardInput.Initialize has an unexpected signature; expected static void Initialize(GameWindow).");
        }

        if (CecilMatch.IsRetOnly(initialize))
        {
            return execution.Skipped("Already patched: KeyboardInput.Initialize is a no-op (ret).");
        }

        execution.CommitEdit(
            initialize,
            "Replace KeyboardInput.Initialize(GameWindow) with ret (no WndProc delegate, Marshal.GetFunctionPointerForDelegate, SetWindowLong, ImmGetContext or Imm32.dll/user32.dll P/Invoke).",
            static editor => editor.ReplaceBodyWithRet());
        execution.AddDetail("KeyboardDispatcher construction remains harmless: initialized stays false and no Win32 window hook is installed.");
        return execution.Applied("KeyboardInput.Initialize is now a no-op (ret); the keyboard dispatcher no longer touches user32.dll/Imm32.dll or Marshal.GetFunctionPointerForDelegate at startup.");
    }
}
