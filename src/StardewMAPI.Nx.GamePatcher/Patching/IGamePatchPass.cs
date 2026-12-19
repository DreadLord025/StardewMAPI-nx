using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>
/// A single offline IL patch pass. A pass validates every target before it commits an edit, and returns
/// <see cref="GamePatchStatus.Skipped"/> when the target is absent or already patched and
/// <see cref="GamePatchStatus.Unsupported"/> when the target shape is not recognized.
/// </summary>
public interface IGamePatchPass
{
    /// <summary>Gets the static description of this pass.</summary>
    GamePatchDefinition Definition { get; }

    /// <summary>Runs the pass against <paramref name="execution"/> and returns its result.</summary>
    GamePatchResult Execute(GamePatchExecution execution);
}
