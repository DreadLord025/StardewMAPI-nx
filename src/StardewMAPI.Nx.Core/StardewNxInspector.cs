namespace StardewMAPI.Nx.Core;

/// <summary>
/// Immutable fluent facade that validates a game install, discovers and resolves mods, and returns a
/// combined <see cref="InspectionReport"/> or a <see cref="BuildPlan"/>. Every fluent method returns
/// a new inspector; the original instance is never modified.
/// </summary>
public sealed class StardewNxInspector
{
    private StardewNxInspector(BuildOptions options)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public BuildOptions Options { get; }

    public static StardewNxInspector Create() => new(new BuildOptions());

    public static StardewNxInspector Create(string? gamePath) => new(new BuildOptions { GamePath = gamePath });

    public static StardewNxInspector Create(BuildOptions options) => new(options);

    public StardewNxInspector WithOptions(BuildOptions options) => new(options);

    public StardewNxInspector Configure(Func<BuildOptions, BuildOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var updated = configure(Options);
        return new StardewNxInspector(
            updated ?? throw new InvalidOperationException("The configure callback must return BuildOptions."));
    }

    public StardewNxInspector WithGamePath(string? gamePath)
        => new(Options with { GamePath = gamePath });

    public StardewNxInspector WithModRoots(params string[] modRoots)
    {
        ArgumentNullException.ThrowIfNull(modRoots);
        return new(Options with { ModRoots = modRoots.ToArray() });
    }

    public StardewNxInspector WithModRoots(IEnumerable<string> modRoots)
    {
        ArgumentNullException.ThrowIfNull(modRoots);
        return new(Options with { ModRoots = modRoots.ToArray() });
    }

    public StardewNxInspector WithModRoot(string modRoot) => AddModRoot(modRoot);

    public StardewNxInspector AddModRoot(string modRoot)
    {
        ArgumentNullException.ThrowIfNull(modRoot);
        return new(Options with { ModRoots = [.. Options.ModRoots, modRoot] });
    }

    public StardewNxInspector AddModRoots(IEnumerable<string> modRoots)
    {
        ArgumentNullException.ThrowIfNull(modRoots);
        return new(Options with { ModRoots = [.. Options.ModRoots, .. modRoots] });
    }

    public StardewNxInspector WithOutputDirectory(string? outputDir)
        => new(Options with { OutputDir = outputDir });

    public StardewNxInspector WithRenderer(Renderer renderer)
        => new(Options with { Renderer = renderer });

    public StardewNxInspector WithSwitchDumpPath(string? switchDumpPath)
        => new(Options with { SwitchDumpPath = switchDumpPath });

    public StardewNxInspector WithDryRun(bool dryRun = true)
        => new(Options with { DryRun = dryRun });

    public GameValidationResult ValidateGame() => GameLocator.Validate(Options.GamePath);

    public Task<GameValidationResult> ValidateGameAsync(CancellationToken cancellationToken = default)
        => GameLocator.ValidateAsync(Options.GamePath, cancellationToken);

    public ModDiscoveryResult DiscoverMods() => ModDiscovery.Discover(Options.ModRoots);

    public Task<ModDiscoveryResult> DiscoverModsAsync(CancellationToken cancellationToken = default)
        => ModDiscovery.DiscoverAsync(Options.ModRoots, cancellationToken);

    public DependencyResolutionResult ResolveMods()
    {
        var discovery = DiscoverMods();
        return DependencyResolver.Resolve(discovery.Candidates);
    }

    public DependencyResolutionResult ResolveMods(ModDiscoveryResult discovery)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        return DependencyResolver.Resolve(discovery.Candidates);
    }

    public async Task<DependencyResolutionResult> ResolveModsAsync(CancellationToken cancellationToken = default)
    {
        var discovery = await DiscoverModsAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(() => DependencyResolver.Resolve(discovery.Candidates), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Validates the game, discovers mods, resolves dependencies, and returns a combined report.</summary>
    public InspectionReport Inspect()
    {
        var game = ValidateGame();
        var discovery = DiscoverMods();
        var resolution = DependencyResolver.Resolve(discovery.Candidates);
        var mods = ModSetReport.Create(resolution, discovery.Warnings, discovery.Errors);
        return new InspectionReport
        {
            Game = game,
            Mods = mods,
        };
    }

    public async Task<InspectionReport> InspectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var game = await ValidateGameAsync(cancellationToken).ConfigureAwait(false);
        var discovery = await DiscoverModsAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var resolution = await Task.Run(() => DependencyResolver.Resolve(discovery.Candidates), cancellationToken)
            .ConfigureAwait(false);
        var mods = ModSetReport.Create(resolution, discovery.Warnings, discovery.Errors);
        return new InspectionReport
        {
            Game = game,
            Mods = mods,
        };
    }

    public BuildPlan CreateBuildPlan() => CreateBuildPlan(Inspect());

    public async Task<BuildPlan> CreateBuildPlanAsync(CancellationToken cancellationToken = default)
    {
        var report = await InspectAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return CreateBuildPlan(report);
    }

    public BuildPlan CreateBuildPlan(InspectionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var warnings = report.Warnings.ToList();
        var errors = report.Errors.ToList();

        string? outputDir = null;
        if (string.IsNullOrWhiteSpace(Options.OutputDir))
        {
            errors.Add("Output directory is required to create a build plan.");
        }
        else if (!PathUtilities.TryNormalize(Options.OutputDir, out outputDir))
        {
            errors.Add($"Output directory path is invalid: '{Options.OutputDir}'.");
        }

        string? switchDumpPath = null;
        if (!string.IsNullOrWhiteSpace(Options.SwitchDumpPath) &&
            !PathUtilities.TryNormalize(Options.SwitchDumpPath, out switchDumpPath))
        {
            errors.Add($"Switch dump path is invalid: '{Options.SwitchDumpPath}'.");
        }

        var planLoadOrder = report.Mods.LoadOrder
            .Select((mod, index) => new PlannedMod
            {
                LoadIndex = index,
                UniqueID = mod.UniqueID,
                Name = mod.Name,
                Version = mod.Version,
                Kind = mod.Kind,
                Directory = mod.Directory,
                DllPath = mod.DllPath,
            })
            .ToArray();

        var gamePath = report.Game.Game?.GamePath;
        if (gamePath is null && PathUtilities.TryNormalize(Options.GamePath, out var normalizedGamePath))
        {
            gamePath = normalizedGamePath;
        }

        return new BuildPlan
        {
            Options = Options,
            Game = report.Game.Game,
            GamePath = gamePath,
            OutputDir = outputDir,
            Renderer = Options.Renderer,
            SwitchDumpPath = switchDumpPath,
            DryRun = Options.DryRun,
            ModLoadOrder = planLoadOrder,
            Warnings = warnings,
            Errors = errors,
        };
    }
}
