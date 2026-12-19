namespace StardewMAPI.Nx.GamePatcher;

/// <summary>Outcome of a game patch pass for a single assembly.</summary>
public enum GamePatchStatus
{
    /// <summary>The pass can be applied to this assembly (reported by <see cref="GamePatcher.Scan"/>).</summary>
    Available,

    /// <summary>The pass edited the assembly and every edit passed IL verification.</summary>
    Applied,

    /// <summary>The target is absent from this assembly version or already patched; nothing was changed.</summary>
    Skipped,

    /// <summary>The target exists but its shape is not recognized or cannot be patched safely; nothing was changed.</summary>
    Unsupported,
}
