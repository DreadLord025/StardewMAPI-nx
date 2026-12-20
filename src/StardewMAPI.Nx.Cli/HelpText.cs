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
          build                      Run the offline pipeline (prepare -> patch -> bake -> aot -> link -> package) via scripts/stage_*.sh
          version                    Show CLI, runtime, Core/Analyzer and plugin versions
          help [command]             Show general or command help

        Common options:
          --game <dir>, --path <dir>   Reference Stardew Valley install directory (alias: --game-dir)
          --mods <dir>                 Mod root directory (repeatable; alias: --mods-dir)
          --assembly <path>            Direct mod DLL path for 'analyze' (repeatable)
          --output <dir>, -o <dir>     Workspace/output directory (default: stardewmapi-workspace; alias: --out-dir)
          --workdir <dir>              Build work/cache directory for stage scripts (default: ~/.cache/stardewmapi-nx)
          --overlay <dir>              Switch assets overlay passed to scripts/stage_prepare.sh
          --allow-missing-overlay      Continue prepare without an overlay (forwarded to scripts/stage_prepare.sh)
          --monogame-dll <path>        MonoGame.Framework.dll compatibility build (default: native/monogame-compat/out/MonoGame.Framework.dll)
          --content-readers <path>     Explicit ContentReaders.dll (default: generated via the ContentReaders CLI)
          --no-content-readers         Do not generate or pass ContentReaders.dll to stage_patch.sh
          --smapi-dll <path>           No-JIT StardewModdingAPI.dll for stage_bake.sh (or --smapi-dir <dir>)
          --no-bake                    Skip stage_bake.sh even when mods are present
          --fresh                      Re-run stage_prepare.sh with --clean
          --from-stage <stage>         Start at prepare|patch|bake|aot|link|package (skips earlier stages)
          --skip <stage[,stage...]>    Skip named stages (repeatable)
          --zip                        Also build the SD-card zip in scripts/stage_package.sh
          --version <value>            Version string recorded in stage manifests/package (build/plan)
          --inputs-dir <dir>           Link inputs (mgruntime, turbo, vulkan-headers) for stage_link.sh hooks
          --docker / --no-docker       Force or disable Docker wrapping of aot/link (default: auto on non-Linux hosts)
          --docker-image <image>       Toolchain image for Docker-wrapped aot/link (default: stardewmapi-nx-toolchain:20260219-rel3)
          --scripts-dir <dir>          Override the canonical scripts directory (default: <repo>/scripts)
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
          STARDEWMAPI_NX_REPO_ROOT       Repository root used by stage scripts and wrappers
          STARDEWMAPI_NX_BASH            bash executable used for host stages (default: resolved from PATH / Git for Windows)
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
          {CliInfo.Name} build --game-dir ./StardewValley --mods ./Mods --workdir ./work --output ./dist --dry-run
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
        {CliInfo.Name} build [--game-dir <dir>] [--mods-dir <dir> ...] [--workdir <dir>] [--output <dir>] [options]

        Probes plugins, runs game/mod validation and analysis, then executes the canonical
        offline pipeline scripts in order through bash:
          stage_prepare.sh  (skipped when <workdir>/build/prepare/prepare.json exists; --fresh reruns with --clean)
          stage_patch.sh    (--clean, --monogame-dll, --content-readers, discovered tool DLLs)
          stage_bake.sh     (only when mods are present and --no-bake is not set)
          stage_aot.sh      (--game-dir <workdir>/build/patch/game/managed [--extra-assemblies-dir <bake>/aot-inputs])
          stage_link.sh     (--version; DEFAULT_ASSEMBLY=/BakedMods.dll when baked; --inputs-dir hook env)
          stage_package.sh  (--nro <link>/StardewMAPI-nx.nro --out-dir <output> [--zip] [--bake-dir ...] [--mods-dir ...])

        ContentReaders.dll is generated into <workdir>/build/content-readers with
        `stardewmapi-nx-content-readers generate --game-dir <game> --monogame-dll <compat> --output ... --compile`
        unless --content-readers <dll> is given or --no-content-readers is passed.

        Each stage logs to <workdir>/logs/<stage>.log; execution stops at the first failure
        (showing the log tail) and the stage exit code is propagated. A summary with stage
        durations, logs and key artifact SHA-256 hashes is written to <output>/build-manifest.json
        (build-plan.json is kept next to it). With --dry-run nothing is written or executed;
        the planned stage commands are printed and included in the JSON result.
        On Windows/macOS the aot and link stages run in Docker by default (use --no-docker to
        run them on the host; --docker-image overrides stardewmapi-nx-toolchain:20260219-rel3).

        Options:
          --game-dir <dir>, --game <dir>, --path <dir>
                                        Stardew Valley install directory
          --mods-dir <dir>, --mods <dir> Mod root directory (repeatable; baked when present)
          --workdir <dir>               Work/cache directory for stage scripts (default: ~/.cache/stardewmapi-nx)
          --output <dir>, --out-dir <dir>, -o <dir>
                                        Output directory for build-manifest.json, package manifest and sdcard/
          --overlay <dir>               Switch assets overlay forwarded to scripts/stage_prepare.sh
          --allow-missing-overlay       Continue prepare without an overlay
          --monogame-dll <path>         Compatibility MonoGame.Framework.dll (default: native/monogame-compat/out/MonoGame.Framework.dll)
          --content-readers <path>      Explicit ContentReaders.dll (disables auto generation)
          --no-content-readers          Skip ContentReaders generation and the stage_patch --content-readers argument
          --content-readers-cli <path>  Override stardewmapi-nx-content-readers.dll (or .sh/executable stub)
          --smapi-dll <path>            No-JIT StardewModdingAPI.dll for stage_bake.sh
          --smapi-dir <dir>             Directory with the no-JIT StardewModdingAPI.dll (default: repo external/Switch-Smapi build)
          --build-harmony               Forward --build-harmony to stage_bake.sh
          --no-bake                     Skip stage_bake.sh and the AOT extra assemblies even when mods are present
          --fresh                       Re-run stage_prepare.sh with --clean
          --from-stage <stage>          Start at prepare|patch|bake|aot|link|package (earlier stages are skipped)
          --skip <stage[,stage...]>     Skip named stages (repeatable)
          --version <value>             Version string recorded in stage manifests and the package (default: CLI version)
          --zip                         Forward --zip to scripts/stage_package.sh
          --inputs-dir <dir>            Link inputs directory mounted as /inputs (mgruntime, turbo, vulkan-headers, stubs)
          --docker / --no-docker        Force or disable Docker wrapping of the aot/link stages (default: auto on non-Linux hosts)
          --docker-image <image>        Toolchain image for Docker-wrapped stages
          --scripts-dir <dir>           Override the scripts directory (host mode only; default: <repo>/scripts)
          --patcher-dll, --gamepatcher-dll, --nativestubs-dll, --baking-dll <dll>
                                        Explicit built CLI DLL paths (default: discovered under src/*/Cli/bin)
          --renderer <vulkan|gl>        Renderer backend (default: vulkan)
          --switch-smapi-root <dir>     Override external/Switch-Smapi location
          --switch-smapi-bin <dir>      Directory with prebuilt Switch-SMAPI assemblies
          --dry-run                     Print planned stage commands and JSON without writing or executing anything
          --json [<file>]               Emit a JSON build result to stdout ('-' or no value) or write it to <file>
          --no-color                    Disable ANSI colors
          --verbose                     Show plugin logs and include informational analyzer issues

        Environment:
          STARDEWMAPI_NX_BASH           bash executable for host stages (default: resolved from PATH; avoids the WSL System32 stub on Windows)
          STARDEWMAPI_NX_MONOGAME_DLL, STARDEWMAPI_NX_CONTENT_READERS, STARDEWMAPI_NX_SMAPI_DLL/SMAPI_DIR
          STARDEWMAPI_NX_PATCHER_DLL, STARDEWMAPI_NX_GAMEPATCHER_DLL, STARDEWMAPI_NX_NATIVESTUBS_DLL, STARDEWMAPI_NX_BAKING_DLL
          Link hooks (forwarded to stage_link.sh, and into Docker): DEFAULT_ASSEMBLY, LAUNCHER_LOG, EXTRA_SOURCES,
          EXTRA_CFLAGS, EXTRA_LDFLAGS, EXTRA_LIBS, MGRUNTIME_LIB_DIR, MGRUNTIME_INCLUDE_DIR, VULKAN_LIB_DIR, VULKAN_HEADERS_DIR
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
