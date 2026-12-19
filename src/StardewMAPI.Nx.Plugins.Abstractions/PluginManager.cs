namespace StardewMAPI.Nx.Plugins.Abstractions;

/// <summary>
/// Registry for the built-in plugin set. There is intentionally no dynamic
/// assembly loading: hosts construct a manager with known plugin instances.
/// </summary>
public sealed class PluginManager
{
    private readonly IReadOnlyList<IGameBuildPlugin> _plugins;
    private readonly Dictionary<string, IGameBuildPlugin> _byId;

    public PluginManager(IEnumerable<IGameBuildPlugin> plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);

        var list = new List<IGameBuildPlugin>();
        var byId = new Dictionary<string, IGameBuildPlugin>(StringComparer.OrdinalIgnoreCase);
        foreach (var plugin in plugins)
        {
            ArgumentNullException.ThrowIfNull(plugin);
            if (string.IsNullOrWhiteSpace(plugin.Id))
            {
                throw new ArgumentException("Plugin id must not be empty.", nameof(plugins));
            }

            if (!byId.TryAdd(plugin.Id, plugin))
            {
                throw new ArgumentException($"Duplicate plugin id '{plugin.Id}'.", nameof(plugins));
            }

            list.Add(plugin);
        }

        _plugins = list.AsReadOnly();
        _byId = byId;
    }

    public IReadOnlyList<IGameBuildPlugin> Plugins => _plugins;

    public IReadOnlyList<PluginDescriptor> Describe() =>
        _plugins
            .Select(static plugin => new PluginDescriptor
            {
                Id = plugin.Id,
                DisplayName = plugin.DisplayName,
                Version = plugin.Version,
                Description = plugin.Description,
            })
            .ToArray();

    public IGameBuildPlugin? Find(string id) =>
        string.IsNullOrWhiteSpace(id) ? null : _byId.GetValueOrDefault(id);

    public async Task<Result<PluginProbeResult>> ProbeAsync(
        string pluginId,
        PluginProbeContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var plugin = Find(pluginId);
        if (plugin is null)
        {
            var known = string.Join(", ", _plugins.Select(static item => item.Id));
            return Result<PluginProbeResult>.Fail($"Unknown plugin '{pluginId}'. Known plugins: {known}.");
        }

        return Result<PluginProbeResult>.Ok(await ProbeOneAsync(plugin, context, ct).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<PluginProbeResult>> ProbeAllAsync(
        PluginProbeContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var results = new List<PluginProbeResult>(_plugins.Count);
        foreach (var plugin in _plugins)
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await ProbeOneAsync(plugin, context, ct).ConfigureAwait(false));
        }

        return results;
    }

    public async Task<IReadOnlyList<BuildContribution>> ContributeAllAsync(
        PluginBuildContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var contributions = new List<BuildContribution>();
        foreach (var plugin in _plugins)
        {
            ct.ThrowIfCancellationRequested();
            contributions.AddRange(await ContributeOneAsync(plugin, context, ct).ConfigureAwait(false));
        }

        return contributions;
    }

    private static async Task<PluginProbeResult> ProbeOneAsync(
        IGameBuildPlugin plugin,
        PluginProbeContext context,
        CancellationToken ct)
    {
        try
        {
            var result = await plugin.ProbeAsync(context, ct).ConfigureAwait(false);
            return result ?? FailureProbe(plugin, "Plugin returned a null probe result.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            context.Logger.LogError($"Plugin '{plugin.Id}' probe failed: {ex.Message}");
            return FailureProbe(plugin, ex.Message);
        }
    }

    private static PluginProbeResult FailureProbe(IGameBuildPlugin plugin, string message) =>
        new()
        {
            PluginId = plugin.Id,
            DisplayName = plugin.DisplayName,
            PluginVersion = plugin.Version,
            Status = ProbeStatus.Unavailable,
            Errors = [PluginWarning.Error("PLUGIN_PROBE_FAILED", message)],
        };

    private static async Task<IReadOnlyList<BuildContribution>> ContributeOneAsync(
        IGameBuildPlugin plugin,
        PluginBuildContext context,
        CancellationToken ct)
    {
        try
        {
            var contributions = await plugin.ContributeAsync(context, ct).ConfigureAwait(false);
            return contributions ?? [];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            context.Logger.LogError($"Plugin '{plugin.Id}' contribution failed: {ex.Message}");
            return
            [
                new BuildContribution
                {
                    Id = $"{plugin.Id}.error",
                    PluginId = plugin.Id,
                    Title = "Plugin contribution failed",
                    Description = ex.Message,
                    Stage = BuildStage.Prepare,
                    Warnings = [PluginWarning.Error("PLUGIN_CONTRIBUTION_FAILED", ex.Message)],
                },
            ];
        }
    }
}
