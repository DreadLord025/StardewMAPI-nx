using StardewModdingAPI;

namespace FixtureProviderMod;

/// <summary>A public API interface exposed by the provider mod.</summary>
public interface IProviderApi
{
    string Greet(string name);

    int Version { get; }
}

public sealed class ModApi : IProviderApi
{
    public string Greet(string name) => "Hello, " + name + "!";

    public int Version => 1;
}

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
    }

    public override object? GetApi() => new ModApi();
}
