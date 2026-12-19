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
          doctor                     Check .NET, Docker, WSL, the Switch-Smapi submodule, NeXium/scripts/NROs and an optional game path
          game inspect               Validate a Stardew Valley install and scan mod manifests
          inspect                    Alias for 'game inspect'
          mods inspect               Scan mod directories for manifest.json files and counts
          mods validate              Validate mods, dependency graph, load order and compatibility
          analyze                    Statically analyze mod assemblies for AOT compatibility
          plugin list                List built-in build plugins (alias: plugins list)
          plugin probe [id]          Probe plugin readiness, versions and required artifacts (alias: plugins probe)
          plan                       Build a read-only build plan from plugin contributions, mods and analysis
          build                      Generate build-plan.json, stage script wrappers (scripts/stage_*.sh) and the output skeleton
          version                    Show CLI, runtime, Core/Analyzer and plugin versions
          help [command]             Show general or command help

        Common options:
          --game <dir>, --path <dir>   Reference Stardew Valley install directory
          --mods <dir>                 Mod root directory (repeatable; alias: --mods-dir)
          --assembly <path>            Direct mod DLL path for 'analyze' (repeatable)
          --output <dir>, -o <dir>     Workspace/output directory (default: stardewmapi-workspace)
          --workdir <dir>              Build work/cache directory for stage scripts (default: ~/.cache/stardewmapi-nx)
          --overlay <dir>              Switch assets overlay passed to scripts/stage_prepare.sh
          --allow-missing-overlay      Continue prepare without an overlay (forwarded to scripts/stage_prepare.sh)
          --zip                        Also build the SD-card zip in scripts/stage_package.sh
          --emulator <path>            NeXium emulator executable checked by 'doctor'
          --renderer <vulkan|gl>       Renderer backend (default: vulkan)
          --switch-smapi-root <dir>    Override external/Switch-Smapi location
          --switch-smapi-bin <dir>     Directory with prebuilt Switch-SMAPI assemblies
          --skip-analyze               Skip static assembly analysis ('mods validate')
          --dry-run                    Print planned work without writing files
          --json [<file>]              Emit structured JSON (optionally to <file>; '-' = stdout)
          --no-color                   Disable ANSI colors
          --verbose                    Show plugin logs, extra details and informational analyzer issues
          -h, --help                   Show help (also per command)
          -V, --version                Show version

        Environment:
          STARDEWMAPI_NX_ROOT            Override repository root discovery
          STARDEWMAPI_NX_WORKDIR         Default build work directory (default: ~/.cache/stardewmapi-nx)
          STARDEWMAPI_NX_REPO_ROOT       Repository root used by generated stages/*.sh wrappers
          STARDEWMAPI_SWITCH_SMAPI_ROOT  Override Switch-Smapi root discovery
          NEXIUM_PATH                    NeXium emulator executable checked by 'doctor'
          NO_COLOR                       Disable ANSI colors

        Examples:
          {CliInfo.Name} doctor --game "C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
          {CliInfo.Name} game inspect --path ./StardewValley --mods ./Mods --json
          {CliInfo.Name} mods validate --mods ./Mods --json -
          {CliInfo.Name} analyze --mods ./Mods --verbose
          {CliInfo.Name} plugin probe switch-smapi --switch-smapi-bin ./sdk
          {CliInfo.Name} plan --game ./StardewValley --mods ./Mods --renderer vulkan --json
          {CliInfo.Name} build --game ./StardewValley --mods ./Mods --output ./stardewmapi-workspace --workdir ./work --dry-run
        """;

    public static string ForTopic(string? topic)
    {
        var normalized = NormalizeTopic(topic);
        return normalized switch
        {
            "doctor" => Doctor,
            "game-inspect" => GameInspect,
            "mods-inspect" => ModsInspect,
            "mods-validate" => ModsValidate,
            "analyze" => Analyze,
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
            "mods validate" or "mods-validate" or "validate" => "mods-validate",
            "mods inspect" or "mods-inspect" or "mods scan" or "mods list" or "mods" => "mods-inspect",
            "analyze" or "analysis" => "analyze",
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
        Read-only informational checks (ok/warn/skipped, never fatal): NeXium emulator
        (--emulator, NEXIUM_PATH or default path), repo scripts/stage_*.sh present,
        native/hello/out/hello.nro and native/vk-smoke/out/vk-smoke.nro, tools/mtp-tool,
        and Docker image presence for stardewmapi-nx-toolchain:20260219-rel3 and
        devkitpro/devkita64:latest (only when docker is on PATH, 5 s timeout each).

        Options:
          --game <dir>, --path <dir>    Optional Stardew Valley directory to validate
          --mods <dir>                  Optional mod root to scan (repeatable)
          --switch-smapi-root <dir>     Override external/Switch-Smapi location
          --switch-smapi-bin <dir>      Also check prebuilt assemblies in this directory
          --emulator <path>             NeXium emulator executable (default: NEXIUM_PATH or built-in path)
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

    private const string ModsValidate =
        $"""
        {CliInfo.Name} mods validate --mods <dir> [--mods <dir> ...] [options]

        Discovers mods under the supplied roots, parses manifests and resolves dependencies
        (required/optional dependencies, minimum versions, cycles, duplicates, invalid
        manifests) using the Core resolver. Reports loaded/skipped mods, dependency errors,
        warnings and counts. Unless --skip-analyze is given, loaded EntryDll assemblies are
        also analyzed for AOT compatibility and summarized.

        Options:
          --mods <dir>                  Mod root directory (repeatable; alias: --mods-dir)
          --game <dir>                  Optional game directory to validate as well
          --skip-analyze                Skip static assembly analysis
          --json [<file>]               Emit JSON to stdout (or '-' for stdout) or write it to <file>
          --no-color                    Disable ANSI colors
          --verbose                     Include informational analyzer issues and extra details

        Exit codes:
          0  No dependency, manifest or game errors
          1  Dependency errors, invalid manifests, invalid game path or I/O errors
          2  Invalid command line
        """;

    private const string Analyze =
        $"""
        {CliInfo.Name} analyze --mods <dir> [--mods <dir> ...] [options]
        {CliInfo.Name} analyze --assembly <path> [...] [options]
        {CliInfo.Name} analyze -- <path.dll> [...]

        Scans discovered mods' EntryDll assemblies and/or directly supplied DLL paths with
        the static Analyzer. Reports per-assembly compatibility (Green/Amber/Red/Unknown),
        Harmony attribute patches, dynamic Harmony calls, Reflection.Emit, P/Invoke imports,
        unsupported APIs and issue summaries. Informational issues are excluded unless
        --verbose is passed.

        Options:
          --mods <dir>                  Mod root directory (repeatable; alias: --mods-dir)
          --assembly <path>             Direct DLL path to analyze (repeatable)
          --json [<file>]               Emit JSON to stdout (or '-' for stdout) or write it to <file>
          --no-color                    Disable ANSI colors
          --verbose                     Include informational analyzer issues (async, threads, I/O, ...)

        Exit codes:
          0  Analysis completed (Amber/Red/Unknown findings are reported, not fatal)
          1  I/O error (invalid/missing mod root or unreadable/missing assembly)
          2  Invalid command line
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

        Builds a read-only build plan from plugin probes and contributions, Core game/mod
        inspection and dependency validation, and static Analyzer reports. Prints a summary
        (or the full plan JSON with --json). Does not write any files.
        The plan includes mods.resolved, mods.counts, mods.dependencyErrors and
        analysis.summary (compatibility counts plus Red/Amber mods) and emits warnings for
        Red mods with unsupported APIs.

        Options:
          --game <dir>, --path <dir>    Stardew Valley directory to validate
          --mods <dir>                  Mod root directory (repeatable)
          --output <dir>, -o <dir>      Target workspace directory used in the plan (default: stardewmapi-workspace)
          --workdir <dir>               Build work/cache directory for stage scripts (default: ~/.cache/stardewmapi-nx)
          --overlay <dir>               Switch assets overlay forwarded to scripts/stage_prepare.sh
          --allow-missing-overlay       Continue prepare without an overlay (forwarded to scripts/stage_prepare.sh)
          --zip                         Forward --zip to scripts/stage_package.sh in the plan
          --renderer <vulkan|gl>        Renderer backend (default: vulkan)
          --switch-smapi-root <dir>     Override external/Switch-Smapi location
          --switch-smapi-bin <dir>      Directory with prebuilt Switch-SMAPI assemblies
          --dry-run                     Mark the plan as dry-run (plan is read-only regardless)
          --json [<file>]               Emit the build plan JSON to stdout ('-' or no value) or write it to <file>
          --no-color                    Disable ANSI colors
          --verbose                     Show plugin logs and include informational analyzer issues
        """;

    private const string Build =
        $"""
        {CliInfo.Name} build [--game <dir>] [--mods <dir> ...] [--output <dir>] [options]

        Probes plugins, collects build contributions, runs Core game/mod validation and
        Analyzer reports, and writes:
          - <output>/build-plan.json (stages, canonical scripts/commands, mods/analysis summaries)
          - <output>/stages/<prepare|patch|aot|link|package>.sh thin wrappers that invoke the
            canonical repository scripts/stage_*.sh with the resolved arguments
          - <output>/switch-smapi/* copied/generated compat assets and embedded config
        With --dry-run nothing is written; the plan and planned writes are printed.
        Stage wrappers resolve the repo via STARDEWMAPI_NX_REPO_ROOT (default embedded);
        external tools/MSBuild invocations are recorded in the plan, not executed yet.

        Options:
          --game <dir>, --path <dir>    Stardew Valley directory to validate
          --mods <dir>                  Mod root directory (repeatable)
          --output <dir>, -o <dir>      Workspace/output directory (default: stardewmapi-workspace)
          --workdir <dir>               Build work/cache directory for stage scripts (default: ~/.cache/stardewmapi-nx)
          --overlay <dir>               Switch assets overlay forwarded to scripts/stage_prepare.sh
          --allow-missing-overlay       Continue prepare without an overlay (forwarded to scripts/stage_prepare.sh)
          --zip                         Forward --zip to scripts/stage_package.sh
          --renderer <vulkan|gl>        Renderer backend (default: vulkan)
          --switch-smapi-root <dir>     Override external/Switch-Smapi location
          --switch-smapi-bin <dir>      Directory with prebuilt Switch-SMAPI assemblies
          --dry-run                     Print planned work without creating files
          --json [<file>]               Emit a JSON build result to stdout ('-' or no value) or write it to <file>
          --no-color                    Disable ANSI colors
          --verbose                     Show plugin logs and include informational analyzer issues
        """;

    private const string Version =
        $"""
        {CliInfo.Name} version [options]

        Shows the CLI version, .NET runtime, OS/architecture, Core/Analyzer library versions
        and built-in plugin versions.

        Options:
          --json                        Emit JSON
          --no-color                    Disable ANSI colors
        """;
}
