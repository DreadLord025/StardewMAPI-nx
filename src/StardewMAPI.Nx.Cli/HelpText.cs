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
          provision                  Detect, download and configure missing host tools (.NET SDK, Python, container engine/image) on Linux, macOS and Windows
          game inspect               Validate a Stardew Valley install and scan mod manifests
          inspect                    Alias for 'game inspect'
          mods inspect               Scan mod directories for manifest.json files and counts
          mods validate              Validate mods, dependency graph, load order and compatibility
          analyze                    Statically analyze mod assemblies for AOT compatibility
          plugin list                List built-in build plugins (alias: plugins list)
          plugin probe [id]          Probe plugin readiness, versions and required artifacts (alias: plugins probe)
          plan                       Build a read-only build plan from plugin contributions, mods and analysis
          build                      Run the offline pipeline (prepare -> patch -> bake -> aot -> link -> package [-> nsp]) via scripts/stage_*.sh
          nsp                        Build an installable NSP from link outputs + Content via scripts/stage_nsp.sh
          version                    Show CLI, runtime, Core/Analyzer and plugin versions
          help [command]             Show general or command help

        Common options:
          --game <dir>, --path <dir>   Reference Stardew Valley install directory (alias: --game-dir)
          --mods <dir>                 Mod root directory (repeatable for inspect/validate/analyze; build/plan accept one root; alias: --mods-dir)
          --assembly <path>            Direct mod DLL path for 'analyze' (repeatable)
          --output <dir>, -o <dir>     Output directory (default: STARDEWMAPI_NX_OUT_DIR or <workdir>/dist; alias: --out-dir)
          --workdir <dir>              Build work/cache directory for stage scripts (default: ~/.cache/stardewmapi-nx)
          --overlay <dir>              Switch assets overlay passed to scripts/stage_prepare.sh
          --allow-missing-overlay      Continue prepare without an overlay (forwarded to scripts/stage_prepare.sh)
          --monogame-dll <path>        MonoGame.Framework.dll compatibility build (default: native/monogame-compat/out/MonoGame.Framework.dll)
          --content-readers <path>     Explicit ContentReaders.dll (default: generated via the ContentReaders CLI)
          --no-content-readers         Do not generate or pass ContentReaders.dll to stage_patch.sh
          --json-saves                 Generate SaveSerialization.dll and pass --json-saves to stage_patch.sh (fast typed-JSON main save)
          --save-serialization <dll>   Explicit SaveSerialization.dll for --json-saves (disables generation)
          --smapi-dll <path>           No-JIT StardewModdingAPI.dll for stage_bake.sh (or --smapi-dir <dir>)
          --no-bake                    Skip stage_bake.sh even when mods are present
          --transpilers                Forward --transpilers to stage_patch.sh/stage_bake.sh: run [HarmonyTranspiler] patches offline
                                       in the TranspilerHost worker (requires the worker DLL and the .NET 8 runtime)
          --no-transpilers             Forward --no-transpilers: keep transpiler patches unsupported (pre-M2 behavior).
                                       Default: auto (enabled when the worker DLL and .NET 8 runtime are available)
          --lz4-xnb                    Opt-in: transcode XNB payloads LZX -> raw LZ4 at package/NSP time (faster asset decoding
                                       on the Switch, larger NSP; default off; forwarded to stage_package.sh/stage_nsp.sh)
          --lz4-xnb-categories <list>  With --lz4-xnb: comma-separated top-level Content folders to transcode (default: all)
          --perf-logging               Force stage_patch performance diagnostics (--fps-profile + --save-timing); default on for CLI builds
          --no-perf-logging            Disable stage_patch performance diagnostics (fps-profile/save-timing log lines); GUI builds pass this by default
          --full-aot-inputs            Bake: include all optional SMAPI dependencies in aot-inputs (default: minimal)
          --minimal-aot-inputs         Bake: only the minimal runtime set in aot-inputs (default)
          --fresh                      Re-run stage_prepare.sh with --clean
          --aot-mode <fast|optimized>  AOT profile: fast = standard Mono AOT (default); optimized = LLVM AOT + generic-instance dedup (slower build, smaller/faster code)
          --version <value>            Version string recorded in stage manifests/package (default: 1.00)
          --inputs-dir <dir>           Link inputs (mgruntime, turbo, vulkan-headers) for stage_link.sh hooks
          --nsp                        build: run scripts/stage_nsp.sh after package (NSP stage)
          --keys <path>                prod.keys for NSP packaging (default: $STARDEWMAPI_NX_PROD_KEYS / $STARDEWMAPI_NX_KEYS / ~/.switch/prod.keys; read-only, never copied or printed)
          --content-dir <dir>          Content/ directory embedded in the NSP (default: <workdir>/build/prepare/game/Content)
          --no-content                 Build a structure-only NSP without embedded Content (smoke/debug)
          --content-root [ROOT]        build/plan: pass --content-root ROOT to stage_patch.sh (default ROOT: romfs:/Content); implied by --nsp
          --no-content-root            build/plan: disable the stage_patch.sh content-root pass even with --nsp (plain NRO/SD builds omit it by default)
          --user-content <dir>         Extra Content overlay merged into packaged Content (SD payload and NSP RomFS; repeatable)
          --link-dir <dir>             NSP link stage directory (default: <workdir>/build/link)
          --title-id <hex>             NSP title id (default: 0100535444570000)
          --title <name>               NACP title name override for the NSP (author is always DreadLord025)
          --icon <path>                256x256 JPEG icon for the NSP (default: <repo>/scripts/nsp/icon-256.jpg)
          --key-generation <n>         NSP key_area_key_application generation 1..32 (default: 1)
          --hacbrewpack <path>         Explicit hacbrewpack binary for stage_nsp.sh
          --hactool <path>             Explicit hactool binary for stage_nsp.sh NCA verification
          --no-mod-data                Do not embed smapi-internal/ and mod data in the NSP RomFS
          --lz4-xnb                    Opt-in: transcode XNB payloads LZX -> raw LZ4 at package/NSP time (faster asset decoding
                                       on the Switch, larger NSP; default off; forwarded to stage_package.sh and stage_nsp.sh)
          --lz4-xnb-categories <list>  With --lz4-xnb: comma-separated top-level Content folders to transcode (default: all)
          --docker / --no-docker       Force or disable Docker wrapping of aot/link/nsp (default: auto - Docker on Windows/macOS, and on Linux when the native devkitPro + mono-nx SDK toolchain is incomplete)
          --docker-image <image>       Toolchain image for Docker-wrapped aot/link/nsp (default: stardewmapi-nx-toolchain:20260219-rel3-sdk-net10)
          --scripts-dir <dir>          Override the canonical scripts directory (default: <repo>/scripts)
          --emulator <path>            NeXium emulator executable checked by 'doctor'
          --renderer <vulkan|gl>       Renderer backend (default: vulkan)
          --switch-smapi-root <dir>    Override external/Switch-Smapi location
          --switch-smapi-bin <dir>     Directory with prebuilt Switch-SMAPI assemblies
          --skip-analyze               Skip static assembly analysis ('mods validate')
          --no-provision               Skip automatic tool provisioning before doctor/build
          --dry-run                    Print planned work without writing files (with 'provision': print the plan only)
          --json [<file>]              Emit structured JSON (optionally to <file>; '-' = stdout)
          --no-color                   Disable ANSI colors
          --verbose                    Show plugin logs, extra details and informational analyzer issues
          -h, --help                   Show help (also per command)
          -V, --version                Show version

        Environment:
          STARDEWMAPI_NX_ROOT            Override repository root discovery
          STARDEWMAPI_NX_WORKDIR         Default build work directory (default: ~/.cache/stardewmapi-nx)
          STARDEWMAPI_NX_REPO_ROOT       Repository root used by stage scripts and wrappers
          STARDEWMAPI_NX_DOTNET          dotnet executable used for host stages (set automatically by provisioning)
          STARDEWMAPI_NX_PYTHON          python3 executable configured by provisioning (also added to PATH)
          STARDEWMAPI_NX_ENGINE          container engine executable (DOCKER takes precedence; default: docker)
          STARDEWMAPI_NX_NO_PROVISION    Set to 1 to skip automatic tool provisioning
          STARDEWMAPI_NX_PROVISION       Set to 1 to run automatic provisioning before doctor/build outside release binaries
          XDG_DATA_HOME                  Linux data root for the extracted runtime and tools (default: ~/.local/share)
          STARDEWMAPI_NX_BASH            bash executable used for host stages (default: resolved from PATH / Git for Windows)
          STARDEWMAPI_NX_PROD_KEYS       prod.keys path for NSP packaging (fallback: STARDEWMAPI_NX_KEYS, ~/.switch/prod.keys)
          STARDEWMAPI_NX_OUT_DIR         Default build/plan/NSP output directory (fallback: <workdir>/dist)
          STARDEWMAPI_NX_HACBREWPACK     hacbrewpack binary for stage_nsp.sh
          STARDEWMAPI_NX_HACTOOL         hactool binary for stage_nsp.sh NCA verification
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
          {CliInfo.Name} build --game-dir ./StardewValley --workdir ./work --output ./dist --nsp --keys ./prod.keys
          {CliInfo.Name} build --game-dir ./StardewValley --mods-dir ./Mods --workdir ./work --output ./dist --json-saves --nsp --keys ./prod.keys --aot-mode optimized
          {CliInfo.Name} build --game-dir ./StardewValley --workdir ./work --output ./dist --nsp --keys ./prod.keys --content-root romfs:/Content --dry-run
          {CliInfo.Name} nsp --workdir ./work --output ./dist --keys ./prod.keys --no-content --dry-run
        """;

    public static string ForTopic(string? topic)
    {
        var normalized = NormalizeTopic(topic);
        return normalized switch
        {
            "doctor" => Doctor,
            "provision" or "setup" => Provision,
            "game-inspect" => GameInspect,
            "mods-inspect" => ModsInspect,
            "mods-validate" => ModsValidate,
            "analyze" => Analyze,
            "plugin" => Plugin,
            "plugin-list" => PluginList,
            "plugin-probe" => PluginProbe,
            "plan" => Plan,
            "build" => Build,
            "nsp" => Nsp,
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
            "provision" or "setup" => "provision",
            _ => cleaned,
        };
    }

    private const string Doctor =
        $"""
        {CliInfo.Name} doctor [options]

        Checks the host toolchain and workspace. Prints a PASS/WARN/FAIL table; WARN
        entries are optional tooling, FAIL entries require attention (exit code 1).
        Read-only informational checks (ok/warn/skipped, never fatal): NeXium emulator
        (--emulator, NEXIUM_PATH, <repo>/tools/nexium or 'nexium' on PATH), repo scripts/stage_*.sh present,
        NSP packaging files (scripts/stage_nsp.sh, scripts/nsp/npdm.json,
        scripts/nsp/icon-256.jpg, scripts/build_hacbrewpack.sh), NSP toolchain tools (elf2nso/npdmtool on PATH or in
        the Docker toolchain image), hacbrewpack, prod.keys (exists, outside repo, required
        key NAMES only; values are never logged), NSP Content dir (ContentHashes.json and
        file count, 3,561 expected), NSP content-root (patch.json contentRoot.mode == romfs)
        and NSP output dir writability,
        tools/mtp-tool,
        and Docker image presence for stardewmapi-nx-toolchain:20260219-rel3-sdk-net10 and
        devkitpro/devkita64:latest (only when docker is on PATH, 5 s timeout each).

        Options:
          --game <dir>, --path <dir>    Optional Stardew Valley directory to validate
          --mods <dir>                  Optional mod root to scan (repeatable)
          --switch-smapi-root <dir>     Override external/Switch-Smapi location
          --switch-smapi-bin <dir>      Also check prebuilt assemblies in this directory
          --emulator <path>             NeXium emulator executable (default: NEXIUM_PATH or portable lookup)
          --no-provision                Skip automatic tool provisioning before the checks
          --workdir <dir>               Work directory for NSP checks (default: ~/.cache/stardewmapi-nx)
          --keys <path>                 prod.keys path to check (default: STARDEWMAPI_NX_PROD_KEYS / STARDEWMAPI_NX_KEYS / ~/.switch/prod.keys)
          --content-dir <dir>           Content directory to check (default: <workdir>/build/prepare/game/Content)
          --output <dir>                Output directory checked for writability (default: STARDEWMAPI_NX_OUT_DIR or <workdir>/dist)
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
          --output <dir>, -o <dir>      Output directory used in the plan (default: STARDEWMAPI_NX_OUT_DIR or <workdir>/dist)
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
          --mods <dir>                  Mod root directory (single root)
          --output <dir>, -o <dir>      Target output directory used in the plan (default: STARDEWMAPI_NX_OUT_DIR or <workdir>/dist)
          --workdir <dir>               Build work/cache directory for stage scripts (default: ~/.cache/stardewmapi-nx)
          --overlay <dir>               Switch assets overlay forwarded to scripts/stage_prepare.sh
          --allow-missing-overlay       Continue prepare without an overlay (forwarded to scripts/stage_prepare.sh)
          --aot-mode <fast|optimized>   AOT profile: fast (default) = standard Mono AOT; optimized = LLVM AOT + dedup (stage_aot.sh --llvm --aot-dedup)
          --content-root [ROOT]         stage_patch.sh content root (default ROOT: romfs:/Content; implied by --nsp)
          --no-content-root             Disable the stage_patch.sh content-root pass even with --nsp
          --lz4-xnb                     Forward --lz4-xnb to the planned package stage (opt-in, default off)
          --lz4-xnb-categories <list>   Comma-separated Content folders for --lz4-xnb (default: all)
          --perf-logging                Force stage_patch performance diagnostics (--fps-profile + --save-timing; default on)
          --no-perf-logging             Disable stage_patch performance diagnostics (fps-profile/save-timing log lines)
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
        {CliInfo.Name} build [--game-dir <dir>] [--mods-dir <dir>] [--workdir <dir>] [--output <dir>] [options]

        Probes plugins, runs game/mod validation and analysis, then executes the canonical
        offline pipeline scripts in order through bash:
          stage_prepare.sh  (skipped when <workdir>/build/prepare/prepare.json exists; --fresh reruns with --clean)
          stage_patch.sh    (--clean, --content-root [ROOT] for NSP builds, --monogame-dll, --content-readers, discovered tool DLLs)
          stage_bake.sh     (only when mods are present and --no-bake is not set; --minimal-aot-inputs unless --full-aot-inputs)
          stage_aot.sh      (--game-dir <workdir>/build/patch/game/managed [--extra-assemblies-dir <bake>/aot-inputs]; --llvm --aot-dedup with --aot-mode optimized)
          stage_link.sh     (--version; DEFAULT_ASSEMBLY=/BakedMods.dll when baked; --inputs-dir hook env)
          stage_package.sh  (--nro <link>/StardewMAPI-nx.nro --out-dir <output> [--bake-dir ...] [--mods-dir ...])
          stage_nsp.sh      (only with --nsp: --workdir/--out-dir/--version, keys, Content, title/icon options)

        ContentReaders.dll is generated into <workdir>/build/content-readers with
        `stardewmapi-nx-content-readers generate --game-dir <game> --monogame-dll <compat> --output ... --compile`
        unless --content-readers <dll> is given or --no-content-readers is passed.

        With --json-saves, SaveSerialization.dll is generated before the patch stage with
        `stardewmapi-nx-save-json generate --game <prepare>/game/managed/Stardew Valley.dll
        --ref-dir <same> --mods-dir <prepare>/mods --out <workdir>/build/save-serialization --tfm net9.0`
        (or taken from --save-serialization <dll>) and stage_patch.sh receives --json-saves
        --save-serialization <dll>; the DLL is copied into patch/game/managed for AOT.

        Each stage logs to <workdir>/logs/<stage>.log; execution stops at the first failure
        (showing the log tail) and the stage exit code is propagated. A summary with stage
        durations, logs and key artifact SHA-256 hashes is written to <output>/build-manifest.json
        (build-plan.json is kept next to it). With --dry-run nothing is written or executed;
        the planned stage commands are printed and included in the JSON result.
        On Windows/macOS and on Linux without a complete native devkitPro + mono-nx SDK
        toolchain, the aot, link and nsp stages run in Docker by default (use --no-docker to
        run them on the host; --docker-image overrides stardewmapi-nx-toolchain:20260219-rel3-sdk-net10).
        --aot-mode selects the AOT profile: fast (default) = standard Mono AOT; optimized = LLVM
        AOT + Mono generic-instance dedup (stage_aot.sh --llvm --aot-dedup): much slower to
        compile, smaller and faster code. The default Release toolchain image bundles LLVM 19;
        stage_link.sh picks up the LLVM sidecar objects automatically. Recorded as "AotMode" in
        build-plan.json / build-manifest.json.
        With --nsp the NSP stage runs after package and build-manifest.json records the NSP
        stage, artifact paths and SHA-256 hashes.
        NSP builds embed Content at romfs:/Content, so --nsp passes
        --content-root romfs:/Content to stage_patch.sh by default (GamePatcher nsp-content-root
        pass; recorded in patch.json contentRoot). Plain NRO/SD builds omit it; override the root
        with --content-root ROOT or disable it with --no-content-root. When patch.json contentRoot.mode
        is not 'romfs' for an NSP with Content, build warns early and stage_nsp.sh fails at the
        final gate unless STARDEWMAPI_NX_ALLOW_CONTENT_ROOT_MISMATCH=1 is set (diagnostics only).

        Options:
          --game-dir <dir>, --game <dir>, --path <dir>
                                        Stardew Valley install directory
          --mods-dir <dir>, --mods <dir> Mod root directory (single root; baked when present)
          --workdir <dir>               Work/cache directory for stage scripts (default: ~/.cache/stardewmapi-nx)
          --output <dir>, --out-dir <dir>, -o <dir>
                                        Output directory for build-manifest.json, package manifest and sdcard/
          --overlay <dir>               Switch assets overlay forwarded to scripts/stage_prepare.sh
          --allow-missing-overlay       Continue prepare without an overlay
          --monogame-dll <path>         Compatibility MonoGame.Framework.dll (default: native/monogame-compat/out/MonoGame.Framework.dll)
          --content-readers <path>      Explicit ContentReaders.dll (disables auto generation)
          --no-content-readers          Skip ContentReaders generation and the stage_patch --content-readers argument
          --content-readers-cli <path>  Override stardewmapi-nx-content-readers.dll (or .sh/executable stub)
          --json-saves                  Generate SaveSerialization.dll and enable the GamePatcher json-saves pass: the main
                                        save file is written/read as SJ01 + zlib typed JSON (SaveGameInfo stays XML; legacy
                                        plain-XML and zlib-XML saves still load). Mutually exclusive with compress-saves-zlib.
          --save-serialization <dll>    Explicit prebuilt SaveSerialization.dll for --json-saves (disables generation)
          --save-json-cli <path>        Override stardewmapi-nx-save-json.dll (or .sh/executable stub)
          --smapi-dll <path>            No-JIT StardewModdingAPI.dll for stage_bake.sh
          --smapi-dir <dir>             Directory with the no-JIT StardewModdingAPI.dll (default: repo external/Switch-Smapi build)
          --build-harmony               Forward --build-harmony to stage_bake.sh
          --transpilers                 Forward --transpilers to stage_patch.sh/stage_bake.sh (offline [HarmonyTranspiler] execution)
          --no-transpilers              Forward --no-transpilers to stage_patch.sh/stage_bake.sh (default: auto)
          --no-bake                     Skip stage_bake.sh and the AOT extra assemblies even when mods are present
          --full-aot-inputs             Bake: include all optional SMAPI dependencies in aot-inputs
          --minimal-aot-inputs          Bake: only the minimal runtime set in aot-inputs (default; mutually exclusive with --full-aot-inputs)
          --perf-logging                Force stage_patch performance diagnostics: --fps-profile (1 Hz fps-profile/fps-profile-max lines) +
                                        --save-timing (save/load marks) in the launcher log; default on for direct CLI builds
          --no-perf-logging             Disable --fps-profile and --save-timing (used by GUI builds unless "Performance logging" is enabled)
          --fresh                       Re-run stage_prepare.sh with --clean
          --aot-mode <fast|optimized>   AOT profile: fast (default) = standard Mono AOT; optimized = LLVM AOT +
                                        generic-instance dedup (stage_aot.sh --llvm --aot-dedup; slower AOT compile,
                                        smaller and faster code; the Release SDK toolchain image bundles LLVM 19)
          --version <value>             Version string recorded in stage manifests and the package (default: 1.00)
          --nsp                         Run scripts/stage_nsp.sh after package (NSP stage; Docker-wrapped on Windows/macOS and on Linux without native toolchain)
          --keys <path>                 prod.keys for the NSP stage (default: STARDEWMAPI_NX_PROD_KEYS / STARDEWMAPI_NX_KEYS / ~/.switch/prod.keys; never copied or printed)
          --content-dir <dir>           Content/ directory embedded in the NSP (default: <workdir>/build/prepare/game/Content)
          --no-content                  Build a structure-only NSP without embedded Content (smoke/debug)
          --content-root [ROOT]         Enable the GamePatcher nsp-content-root pass in stage_patch.sh (default ROOT: romfs:/Content; implied by --nsp)
          --no-content-root             Disable the content-root pass even when --nsp is selected (plain NRO/SD builds omit it by default)
          --user-content <dir>          Extra Content overlay merged into packaged Content (SD payload and NSP RomFS; repeatable)
          --link-dir <dir>              NSP link stage directory (default: <workdir>/build/link)
          --title-id <hex>              NSP title id (default: 0100535444570000)
          --title <name>                NACP title name override for the NSP (author is always DreadLord025)
          --icon <path>                 256x256 JPEG icon for the NSP (default: <repo>/scripts/nsp/icon-256.jpg)
          --key-generation <n>          NSP key_area_key_application generation 1..32 (default: 1)
          --hacbrewpack <path>          Explicit hacbrewpack binary for stage_nsp.sh
          --hactool <path>              Explicit hactool binary for stage_nsp.sh NCA verification
          --no-mod-data                 Do not embed smapi-internal/ and mod data in the NSP RomFS
          --lz4-xnb                     Opt-in: transcode XNB payloads LZX -> raw LZ4 before packing (faster asset decoding on the
                                        Switch, larger NSP; default off; forwarded as stage_nsp.sh --lz4-xnb)
          --lz4-xnb-categories <list>   With --lz4-xnb: comma-separated top-level Content folders to transcode (default: all)
          --inputs-dir <dir>            Link inputs directory mounted as /inputs (mgruntime, turbo, vulkan-headers, stubs)
          --docker / --no-docker        Force or disable Docker wrapping of the aot/link/nsp stages (default: auto - Docker on Windows/macOS, and on Linux without both devkitPro and mono-nx SDK)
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
          STARDEWMAPI_NX_PROD_KEYS, STARDEWMAPI_NX_KEYS, STARDEWMAPI_NX_OUT_DIR, STARDEWMAPI_NX_HACBREWPACK, STARDEWMAPI_NX_HACTOOL
          Link hooks (forwarded to stage_link.sh, and into Docker): DEFAULT_ASSEMBLY, LAUNCHER_LOG, EXTRA_SOURCES,
          EXTRA_CFLAGS, EXTRA_LDFLAGS, EXTRA_LIBS, MGRUNTIME_LIB_DIR, MGRUNTIME_INCLUDE_DIR, VULKAN_LIB_DIR, VULKAN_HEADERS_DIR
        """;

    private const string Nsp =
        $"""
        {CliInfo.Name} nsp [options]

        Runs scripts/stage_nsp.sh to package the linked ELF/RomFS/NACP
        (<workdir>/build/link by default) and the game Content tree into an unsigned
        homebrew NSP (<output>/StardewMAPI-nx-<version>.nsp) plus nsp-manifest.json.
        On Windows/macOS the stage runs inside the toolchain Docker image by default
        (the repo is mounted /repo:ro, the workdir /workdir, the output directory
        /nsp-out, prod.keys /keys/prod.keys:ro, extra inputs under /nsp-input/*).

        Inputs:
          --workdir <dir>               Work/cache directory (default: STARDEWMAPI_NX_WORKDIR or ~/.cache/stardewmapi-nx)
          --output <dir>, --out-dir <dir>, -o <dir>
                                        NSP output directory (default: STARDEWMAPI_NX_OUT_DIR or <workdir>/dist; must be outside the repo)
          --link-dir <dir>              Link stage directory with StardewMAPI-nx.elf, romfs/, build/StardewMAPI-nx.nacp
                                        (default: <workdir>/build/link)
          --content-dir <dir>           Content/ directory to embed (default: <workdir>/build/prepare/game/Content;
                                        requires ContentHashes.json unless --no-content)
          --no-content                  Structure/debug NSP without embedded Content
          --user-content <dir>          Extra Content overlay merged last (repeatable)
          --keys <path>                 prod.keys (default: STARDEWMAPI_NX_PROD_KEYS, STARDEWMAPI_NX_KEYS, ~/.switch/prod.keys).
                                        Read-only; never copied into the repo/workdir; values are never printed; must be outside the repo
          --title-id <hex>              16 hex digit title id (default: 0100535444570000)
          --title <name>                NACP title override (author is always DreadLord025)
          --version <value>             Package version in the NSP file name (default: link-manifest.json version, else 1.00; must match the link manifest)
          --icon <path>                 256x256 JPEG icon (default: <repo>/scripts/nsp/icon-256.jpg)
          --key-generation <n>          key_area_key_application generation 1..32 (default: 1)
          --hacbrewpack <path>          hacbrewpack binary (default: STARDEWMAPI_NX_HACBREWPACK, PATH, <workdir>/toolchain/hacbrewpack, /opt/devkitpro/tools/bin/hacbrewpack)
          --hactool <path>              hactool binary for NCA verification (default: STARDEWMAPI_NX_HACTOOL, PATH, /opt/devkitpro/tools/bin/hactool)
          --no-mod-data                 Do not embed <bake>/smapi-internal and <prepare>/mods data in the RomFS
          --scripts-dir <dir>           Override the scripts directory (host mode only; default: <repo>/scripts)
          --docker / --no-docker        Force or disable Docker wrapping (default: auto - Docker on Windows/macOS, and on Linux without both devkitPro and mono-nx SDK)
          --docker-image <image>        Toolchain image (default: stardewmapi-nx-toolchain:20260219-rel3-sdk-net10)
          --dry-run                     Print the planned command and inputs without writing or executing anything
          --json [<file>]               Emit a JSON result to stdout ('-' or no value) or write it to <file>
          --no-color                    Disable ANSI colors
          --verbose                     Verbose output

        Logs and exit codes:
          The combined stage output is written to <workdir>/logs/nsp.log; failures show the
          log tail and propagate the stage exit code (0 success, 1 invalid input/keys/Content/
          validation failure, 3 missing toolchain tool or script). Preflight errors use the
          same codes (missing prod.keys/Content/icon: 1, missing script/Docker repo: 3).
          When Content is embedded, <workdir>/build/patch/patch.json is checked for
          contentRoot.mode == 'romfs' (GamePatcher nsp-content-root pass applied by
          `build --nsp` / stage_patch.sh --content-root romfs:/Content) and stage_nsp.sh
          fails unless it is 'romfs' (override: STARDEWMAPI_NX_ALLOW_CONTENT_ROOT_MISMATCH=1).
          Missing romfs/icudt77l.dat fails unless STARDEWMAPI_NX_ALLOW_MISSING_ICU=1; a CALL26
          layout of over/veneered fails unless CALL26_ALLOW_OVER=1 (diagnostics only). Title,
          author, version and title id must match link-manifest.json.

        Environment:
          STARDEWMAPI_NX_PROD_KEYS, STARDEWMAPI_NX_KEYS, STARDEWMAPI_NX_OUT_DIR,
          STARDEWMAPI_NX_HACBREWPACK, STARDEWMAPI_NX_HACTOOL, STARDEWMAPI_NX_WORKDIR, STARDEWMAPI_NX_BASH,
          STARDEWMAPI_NX_ALLOW_CONTENT_ROOT_MISMATCH=1, STARDEWMAPI_NX_ALLOW_MISSING_ICU=1,
          CALL26_ALLOW_OVER=1, DOCKER, STARDEWMAPI_NX_ENGINE
        """;

    private const string Provision =
        $"""
        {CliInfo.Name} provision [options]     (alias: setup)

        Linux, macOS and Windows: detects missing host tools and provisions them automatically into
        the portable per-user data dir before doctor/build runs in release binaries (and when invoked
        directly). Nothing is installed system-wide and no sudo is needed:
          - .NET SDK 11.0.101   -> <data>/tools/dotnet/11.0.101 (official tarball, SHA-512 verified)
          - Python 3.12.16      -> <data>/tools/python/3.12.16 (python-build-standalone, SHA-256 verified)
          - Linux container     -> existing docker/podman, else portable rootless Podman
                                   -> <data>/tools/podman/6.2.1 (SHA-256 verified)
          - macOS container     -> existing docker/podman/colima, else Homebrew docker + colima,
                                   else Docker Desktop instructions (no automatic admin install)
          - Windows tools       -> portable .NET SDK / Python into %LOCALAPPDATA%\StardewMAPI-nx\tools,
                                   Docker Desktop silent install when elevated (Authenticode-verified)
          - toolchain image     -> built with scripts/docker/build_release_sdk_image.sh when missing
        DOCKER / STARDEWMAPI_NX_ENGINE select the container engine for build, doctor and provisioning
        (DOCKER wins; default: docker).
        <data> is $XDG_DATA_HOME/StardewMAPI-nx or ~/.local/share/StardewMAPI-nx on Linux, and
        ~/Library/Application Support/StardewMAPI-nx on macOS
        (macOS tools: ~/Library/Application Support/StardewMAPI-nx/tools).

        Options:
          --dry-run                     Print what is missing and what would be installed; change nothing
          --no-color                    Disable ANSI colors
          --verbose                     Verbose output

        Environment:
          XDG_DATA_HOME, STARDEWMAPI_NX_NO_PROVISION=1, STARDEWMAPI_NX_NO_PORTABLE_ENGINE=1,
          STARDEWMAPI_NX_PROVISION=1 (auto-provision doctor/build outside release binaries),
          STARDEWMAPI_NX_PROVISION_TIMEOUT_SEC (download timeout, default 900),
          STARDEWMAPI_NX_PROVISION_IMAGE_TIMEOUT_SEC (image build timeout, default 3600)

        Exit codes:
          0 all required tools are ready, 1 a download/extract/image build failed,
          3 manual action is required (for example a Docker daemon that is not running).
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
