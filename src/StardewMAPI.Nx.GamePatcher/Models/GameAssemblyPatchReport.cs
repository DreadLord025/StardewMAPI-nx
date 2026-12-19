namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Report for one target assembly inside a multi-assembly directory scan or apply.</summary>
/// <param name="TargetAssembly">Simple name of the target assembly slot (<c>Stardew Valley</c> for the main game assembly).</param>
/// <param name="AssemblyPath">Full path of the target assembly file that was found, or <see langword="null"/> when the target assembly is not present.</param>
/// <param name="Present">Whether the target assembly file was found in the game directory.</param>
/// <param name="Report">Assembly-level scan or apply report; for an absent target every pass is recorded as skipped.</param>
public sealed record GameAssemblyPatchReport(
    string TargetAssembly,
    string? AssemblyPath,
    bool Present,
    GamePatchReport Report);
