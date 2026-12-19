namespace StardewMAPI.Nx.GamePatcher;

/// <summary>How risky a game patch pass is for game behaviour once applied.</summary>
public enum GamePatchRisk
{
    /// <summary>Removes a native or runtime-code path with no expected gameplay regression.</summary>
    Low,

    /// <summary>Changes a game subsystem (for example the SDK backend); single-player should work, other features may not.</summary>
    Medium,

    /// <summary>Changes startup or core game state; the eliminated feature (for example split-screen) becomes unavailable.</summary>
    High,
}
