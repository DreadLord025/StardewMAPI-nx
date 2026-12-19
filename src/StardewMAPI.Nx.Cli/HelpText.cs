namespace StardewMAPI.Nx.Cli;

internal static class HelpText
{
    public static string General =>
        $"""
        {CliInfo.Name} {CliInfo.Version} - {CliInfo.Description}

        Usage:
          {CliInfo.Name} <command> [options]
          {CliInfo.Name} --help
          {CliInfo.Name} --version

        Commands:
          doctor                     Check .NET, Docker, WSL, the Switch-Smapi submodule and an optional game path
          game inspect               Validate a Stardew Valley install and scan mod manifests
          inspect                    Alias for 'game inspect'
          mods inspect               Scan mod directories for manifest.json files and counts
          plugin list                List built-in build plugins (alias: plugins list)
          plugin probe [id]          Probe plugin readiness, versions and required artifacts (alias: plugins probe)
          plan                       Build a read-only build plan from plugin contributions
          build                      Generate build-plan.json, stage script placeholders and the output skeleton
          version                    Show CLI, runtime and plugin versions
          help [command]             Show general or command help

        Common options:
          --game <dir>, --path <dir>   Reference Stardew Valley install directory
          --mods <dir>                 Mod root directory (repeatable; alias: --mods-dir)
          --output <dir>, -o <dir>     Workspace/output directory (default: stardewmapi-workspace)
          --renderer <vulkan|gl>       Renderer backend (default: vulkan)
          --switch-smapi-root <dir>    Override external/Switch-Smapi location
          --switch-smapi-bin <dir>     Directory with prebuilt Switch-SMAPI assemblies
          --dry-run                    Print planned work without writing files
          --json                       Emit structured JSON on stdout
          --no-color                   Disable ANSI colors
          --verbose                    Show plugin logs and extra details
          -h, --help                   Show help (also per command)
          -V, --version                Show version

        Environment:
          STARDEWMAPI_NX_ROOT            Override repository root discovery
          STARDEWMAPI_SWITCH_SMAPI_ROOT  Override Switch-Smapi root discovery
          NO_COLOR                       Disable ANSI colors

        Examples:
          {CliInfo.Name} doctor --game "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
          {CliInfo.Name} game inspect --path ./StardewValley --mods ./Mods --json
          {CliInfo.Name} plugin probe switch-smapi --switch-smapi-bin ./sdk
          {CliInfo.Name} plan --game ./StardewValley --mods ./Mods --renderer vulkan --json
          {CliInfo.Name} build --game ./StardewValley --mods ./Mods --output ./stardewmapi-workspace --dry-run
        """;

    public static string ForTopic(string? topic)
    {
        var normalized = NormalizeTopic(topic);
        return normalized switch
        {
            "doctor" => Doctor,
            "game-inspect" => GameInspect,
            "mods-inspect" => ModsInspect,
            "plugin" => Plugin,
            "plugin-list" => PluginList,
            "plugin-probe" => PluginProbe,
            "plan" => Plan,
            "build" => Build,
            "version" => Version,
            "help" => General,
            _ => General,
        };
    }

    private static string? NormalizeTopic(string? topic)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            return null;
        }

        var cleaned = string.Join(' ', topic.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return cleaned switch
        {
            "game inspect" or "game-inspect" or "inspect" or "game" => "game-inspect",
            "mods inspect" or "mods-inspect" or "mods scan" or "mods validate" or "mods list" or "mods" => "mods-inspect",
            "plugin" or "plugins" => "plugin",
            "plugin list" or "plugins list" or "plugin-list" or "plugins-list" => "plugin-list",
            "plugin probe" or "plugins probe" or "plugin-probe" or "plugins-probe" or "probe" => "plugin-probe",
            _ => cleaned,
        };
    }

    private const string Doctor =
        $"""
        {CliInfo.Name} doctor [options]

        Checks the host toolchain and workspace. Prints a PASS/WARN/FAIL table; WARN
        entries are optional tooling, FAIL entries require attention (exit code 1).

        Options:
          --game <dir>, --path <dir>    Optional Stardew Valley directory to validate
          --mods <dir>                  Optional mod root to scan (repeatable)
          --switch-smapi-root <dir>     Override external/Switch-Smapi location
          --switch-smapi-bin <dir>      Also check prebuilt assemblies in this directory
          --json                        Emit JSON instead of the table
          --no-color                    Disable ANSI colors
          --verbose                     Show plugin logs
        """;

    private const string GameInspect =
        $"""
        {CliInfo.Name} game inspect --path <dir> [--mods <dir> ...] [options]
        {CliInfo.Name} inspect --path <dir> [--mods <dir> ...] [options]

        Validates that the directory contains Stardew Valley.dll and Content/, reports
        file checks and version metadata, and scans mod roots for manifest.json files.
        If no --mods is supplied, <game>/Mods is scanned when it exists.

        Options:
          --path <dir>, --game <dir>    Game directory (or pass it as a positional argument)
          --mods <dir>                  Mod root directory (repeatable)
          --json                        Emit JSON
          --no-color                    Disable ANSI colors
          --verbose                     Verbose output
        """;

    private const string ModsInspect =
        $"""
        {CliInfo.Name} mods inspect --path <dir> [--path <dir> ...] [options]

        Scans each mod root for immediate mod folders and manifest.json files, parses
        Name/Version/UniqueID/EntryDll/Dependencies when possible, and reports counts.
        A directory passed directly with its own manifest.json is treated as one mod.

        Options:
          --path <dir>, --mods <dir>    Mod root directory (repeatable; positionals also accepted)
          --json                        Emit JSON
          --no-color                    Disable ANSI colors
          --verbose                     Verbose output
        """;

    private const string Plugin =
        $"""
        {CliInfo.Name} plugin <list|probe> [options]

        Subcommands:
          list                          List built-in build plugins and metadata
          probe [id]                    Probe one plugin (or all when id is omitted)

        Run '{CliInfo.Name} plugin list --help' or '{CliInfo.Name} plugin probe --help' for details.
        """;

    private const string PluginList =
        $"""
        {CliInfo.Name} plugin list [options]
        {CliInfo.Name} plugins list [options]

        Lists the built-in plugins loaded by the CLI (no dynamic assembly loading).

        Options:
          --json                        Emit JSON
          --no-color                    Disable ANSI colors
        """;

    private const string PluginProbe =
        $"""
        {CliInfo.Name} plugin probe [id] [options]
        {CliInfo.Name} plugins probe [id] [options]

        Probes plugin readiness, detected Switch-Smapi/upstream SMAPI versions, the
        required artifact list (locations and sizes when built), warnings and errors.
        The plugin id may be positional or passed with --plugin/--id.

        Options:
          --plugin <id>, --id <id>      Plugin id to probe (default: all plugins)
          --game <dir>, --path <dir>    Game directory for context
          --mods <dir>                  Mod root directory for context (repeatable)
          --output <dir>, -o <dir>      Output directory for context (default: stardewmapi-workspace)
          --renderer <vulkan|gl>        Renderer backend (default: vulkan)
          --switch-smapi-root <dir>     Override external/Switch-Smapi location
          --switch-smapi-bin <dir>      Directory with prebuilt Switch-SMAPI assemblies
          --json                        Emit JSON (includes logs and EmbeddedPluginMode notes)
          --no-color                    Disable ANSI colors
          --verbose                     Show plugin logs
        """;

    private const string Plan =
        $"""
        {CliInfo.Name} plan [--game <dir>] [--mods <dir> ...] [--output <dir>] [options]

        Builds a read-only build plan from plugin probes and contributions. Prints a
        summary (or the full plan JSON with --json). Does not write any files.

        Options:
          --game <dir>, --path <dir>    Stardew Valley directory to validate
          --mods <dir>                  Mod root directory (repeatable)
          --output <dir>, -o <dir>      Target workspace directory used in the plan (default: stardewmapi-workspace)
          --renderer <vulkan|gl>        Renderer backend (default: vulkan)
          --switch-smapi-root <dir>     Override external/Switch-Smapi location
          --switch-smapi-bin <dir>      Directory with prebuilt Switch-SMAPI assemblies
          --dry-run                     Mark the plan as dry-run (plan is read-only regardless)
          --json                        Emit the build plan JSON
          --no-color                    Disable ANSI colors
          --verbose                     Show plugin logs
        """;

    private const string Build =
        $"""
        {CliInfo.Name} build [--game <dir>] [--mods <dir> ...] [--output <dir>] [options]

        Probes plugins, collects build contributions and writes:
          - <output>/build-plan.json
          - <output>/stages/<prepare|patch|aot|link|package>.sh placeholders
          - <output>/switch-smapi/* copied/generated compat assets and embedded config
        With --dry-run nothing is written; the plan and planned writes are printed.
        External tools/MSBuild invocations are recorded in the plan and stage scripts,
        not executed yet.

        Options:
          --game <dir>, --path <dir>    Stardew Valley directory to validate
          --mods <dir>                  Mod root directory (repeatable)
          --output <dir>, -o <dir>      Workspace/output directory (default: stardewmapi-workspace)
          --renderer <vulkan|gl>        Renderer backend (default: vulkan)
          --switch-smapi-root <dir>     Override external/Switch-Smapi location
          --switch-smapi-bin <dir>      Directory with prebuilt Switch-SMAPI assemblies
          --dry-run                     Print planned work without creating files
          --json                        Emit a JSON build result (includes the plan and write report)
          --no-color                    Disable ANSI colors
          --verbose                     Show plugin logs
        """;

    private const string Version =
        $"""
        {CliInfo.Name} version [options]

        Shows the CLI version, .NET runtime, OS/architecture and built-in plugin versions.

        Options:
          --json                        Emit JSON
          --no-color                    Disable ANSI colors
        """;
}
