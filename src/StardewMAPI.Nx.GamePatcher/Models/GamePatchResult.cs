namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Result of running one game patch pass against an assembly.</summary>
/// <param name="Id">Pass identifier from <see cref="GamePatchDefinition.Id"/>.</param>
/// <param name="Title">Pass title.</param>
/// <param name="Status">Outcome: <see cref="GamePatchStatus.Available"/>, <see cref="GamePatchStatus.Applied"/>, <see cref="GamePatchStatus.Skipped"/> or <see cref="GamePatchStatus.Unsupported"/>.</param>
/// <param name="Reason">Why the pass was applied, skipped or unsupported.</param>
/// <param name="Changes">Verified method edits committed by the pass (empty unless applied).</param>
/// <param name="Details">Additional notes recorded by the pass.</param>
public sealed record GamePatchResult(
    string Id,
    string Title,
    GamePatchStatus Status,
    string Reason,
    IReadOnlyList<GamePatchChange> Changes,
    IReadOnlyList<string> Details);
