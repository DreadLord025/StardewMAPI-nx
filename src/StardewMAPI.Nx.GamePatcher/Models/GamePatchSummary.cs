namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Aggregate pass and assembly counts across a multi-assembly directory operation.</summary>
/// <param name="AssembliesTargeted">Number of target assembly slots processed (main game assembly plus additional target assemblies relevant to the selected passes).</param>
/// <param name="AssembliesPresent">Number of target assemblies found in the input directory.</param>
/// <param name="AssembliesWritten">Number of assemblies written to the output directory (apply only; zero for scan or on failure).</param>
/// <param name="PassesAvailable">Number of passes reported <see cref="GamePatchStatus.Available"/> (scan only).</param>
/// <param name="PassesApplied">Number of passes applied successfully (apply only).</param>
/// <param name="PassesSkipped">Number of passes skipped because the target was absent, already patched or not applicable.</param>
/// <param name="PassesUnsupported">Number of passes whose target shape was not recognized.</param>
public sealed record GamePatchSummary(
    int AssembliesTargeted,
    int AssembliesPresent,
    int AssembliesWritten,
    int PassesAvailable,
    int PassesApplied,
    int PassesSkipped,
    int PassesUnsupported);
