namespace StardewMAPI.Nx.GamePatcher;

/// <summary>
/// Report produced by a multi-assembly directory scan or apply: the main game assembly plus every additional
/// target assembly declared by a pass (for example <c>Newtonsoft.Json.dll</c>).
/// </summary>
/// <param name="Operation">Either <c>scan</c> or <c>apply</c>.</param>
/// <param name="GameDirectory">Full path of the input game directory; it is never modified.</param>
/// <param name="OutputDirectory">Full path of the output directory for an apply, otherwise <see langword="null"/>.</param>
/// <param name="Assemblies">Per-assembly reports in deterministic order: the main game assembly first, then additional target assemblies in patch-catalog order.</param>
/// <param name="Warnings">Non-fatal diagnostics aggregated across assemblies plus set-level warnings.</param>
/// <param name="Errors">Fatal errors across all assemblies plus set-level errors; when non-empty at least one assembly could not be processed.</param>
/// <param name="Summary">Aggregate pass and assembly counts across the whole operation.</param>
public sealed record GamePatchSetReport(
    string Operation,
    string GameDirectory,
    string? OutputDirectory,
    IReadOnlyList<GameAssemblyPatchReport> Assemblies,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors,
    GamePatchSummary Summary)
{
    /// <summary>Gets whether the operation completed without any error.</summary>
    /// <remarks>This computed property is not serialized; check <see cref="Errors"/> in JSON consumers.</remarks>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Succeeded => Errors.Count == 0;
}
