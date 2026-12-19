using StardewMAPI.Nx.Plugins.Abstractions;

namespace StardewMAPI.Nx.Plugins.SwitchSmapi;

public sealed class SwitchSmapiPlugin : IGameBuildPlugin
{
    public const string PluginId = "switch-smapi";
    public const string PluginDisplayName = "Switch-SMAPI Embedded Plugin";
    public const string PluginVersion = "0.1.0";
    public const string PluginDescription =
        "Consumes external/Switch-Smapi as an embedded plugin: SMAPI 4.5.2 compat API shims, Harmony/JSON dependencies and offline patch assets without Atmosphere exefs/subsdk9 injection.";

    private readonly SwitchSmapiAdapter _adapter;

    public SwitchSmapiPlugin()
        : this(new SwitchSmapiAdapter())
    {
    }

    public SwitchSmapiPlugin(SwitchSmapiAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        _adapter = adapter;
    }

    public string Id => PluginId;

    public string DisplayName => PluginDisplayName;

    public string Version => PluginVersion;

    public string Description => PluginDescription;

    /// <summary>Embedded consumption profile and migration notes for Switch-SMAPI.</summary>
    public SwitchSmapiEmbeddedConfig EmbeddedConfig => _adapter.EmbeddedConfig;

    public SwitchSmapiEmbeddedConfig GetEmbeddedConfig() => _adapter.EmbeddedConfig;

    public Task<PluginProbeResult> ProbeAsync(PluginProbeContext ctx, CancellationToken ct = default) =>
        _adapter.ProbeAsync(ctx, ct);

    public Task<IReadOnlyList<BuildContribution>> ContributeAsync(PluginBuildContext ctx, CancellationToken ct = default) =>
        _adapter.ContributeAsync(ctx, ct);
}
