namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Static description of a named game patch pass.</summary>
/// <param name="Id">Stable kebab-case identifier used on the command line and in reports.</param>
/// <param name="Title">Short human-readable title.</param>
/// <param name="Description">What the pass changes in the target assembly.</param>
/// <param name="Target">The types and methods the pass locates.</param>
/// <param name="Risk">How risky the edit is for game behaviour.</param>
/// <param name="Notes">Caveats and follow-up work for the pass.</param>
/// <param name="TargetAssembly">Simple name of the assembly this pass targets (for example <c>Newtonsoft.Json</c>), or <see langword="null"/> for the main game assembly (<c>Stardew Valley.dll</c>; in single-assembly operations, whichever assembly is passed).</param>
public sealed record GamePatchDefinition(
    string Id,
    string Title,
    string Description,
    string Target,
    GamePatchRisk Risk,
    string Notes,
    string? TargetAssembly = null);
