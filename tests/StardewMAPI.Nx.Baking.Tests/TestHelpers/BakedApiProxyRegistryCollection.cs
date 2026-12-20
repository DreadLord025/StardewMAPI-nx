using Xunit;

namespace StardewMAPI.Nx.Baking.Tests;

/// <summary>Serializes tests that touch the process-wide <c>StardewModdingAPI.Hosting.BakedApiProxyRegistry</c> stub state.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class BakedApiProxyRegistryCollection
{
    public const string Name = "BakedApiProxyRegistry";
}
