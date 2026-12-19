using StardewMAPI.Nx.Core;

namespace StardewMAPI.Nx.Baking.Internal;

/// <summary>Resolves the spec list to bake from either explicit mods or mod roots.</summary>
internal static class BakedModSetResolver
{
    public static IReadOnlyList<BakedModSpec> Resolve(BakingOptions options, List<BakingDiagnostic> diagnostics)
    {
        if (options.Mods.Count > 0)
        {
            if (options.ModRoots.Count > 0)
            {
                diagnostics.Add(Warning(
                    "MOD_ROOTS_IGNORED",
                    "Both Mods and ModRoots were specified; ModRoots are ignored and the explicit Mods list is used."));
            }

            return options.Mods.ToArray();
        }

        if (options.ModRoots.Count == 0)
        {
            diagnostics.Add(Error("NO_MODS", "At least one mod root (ModRoots) or explicit mod (Mods) is required."));
            return [];
        }

        ModDiscoveryResult discovery = ModDiscovery.Discover(options.ModRoots);
        foreach (string error in discovery.Errors)
            diagnostics.Add(Error("MOD_DISCOVERY", error));
        foreach (string warning in discovery.Warnings)
            diagnostics.Add(Warning("MOD_DISCOVERY", warning));
        if (discovery.Errors.Count > 0)
            return [];

        DependencyResolutionResult resolution = DependencyResolver.Resolve(discovery.Candidates);
        foreach (string error in resolution.Errors)
            diagnostics.Add(Error("MOD_RESOLUTION", error));
        foreach (string warning in resolution.Warnings)
            diagnostics.Add(Warning("MOD_RESOLUTION", warning));
        if (resolution.Errors.Count > 0)
            return [];

        if (resolution.LoadOrder.Count == 0)
        {
            diagnostics.Add(Warning("NO_MODS_FOUND", "No valid mods were found under the given mod roots."));
            return [];
        }

        return resolution.LoadOrder
            .Select(candidate => BakedModSpec.FromCandidate(candidate))
            .ToArray();
    }

    private static BakingDiagnostic Warning(string code, string message) => new()
    {
        Severity = BakingSeverity.Warning,
        Code = code,
        Message = message,
    };

    private static BakingDiagnostic Error(string code, string message) => new()
    {
        Severity = BakingSeverity.Error,
        Code = code,
        Message = message,
    };
}
