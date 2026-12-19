namespace StardewMAPI.Nx.Patcher;

/// <summary>The Harmony patch kinds that the scanner recognises.</summary>
public enum PatchKind
{
    Prefix,
    Postfix,
    Transpiler,
    Finalizer,
}
