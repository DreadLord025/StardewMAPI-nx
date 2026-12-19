namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Machine-readable report produced by <see cref="GamePatcher.Scan"/> and <see cref="GamePatcher.Apply"/>.</summary>
/// <param name="Operation">Either <c>scan</c> or <c>apply</c>.</param>
/// <param name="Game">Identity of the input assembly, or <see langword="null"/> when it could not be read.</param>
/// <param name="Passes">Per-pass results in catalog order.</param>
/// <param name="Warnings">Non-fatal diagnostics.</param>
/// <param name="Errors">Fatal I/O, validation or apply errors; when non-empty no output assembly was produced or replaced.</param>
/// <param name="Output">Identity of the written output assembly for a successful apply, otherwise <see langword="null"/>.</param>
public sealed record GamePatchReport(
    string Operation,
    GameAssemblyInfo? Game,
    IReadOnlyList<GamePatchResult> Passes,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors,
    GamePatchOutput? Output);
