using StardewMAPI.Nx.Plugins.Abstractions;
using StardewMAPI.Nx.Plugins.SwitchSmapi;

namespace StardewMAPI.Nx.Cli;

internal static class BuiltInPlugins
{
    public static PluginManager CreateManager() => new([new SwitchSmapiPlugin()]);
}

internal sealed record CommandPaths(
    string? RepositoryRoot,
    string OutputDir,
    string Workdir,
    IReadOnlyList<string> ModsRoots,
    GameInspection? Game);

internal static class CommandSupport
{
    public const string DefaultOutputDirectory = "stardewmapi-workspace";
    public const string DefaultWorkdirName = "stardewmapi-nx";
    public const string WorkdirEnvironmentVariable = "STARDEWMAPI_NX_WORKDIR";

    public static CommandPaths ResolvePaths(CommandOptions options, bool inspectGame)
    {
        var repositoryRoot = RepoLocator.FindRepositoryRoot();
        var workdir = ResolveWorkdir(options.Workdir);
        var outputDir = ResolveOutputDir(options.OutputDir, workdir);
        var game = inspectGame || options.GamePath is not null
            ? GameInspector.Inspect(options.GamePath)
            : null;
        var modsRoots = ResolveModsRoots(options.ModsPaths, game);
        return new CommandPaths(repositoryRoot, outputDir, workdir, modsRoots, game);
    }

    public static string ResolveWorkdir(string? workdir)
    {
        if (!string.IsNullOrWhiteSpace(workdir))
        {
            return RepoLocator.TryGetFullPath(workdir) ?? workdir.Trim();
        }

        var environmentWorkdir = Environment.GetEnvironmentVariable(WorkdirEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environmentWorkdir))
        {
            return RepoLocator.TryGetFullPath(environmentWorkdir) ?? environmentWorkdir.Trim();
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetEnvironmentVariable("HOME");
        }

        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.CurrentDirectory;
        }

        var defaultPath = Path.Combine(home, ".cache", DefaultWorkdirName);
        return RepoLocator.TryGetFullPath(defaultPath) ?? defaultPath;
    }

    public static string? ResolveOptionalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        return RepoLocator.TryGetFullPath(path) ?? path.Trim();
    }

    public static string ResolveOutputDir(string? outputDir, string? workdir = null)
    {
        if (string.IsNullOrWhiteSpace(outputDir))
        {
            // STARDEWMAPI_NX_OUT_DIR is documented for NSP output and build/plan; honor it for
            // all output kinds, then default to <workdir>/dist outside the repository.
            var environmentOutput = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_OUT_DIR");
            if (!string.IsNullOrWhiteSpace(environmentOutput))
            {
                return RepoLocator.TryGetFullPath(environmentOutput) ?? environmentOutput.Trim();
            }

            if (!string.IsNullOrWhiteSpace(workdir))
            {
                var defaultUnderWorkdir = Path.Combine(workdir, "dist");
                return RepoLocator.TryGetFullPath(defaultUnderWorkdir) ?? defaultUnderWorkdir;
            }

            var defaultPath = RepoLocator.TryGetFullPath(DefaultOutputDirectory);
            if (defaultPath is not null)
            {
                return defaultPath;
            }

            return Path.Combine(Environment.CurrentDirectory, DefaultOutputDirectory);
        }

        return RepoLocator.TryGetFullPath(outputDir) ?? outputDir.Trim();
    }

    public static IReadOnlyList<string> ResolveModsRoots(IReadOnlyList<string> requested, GameInspection? game)
    {
        var result = new List<string>();
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);

        void Add(string path)
        {
            if (seen.Add(path))
            {
                result.Add(path);
            }
        }

        if (requested.Count > 0)
        {
            foreach (var raw in requested)
            {
                Add(RepoLocator.TryGetFullPath(raw) ?? raw.Trim());
            }

            return result;
        }

        var defaultMods = game is not null ? GameInspector.FindDefaultModsDirectory(game) : null;
        if (defaultMods is not null)
        {
            Add(defaultMods);
        }

        return result;
    }

    public static PluginProbeContext CreateProbeContext(
        CommandOptions options,
        CommandPaths paths,
        string outputDir,
        ILogger logger) =>
        new()
        {
            GamePath = paths.Game?.ResolvedPath ?? options.GamePath,
            ModsRoots = paths.ModsRoots,
            OutputDir = outputDir,
            Renderer = options.Renderer,
            SwitchSmapiRoot = options.SwitchSmapiRoot,
            SwitchSmapiBinDir = options.SwitchSmapiBinDir,
            DryRun = options.DryRun,
            Logger = logger,
            RepositoryRoot = paths.RepositoryRoot,
            WorkingDirectory = Environment.CurrentDirectory,
        };

    public static PluginBuildContext CreateBuildContext(
        CommandOptions options,
        CommandPaths paths,
        string outputDir,
        ILogger logger) =>
        new()
        {
            GamePath = paths.Game?.ResolvedPath ?? options.GamePath,
            ModsRoots = paths.ModsRoots,
            OutputDir = outputDir,
            Renderer = options.Renderer,
            SwitchSmapiRoot = options.SwitchSmapiRoot,
            SwitchSmapiBinDir = options.SwitchSmapiBinDir,
            DryRun = options.DryRun,
            Logger = logger,
            RepositoryRoot = paths.RepositoryRoot,
            WorkingDirectory = Environment.CurrentDirectory,
        };
}
