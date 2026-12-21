namespace StardewMAPI.Nx.Analyzer.Models;

/// <summary>One <c>GetApi&lt;T&gt;</c> call site found in a mod assembly.</summary>
public sealed record ApiProxyRequest
{
    /// <summary>Requested interface full name (metadata form for closed generic interfaces).</summary>
    public required string Interface { get; init; }

    /// <summary>Target mod UniqueID string argument, when it could be read from a literal/field.</summary>
    public string? TargetUniqueId { get; init; }

    /// <summary>Declaring type of the call site.</summary>
    public string? CallerType { get; init; }

    /// <summary>Calling method of the call site.</summary>
    public string? CallerMethod { get; init; }

    /// <summary>IL offset of the GetApi call in the calling method.</summary>
    public int IlOffset { get; init; }

    /// <summary>Simple name of the assembly that declares the interface, when known.</summary>
    public string? InterfaceAssembly { get; init; }

    /// <summary>True when the interface definition could be resolved (from the mod or its reference folder).</summary>
    public bool Resolved { get; init; }

    /// <summary>True when the resolved definition is an interface.</summary>
    public bool IsInterface { get; init; } = true;

    /// <summary>True when the resolved interface is public (SMAPI's GetApi&lt;T&gt; requires a public interface).</summary>
    public bool IsPublic { get; init; }

    /// <summary>True when the interface resolves to a public interface and a baked proxy can be generated.</summary>
    public bool ProxySupported => Resolved && IsInterface && IsPublic;
}
