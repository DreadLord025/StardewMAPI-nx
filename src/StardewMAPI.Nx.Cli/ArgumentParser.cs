using StardewMAPI.Nx.Plugins.Abstractions;

namespace StardewMAPI.Nx.Cli;

internal sealed record CommandOptions
{
    public string Command { get; init; } = "help";

    public string? GamePath { get; init; }

    public IReadOnlyList<string> ModsPaths { get; init; } = [];

    public IReadOnlyList<string> AssemblyPaths { get; init; } = [];

    public string? OutputDir { get; init; }

    public Renderer Renderer { get; init; } = Renderer.Vulkan;

    public string? SwitchSmapiRoot { get; init; }

    public string? SwitchSmapiBinDir { get; init; }

    public string? Workdir { get; init; }

    public string? OverlayDir { get; init; }

    public bool AllowMissingOverlay { get; init; }

    public string? EmulatorPath { get; init; }

    public bool DryRun { get; init; }

    /// <summary>Skip the automatic Linux tool provisioning that normally runs before doctor/build.</summary>
    public bool NoProvision { get; init; }

    public string? MonogameDll { get; init; }

    public string? ContentReadersDll { get; init; }

    public bool NoContentReaders { get; init; }

    public string? ContentReadersCli { get; init; }

    public string? SaveSerializationDll { get; init; }

    public bool JsonSaves { get; init; }

    public string AotMode { get; init; } = "fast";

    public string? SaveJsonCli { get; init; }

    public string? SmapiDll { get; init; }

    public string? SmapiDir { get; init; }

    public bool NoBake { get; init; }

    public bool FullAotInputs { get; init; }

    public bool MinimalAotInputs { get; init; }

    public bool BuildHarmony { get; init; }

    /// <summary>Offline [HarmonyTranspiler] execution forwarded to stage_patch.sh/stage_bake.sh: "on" (--transpilers), "off" (--no-transpilers) or null (auto: enabled when the TranspilerHost worker DLL and the .NET 8 runtime are available).</summary>
    public string? Transpilers { get; init; }

    public string? Version { get; init; }

    public bool Fresh { get; init; }

    public string? ScriptsDir { get; init; }

    public string? DockerMode { get; init; }

    public string? DockerImage { get; init; }

    public string? InputsDir { get; init; }

    public bool Nsp { get; init; }

    /// <summary>Opt-in build-time XNB transcode (LZX/LZ4 -> raw LZ4), forwarded to stage_package.sh and stage_nsp.sh. Default off.</summary>
    public bool Lz4Xnb { get; init; }

    /// <summary>Optional comma-separated Content folder list for <c>--lz4-xnb</c> (empty = all; passed through verbatim).</summary>
    public string? Lz4XnbCategories { get; init; }

    /// <summary>Force the stage_patch performance diagnostics (<c>--fps-profile</c> + <c>--save-timing</c>); default on for direct CLI builds.</summary>
    public bool PerfLogging { get; init; }

    /// <summary>Disable the stage_patch performance diagnostics (<c>--fps-profile</c> + <c>--save-timing</c>; GUI builds pass this by default).</summary>
    public bool NoPerfLogging { get; init; }

    public string? ContentRoot { get; init; }

    public bool NoContentRoot { get; init; }

    public string? KeysPath { get; init; }

    public string? ContentDir { get; init; }

    public bool NoContent { get; init; }

    public IReadOnlyList<string> UserContentDirs { get; init; } = [];

    public string? LinkDir { get; init; }

    public string? TitleId { get; init; }

    public string? Title { get; init; }

    public string? IconPath { get; init; }

    public string? KeyGeneration { get; init; }

    public string? HacbrewpackPath { get; init; }

    public string? HactoolPath { get; init; }

    public bool NoModData { get; init; }

    public string? PatcherDll { get; init; }

    public string? GamePatcherDll { get; init; }

    public string? NativeStubsDll { get; init; }

    public string? BakingDll { get; init; }

    public bool Json { get; init; }

    public bool NoColor { get; init; }

    public bool Verbose { get; init; }

    public bool SkipAnalyze { get; init; }

    public string? JsonOutputPath { get; init; }

    public string? PluginId { get; init; }

    public string? HelpTopic { get; init; }
}

internal sealed record OptionSet(
    IReadOnlyDictionary<string, string> ValueOptions,
    IReadOnlyDictionary<string, string> FlagOptions,
    IReadOnlyDictionary<string, string>? OptionalValueOptions = null);

internal static class ArgumentParser
{
    private static readonly string[] HelpFlags = ["-h", "--help", "-?", "/?", "/h"];
    private static readonly string[] VersionFlags = ["--version", "-V"];

    private static readonly IReadOnlyDictionary<string, string> OutputFlags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["json"] = "json",
        ["no-color"] = "no-color",
        ["verbose"] = "verbose",
    };

    private static readonly OptionSet VersionOptions = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        OutputFlags);

    private static readonly OptionSet DoctorOptions = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["game"] = "game",
            ["path"] = "game",
            ["mods"] = "mods",
            ["mods-dir"] = "mods",
            ["switch-smapi-root"] = "switch-smapi-root",
            ["switch-smapi-bin"] = "switch-smapi-bin",
            ["emulator"] = "emulator",
            ["workdir"] = "workdir",
            ["keys"] = "keys",
            ["content-dir"] = "content-dir",
            ["output"] = "output",
            ["out-dir"] = "output",
            ["o"] = "output",
        },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["json"] = "json",
            ["no-color"] = "no-color",
            ["verbose"] = "verbose",
            ["no-provision"] = "no-provision",
        });

    private static readonly OptionSet ProvisionOptions = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["no-color"] = "no-color",
            ["verbose"] = "verbose",
            ["dry-run"] = "dry-run",
        });

    private static readonly OptionSet GameInspectOptions = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["game"] = "game",
            ["path"] = "game",
            ["mods"] = "mods",
            ["mods-dir"] = "mods",
        },
        OutputFlags);

    private static readonly OptionSet ModsInspectOptions = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["mods"] = "mods",
            ["mods-dir"] = "mods",
            ["path"] = "mods",
        },
        OutputFlags);

    private static readonly OptionSet ModsValidateOptions = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["mods"] = "mods",
            ["mods-dir"] = "mods",
            ["game"] = "game",
        },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["no-color"] = "no-color",
            ["verbose"] = "verbose",
            ["skip-analyze"] = "skip-analyze",
        },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["json"] = "json",
        });

    private static readonly OptionSet AnalyzeOptions = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["mods"] = "mods",
            ["mods-dir"] = "mods",
            ["assembly"] = "assembly",
        },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["no-color"] = "no-color",
            ["verbose"] = "verbose",
        },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["json"] = "json",
        });

    private static readonly OptionSet PluginListOptions = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        OutputFlags);

    private static readonly OptionSet PluginProbeOptions = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["game"] = "game",
            ["path"] = "game",
            ["mods"] = "mods",
            ["mods-dir"] = "mods",
            ["output"] = "output",
            ["o"] = "output",
            ["renderer"] = "renderer",
            ["switch-smapi-root"] = "switch-smapi-root",
            ["switch-smapi-bin"] = "switch-smapi-bin",
            ["plugin"] = "plugin",
            ["id"] = "plugin",
        },
        OutputFlags);

    private static readonly OptionSet PlanOrBuildOptions = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["game"] = "game",
            ["game-dir"] = "game",
            ["path"] = "game",
            ["mods"] = "mods",
            ["mods-dir"] = "mods",
            ["output"] = "output",
            ["out-dir"] = "output",
            ["o"] = "output",
            ["renderer"] = "renderer",
            ["switch-smapi-root"] = "switch-smapi-root",
            ["switch-smapi-bin"] = "switch-smapi-bin",
            ["workdir"] = "workdir",
            ["overlay"] = "overlay",
            ["monogame-dll"] = "monogame-dll",
            ["content-readers"] = "content-readers",
            ["content-readers-cli"] = "content-readers-cli",
            ["save-serialization"] = "save-serialization",
            ["save-json-cli"] = "save-json-cli",
            ["smapi-dll"] = "smapi-dll",
            ["smapi-dir"] = "smapi-dir",
            ["version"] = "version",
            ["aot-mode"] = "aot-mode",
            ["scripts-dir"] = "scripts-dir",
            ["docker-image"] = "docker-image",
            ["inputs-dir"] = "inputs-dir",
            ["keys"] = "keys",
            ["content-dir"] = "content-dir",
            ["user-content"] = "user-content",
            ["link-dir"] = "link-dir",
            ["title-id"] = "title-id",
            ["title"] = "title",
            ["icon"] = "icon",
            ["key-generation"] = "key-generation",
            ["hacbrewpack"] = "hacbrewpack",
            ["hactool"] = "hactool",
            ["patcher-dll"] = "patcher-dll",
            ["gamepatcher-dll"] = "gamepatcher-dll",
            ["nativestubs-dll"] = "nativestubs-dll",
            ["baking-dll"] = "baking-dll",
            ["lz4-xnb-categories"] = "lz4-xnb-categories",
        },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["no-color"] = "no-color",
            ["verbose"] = "verbose",
            ["dry-run"] = "dry-run",
            ["allow-missing-overlay"] = "allow-missing-overlay",
            ["no-content-readers"] = "no-content-readers",
            ["json-saves"] = "json-saves",
            ["no-content"] = "no-content",
            ["no-mod-data"] = "no-mod-data",
            ["no-bake"] = "no-bake",
            ["lz4-xnb"] = "lz4-xnb",
            ["perf-logging"] = "perf-logging",
            ["no-perf-logging"] = "no-perf-logging",
            ["full-aot-inputs"] = "full-aot-inputs",
            ["minimal-aot-inputs"] = "minimal-aot-inputs",
            ["build-harmony"] = "build-harmony",
            ["transpilers"] = "transpilers",
            ["no-transpilers"] = "no-transpilers",
            ["fresh"] = "fresh",
            ["nsp"] = "nsp",
            ["no-content-root"] = "no-content-root",
            ["docker"] = "docker",
            ["no-docker"] = "no-docker",
            ["no-provision"] = "no-provision",
        },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["json"] = "json",
            ["content-root"] = "content-root",
        });

    private static readonly OptionSet NspOptions = new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["output"] = "output",
            ["out-dir"] = "output",
            ["o"] = "output",
            ["workdir"] = "workdir",
            ["version"] = "version",
            ["scripts-dir"] = "scripts-dir",
            ["docker-image"] = "docker-image",
            ["keys"] = "keys",
            ["content-dir"] = "content-dir",
            ["user-content"] = "user-content",
            ["link-dir"] = "link-dir",
            ["title-id"] = "title-id",
            ["title"] = "title",
            ["icon"] = "icon",
            ["key-generation"] = "key-generation",
            ["hacbrewpack"] = "hacbrewpack",
            ["hactool"] = "hactool",
            ["lz4-xnb-categories"] = "lz4-xnb-categories",
        },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["no-color"] = "no-color",
            ["verbose"] = "verbose",
            ["dry-run"] = "dry-run",
            ["no-content"] = "no-content",
            ["no-mod-data"] = "no-mod-data",
            ["lz4-xnb"] = "lz4-xnb",
            ["docker"] = "docker",
            ["no-docker"] = "no-docker",
        },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["json"] = "json",
        });

    private static readonly string[] BuildAotModes = ["fast", "optimized"];

    public static Result<CommandOptions> Parse(string[] args)
    {
        if (args.Length == 0)
        {
            return Result<CommandOptions>.Ok(new CommandOptions { Command = "help" });
        }

        if (args.Any(static argument => HelpFlags.Contains(argument, StringComparer.OrdinalIgnoreCase)))
        {
            return Result<CommandOptions>.Ok(new CommandOptions
            {
                Command = "help",
                HelpTopic = InferHelpTopic(args),
            });
        }

        if (VersionFlags.Contains(args[0], StringComparer.OrdinalIgnoreCase))
        {
            return Result<CommandOptions>.Ok(new CommandOptions { Command = "version" });
        }

        var command = args[0].ToLowerInvariant();
        var rest = Slice(args, 1);
        return command switch
        {
            "help" => Result<CommandOptions>.Ok(new CommandOptions
            {
                Command = "help",
                HelpTopic = rest.Length > 0 ? string.Join(' ', rest).ToLowerInvariant() : null,
            }),
            "version" => ParseSimple(rest, VersionOptions, "version"),
            "doctor" => ParseDoctor(rest),
            "provision" or "setup" => ParseSimple(rest, ProvisionOptions, "provision"),
            "inspect" => ParseGameInspect(rest),
            "game" => ParseGame(rest),
            "mods" => ParseMods(rest),
            "analyze" => ParseAnalyze(rest),
            "plugin" or "plugins" => ParsePlugin(rest),
            "plan" => ParsePlanOrBuild(rest, "plan"),
            "build" => ParsePlanOrBuild(rest, "build"),
            "nsp" => ParseNsp(rest),
            _ => Result<CommandOptions>.Fail($"Unknown command '{args[0]}'. Run 'stardewmapi-nx --help' for usage."),
        };
    }

    public static Result<Renderer> ParseRenderer(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Result<Renderer>.Ok(Renderer.Vulkan);
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "vulkan" or "vk" => Result<Renderer>.Ok(Renderer.Vulkan),
            "gl" or "opengl" or "gles" => Result<Renderer>.Ok(Renderer.Gl),
            _ => Result<Renderer>.Fail($"Unsupported renderer '{value}'. Use 'vulkan' or 'gl'."),
        };
    }

    public static string ToRendererName(Renderer renderer) =>
        renderer == Renderer.Gl ? "gl" : "vulkan";

    private static Result<CommandOptions> ParseSimple(IReadOnlyList<string> tokens, OptionSet set, string command)
    {
        var parsed = ParseTokens(tokens, set, allowPositionals: false);
        if (!parsed.IsSuccess)
        {
            return Result<CommandOptions>.Fail(parsed.Error!);
        }

        var raw = parsed.GetValueOrThrow();
        return Result<CommandOptions>.Ok(BuildFlagsOnlyOptions(raw, command));
    }

    private static Result<CommandOptions> ParseDoctor(IReadOnlyList<string> tokens)
    {
        var parsed = ParseTokens(tokens, DoctorOptions, allowPositionals: false);
        if (!parsed.IsSuccess)
        {
            return Result<CommandOptions>.Fail(parsed.Error!);
        }

        return BuildContextOptions(parsed.GetValueOrThrow(), "doctor");
    }

    private static Result<CommandOptions> ParseGameInspect(IReadOnlyList<string> tokens)
    {
        var parsed = ParseTokens(tokens, GameInspectOptions, allowPositionals: true);
        if (!parsed.IsSuccess)
        {
            return Result<CommandOptions>.Fail(parsed.Error!);
        }

        var raw = parsed.GetValueOrThrow();
        if (!TryGetSingle(raw, "game", out var game, out var error))
        {
            return Result<CommandOptions>.Fail(error!);
        }

        if (raw.Positionals.Count > 1)
        {
            return Result<CommandOptions>.Fail("Only one game directory may be specified.");
        }

        if (raw.Positionals.Count == 1)
        {
            if (game is not null)
            {
                return Result<CommandOptions>.Fail("Specify the game directory either positionally or with --path/--game, not both.");
            }

            game = raw.Positionals[0];
        }

        if (string.IsNullOrWhiteSpace(game))
        {
            return Result<CommandOptions>.Fail("Missing game path. Use 'game inspect --path <dir>'.");
        }

        var modsResult = GetModsValues(raw);
        if (!modsResult.IsSuccess)
        {
            return Result<CommandOptions>.Fail(modsResult.Error!);
        }

        return Result<CommandOptions>.Ok(new CommandOptions
        {
            Command = "game.inspect",
            GamePath = game,
            ModsPaths = modsResult.GetValueOrThrow(),
            Json = raw.Flags.Contains("json"),
            NoColor = raw.Flags.Contains("no-color"),
            Verbose = raw.Flags.Contains("verbose"),
        });
    }

    private static Result<CommandOptions> ParseGame(IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0)
        {
            return Result<CommandOptions>.Fail("Missing 'game' subcommand. Use 'game inspect --path <dir>'.");
        }

        var subcommand = tokens[0].ToLowerInvariant();
        if (subcommand == "inspect")
        {
            return ParseGameInspect(Slice(tokens, 1));
        }

        return Result<CommandOptions>.Fail($"Unknown game subcommand '{tokens[0]}'. Use 'game inspect --path <dir>'.");
    }

    private static Result<CommandOptions> ParseMods(IReadOnlyList<string> tokens)
    {
        var offset = 0;
        var validate = false;
        if (tokens.Count > 0 && !tokens[0].StartsWith("-", StringComparison.Ordinal))
        {
            var subcommand = tokens[0].ToLowerInvariant();
            if (subcommand is "inspect" or "scan" or "list")
            {
                offset = 1;
            }
            else if (subcommand == "validate")
            {
                offset = 1;
                validate = true;
            }
            else
            {
                return Result<CommandOptions>.Fail(
                    $"Unknown mods subcommand '{tokens[0]}'. Use 'mods inspect --path <dir>' or 'mods validate --mods <dir>'.");
            }
        }

        if (validate)
        {
            return ParseModsValidate(Slice(tokens, offset));
        }

        var parsed = ParseTokens(Slice(tokens, offset), ModsInspectOptions, allowPositionals: true);
        if (!parsed.IsSuccess)
        {
            return Result<CommandOptions>.Fail(parsed.Error!);
        }

        var raw = parsed.GetValueOrThrow();
        var mods = new List<string>();
        if (raw.Values.TryGetValue("mods", out var values))
        {
            foreach (var value in values)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return Result<CommandOptions>.Fail("Option '--path/--mods' requires a non-empty directory.");
                }

                mods.Add(value);
            }
        }

        foreach (var positional in raw.Positionals)
        {
            if (string.IsNullOrWhiteSpace(positional))
            {
                return Result<CommandOptions>.Fail("Mods directory must not be empty.");
            }

            mods.Add(positional);
        }

        if (mods.Count == 0)
        {
            return Result<CommandOptions>.Fail("Provide at least one mod directory with --path <dir> or as a positional argument.");
        }

        return Result<CommandOptions>.Ok(new CommandOptions
        {
            Command = "mods.inspect",
            ModsPaths = mods,
            Json = raw.Flags.Contains("json"),
            NoColor = raw.Flags.Contains("no-color"),
            Verbose = raw.Flags.Contains("verbose"),
        });
    }

    private static Result<CommandOptions> ParseModsValidate(IReadOnlyList<string> tokens)
    {
        var parsed = ParseTokens(tokens, ModsValidateOptions, allowPositionals: true);
        if (!parsed.IsSuccess)
        {
            return Result<CommandOptions>.Fail(parsed.Error!);
        }

        var raw = parsed.GetValueOrThrow();
        if (!TryGetSingle(raw, "game", out var game, out var error))
        {
            return Result<CommandOptions>.Fail(error!);
        }

        if (game is not null && string.IsNullOrWhiteSpace(game))
        {
            return Result<CommandOptions>.Fail("Option '--game' requires a non-empty value.");
        }

        var modsResult = GetModsValues(raw);
        if (!modsResult.IsSuccess)
        {
            return Result<CommandOptions>.Fail(modsResult.Error!);
        }

        var mods = new List<string>(modsResult.GetValueOrThrow());
        foreach (var positional in raw.Positionals)
        {
            if (string.IsNullOrWhiteSpace(positional))
            {
                return Result<CommandOptions>.Fail("Mods directory must not be empty.");
            }

            mods.Add(positional);
        }

        if (mods.Count == 0)
        {
            return Result<CommandOptions>.Fail("Provide at least one mod directory with --mods <dir>.");
        }

        return Result<CommandOptions>.Ok(new CommandOptions
        {
            Command = "mods.validate",
            GamePath = game,
            ModsPaths = mods,
            SkipAnalyze = raw.Flags.Contains("skip-analyze"),
            Json = HasJson(raw),
            JsonOutputPath = GetJsonOutputPath(raw),
            NoColor = raw.Flags.Contains("no-color"),
            Verbose = raw.Flags.Contains("verbose"),
        });
    }

    private static Result<CommandOptions> ParseAnalyze(IReadOnlyList<string> tokens)
    {
        var parsed = ParseTokens(tokens, AnalyzeOptions, allowPositionals: true);
        if (!parsed.IsSuccess)
        {
            return Result<CommandOptions>.Fail(parsed.Error!);
        }

        var raw = parsed.GetValueOrThrow();
        var modsResult = GetModsValues(raw);
        if (!modsResult.IsSuccess)
        {
            return Result<CommandOptions>.Fail(modsResult.Error!);
        }

        var assemblies = new List<string>();
        if (raw.Values.TryGetValue("assembly", out var values))
        {
            foreach (var value in values)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return Result<CommandOptions>.Fail("Option '--assembly' requires a non-empty path.");
                }

                assemblies.Add(value);
            }
        }

        foreach (var positional in raw.Positionals)
        {
            if (string.IsNullOrWhiteSpace(positional))
            {
                return Result<CommandOptions>.Fail("Assembly path must not be empty.");
            }

            assemblies.Add(positional);
        }

        var mods = modsResult.GetValueOrThrow();
        if (mods.Count == 0 && assemblies.Count == 0)
        {
            return Result<CommandOptions>.Fail(
                "Provide at least one mod directory (--mods <dir>) or assembly (--assembly <path> or -- <path.dll>).");
        }

        return Result<CommandOptions>.Ok(new CommandOptions
        {
            Command = "analyze",
            ModsPaths = mods,
            AssemblyPaths = assemblies,
            Json = HasJson(raw),
            JsonOutputPath = GetJsonOutputPath(raw),
            NoColor = raw.Flags.Contains("no-color"),
            Verbose = raw.Flags.Contains("verbose"),
        });
    }

    private static Result<CommandOptions> ParsePlugin(IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0)
        {
            return Result<CommandOptions>.Fail("Missing plugin subcommand. Use 'plugin list' or 'plugin probe [id]'.");
        }

        var subcommand = tokens[0].ToLowerInvariant();
        var rest = Slice(tokens, 1);
        if (subcommand == "list")
        {
            var parsedList = ParseTokens(rest, PluginListOptions, allowPositionals: false);
            if (!parsedList.IsSuccess)
            {
                return Result<CommandOptions>.Fail(parsedList.Error!);
            }

            return Result<CommandOptions>.Ok(BuildFlagsOnlyOptions(parsedList.GetValueOrThrow(), "plugin.list"));
        }

        if (subcommand == "probe")
        {
            var parsedProbe = ParseTokens(rest, PluginProbeOptions, allowPositionals: true);
            if (!parsedProbe.IsSuccess)
            {
                return Result<CommandOptions>.Fail(parsedProbe.Error!);
            }

            var raw = parsedProbe.GetValueOrThrow();
            var built = BuildContextOptions(raw, "plugin.probe", includePlugin: true);
            if (!built.IsSuccess)
            {
                return built;
            }

            var options = built.GetValueOrThrow();
            if (raw.Positionals.Count > 1)
            {
                return Result<CommandOptions>.Fail("Only one plugin id may be specified.");
            }

            var positionalId = raw.Positionals.Count == 1 ? raw.Positionals[0] : null;
            if (options.PluginId is not null && positionalId is not null)
            {
                return Result<CommandOptions>.Fail("Specify the plugin id either positionally or with --plugin, not both.");
            }

            if (positionalId is not null)
            {
                if (string.IsNullOrWhiteSpace(positionalId))
                {
                    return Result<CommandOptions>.Fail("Plugin id must not be empty.");
                }

                options = options with { PluginId = positionalId };
            }

            return Result<CommandOptions>.Ok(options);
        }

        return Result<CommandOptions>.Fail($"Unknown plugin subcommand '{tokens[0]}'. Use 'plugin list' or 'plugin probe [id]'.");
    }

    private static Result<CommandOptions> ParsePlanOrBuild(IReadOnlyList<string> tokens, string command)
    {
        var parsed = ParseTokens(tokens, PlanOrBuildOptions, allowPositionals: false);
        if (!parsed.IsSuccess)
        {
            return Result<CommandOptions>.Fail(parsed.Error!);
        }

        return BuildContextOptions(parsed.GetValueOrThrow(), command);
    }

    private static Result<CommandOptions> ParseNsp(IReadOnlyList<string> tokens)
    {
        var parsed = ParseTokens(tokens, NspOptions, allowPositionals: false);
        if (!parsed.IsSuccess)
        {
            return Result<CommandOptions>.Fail(parsed.Error!);
        }

        return BuildContextOptions(parsed.GetValueOrThrow(), "nsp");
    }

    private static CommandOptions BuildFlagsOnlyOptions(ParsedTokens raw, string command) =>
        new()
        {
            Command = command,
            Json = raw.Flags.Contains("json"),
            NoColor = raw.Flags.Contains("no-color"),
            Verbose = raw.Flags.Contains("verbose"),
            DryRun = raw.Flags.Contains("dry-run"),
        };

    private static Result<CommandOptions> BuildContextOptions(
        ParsedTokens raw,
        string command,
        bool includePlugin = false)
    {
        if (!TryGetSingle(raw, "game", out var game, out var error) ||
            !TryGetSingle(raw, "output", out var output, out error) ||
            !TryGetSingle(raw, "renderer", out var rendererText, out error) ||
            !TryGetSingle(raw, "switch-smapi-root", out var switchSmapiRoot, out error) ||
            !TryGetSingle(raw, "switch-smapi-bin", out var switchSmapiBin, out error) ||
            !TryGetSingle(raw, "workdir", out var workdir, out error) ||
            !TryGetSingle(raw, "overlay", out var overlay, out error) ||
            !TryGetSingle(raw, "emulator", out var emulator, out error) ||
            !TryGetSingle(raw, "monogame-dll", out var monogameDll, out error) ||
            !TryGetSingle(raw, "content-readers", out var contentReaders, out error) ||
            !TryGetSingle(raw, "content-readers-cli", out var contentReadersCli, out error) ||
            !TryGetSingle(raw, "save-serialization", out var saveSerialization, out error) ||
            !TryGetSingle(raw, "save-json-cli", out var saveJsonCli, out error) ||
            !TryGetSingle(raw, "smapi-dll", out var smapiDll, out error) ||
            !TryGetSingle(raw, "smapi-dir", out var smapiDir, out error) ||
            !TryGetSingle(raw, "version", out var version, out error) ||
            !TryGetSingle(raw, "aot-mode", out var aotMode, out error) ||
            !TryGetSingle(raw, "scripts-dir", out var scriptsDir, out error) ||
            !TryGetSingle(raw, "docker-image", out var dockerImage, out error) ||
            !TryGetSingle(raw, "inputs-dir", out var inputsDir, out error) ||
            !TryGetSingle(raw, "keys", out var keys, out error) ||
            !TryGetSingle(raw, "content-dir", out var contentDir, out error) ||
            !TryGetSingle(raw, "link-dir", out var linkDir, out error) ||
            !TryGetSingle(raw, "title-id", out var titleId, out error) ||
            !TryGetSingle(raw, "title", out var title, out error) ||
            !TryGetSingle(raw, "icon", out var icon, out error) ||
            !TryGetSingle(raw, "key-generation", out var keyGeneration, out error) ||
            !TryGetSingle(raw, "hacbrewpack", out var hacbrewpack, out error) ||
            !TryGetSingle(raw, "hactool", out var hactool, out error) ||
            !TryGetSingle(raw, "patcher-dll", out var patcherDll, out error) ||
            !TryGetSingle(raw, "gamepatcher-dll", out var gamePatcherDll, out error) ||
            !TryGetSingle(raw, "nativestubs-dll", out var nativeStubsDll, out error) ||
            !TryGetSingle(raw, "baking-dll", out var bakingDll, out error) ||
            !TryGetSingle(raw, "lz4-xnb-categories", out var lz4XnbCategories, out error) ||
            !TryGetSingle(raw, "content-root", out var contentRootValue, out error))
        {
            return Result<CommandOptions>.Fail(error!);
        }

        string? pluginId = null;
        if (includePlugin && !TryGetSingle(raw, "plugin", out pluginId, out error))
        {
            return Result<CommandOptions>.Fail(error!);
        }

        var nonEmptyChecks = new (string Name, string? Value)[]
        {
            ("--game/--game-dir/--path", game),
            ("--output/--out-dir", output),
            ("--switch-smapi-root", switchSmapiRoot),
            ("--switch-smapi-bin", switchSmapiBin),
            ("--workdir", workdir),
            ("--overlay", overlay),
            ("--emulator", emulator),
            ("--monogame-dll", monogameDll),
            ("--content-readers", contentReaders),
            ("--content-readers-cli", contentReadersCli),
            ("--save-serialization", saveSerialization),
            ("--save-json-cli", saveJsonCli),
            ("--smapi-dll", smapiDll),
            ("--smapi-dir", smapiDir),
            ("--version", version),
            ("--aot-mode", aotMode),
            ("--scripts-dir", scriptsDir),
            ("--docker-image", dockerImage),
            ("--inputs-dir", inputsDir),
            ("--keys", keys),
            ("--content-dir", contentDir),
            ("--link-dir", linkDir),
            ("--title-id", titleId),
            ("--title", title),
            ("--icon", icon),
            ("--key-generation", keyGeneration),
            ("--hacbrewpack", hacbrewpack),
            ("--hactool", hactool),
            ("--patcher-dll", patcherDll),
            ("--gamepatcher-dll", gamePatcherDll),
            ("--nativestubs-dll", nativeStubsDll),
            ("--baking-dll", bakingDll),
            ("--lz4-xnb-categories", lz4XnbCategories),
            ("--content-root", contentRootValue),
        };
        foreach (var (name, value) in nonEmptyChecks)
        {
            if (value is not null && string.IsNullOrWhiteSpace(value))
            {
                return Result<CommandOptions>.Fail($"Option '{name}' requires a non-empty value.");
            }
        }

        var contentRootFlag = raw.Flags.Contains("content-root");
        if (contentRootFlag && contentRootValue is not null)
        {
            return Result<CommandOptions>.Fail("Option '--content-root' can only be specified once.");
        }

        if (lz4XnbCategories is not null && !raw.Flags.Contains("lz4-xnb"))
        {
            return Result<CommandOptions>.Fail("Option '--lz4-xnb-categories' requires '--lz4-xnb'.");
        }

        var perfLogging = raw.Flags.Contains("perf-logging");
        var noPerfLogging = raw.Flags.Contains("no-perf-logging");
        if (perfLogging && noPerfLogging)
        {
            return Result<CommandOptions>.Fail("Options '--perf-logging' and '--no-perf-logging' are mutually exclusive.");
        }

        var noContentRoot = raw.Flags.Contains("no-content-root");
        if (noContentRoot && (contentRootFlag || contentRootValue is not null))
        {
            return Result<CommandOptions>.Fail("Options '--content-root' and '--no-content-root' are mutually exclusive.");
        }

        if (raw.Flags.Contains("transpilers") && raw.Flags.Contains("no-transpilers"))
        {
            return Result<CommandOptions>.Fail("Options '--transpilers' and '--no-transpilers' are mutually exclusive.");
        }

        if (includePlugin && pluginId is not null && string.IsNullOrWhiteSpace(pluginId))
        {
            return Result<CommandOptions>.Fail("Option '--plugin' requires a non-empty value.");
        }

        var fullAotInputs = raw.Flags.Contains("full-aot-inputs");
        var minimalAotInputs = raw.Flags.Contains("minimal-aot-inputs");
        if (fullAotInputs && minimalAotInputs)
        {
            return Result<CommandOptions>.Fail("Options '--full-aot-inputs' and '--minimal-aot-inputs' are mutually exclusive.");
        }

        var normalizedAotMode = "fast";
        if (aotMode is not null)
        {
            normalizedAotMode = aotMode.Trim().ToLowerInvariant();
            if (!BuildAotModes.Contains(normalizedAotMode, StringComparer.Ordinal))
            {
                return Result<CommandOptions>.Fail(
                    $"Invalid --aot-mode '{aotMode}'. Use one of: {string.Join(", ", BuildAotModes)}.");
            }
        }

        var useDocker = raw.Flags.Contains("docker");
        var noDocker = raw.Flags.Contains("no-docker");
        if (useDocker && noDocker)
        {
            return Result<CommandOptions>.Fail("Options '--docker' and '--no-docker' are mutually exclusive.");
        }

        var rendererResult = ParseRenderer(rendererText);
        if (!rendererResult.IsSuccess)
        {
            return Result<CommandOptions>.Fail(rendererResult.Error!);
        }

        var modsResult = GetModsValues(raw);
        if (!modsResult.IsSuccess)
        {
            return Result<CommandOptions>.Fail(modsResult.Error!);
        }

        var userContentResult = GetRepeatedValues(raw, "user-content");
        if (!userContentResult.IsSuccess)
        {
            return Result<CommandOptions>.Fail(userContentResult.Error!);
        }

        return Result<CommandOptions>.Ok(new CommandOptions
        {
            Command = command,
            GamePath = game,
            ModsPaths = modsResult.GetValueOrThrow(),
            OutputDir = output,
            Renderer = rendererResult.GetValueOrThrow(),
            SwitchSmapiRoot = switchSmapiRoot,
            SwitchSmapiBinDir = switchSmapiBin,
            Workdir = workdir,
            OverlayDir = overlay,
            AllowMissingOverlay = raw.Flags.Contains("allow-missing-overlay"),
            EmulatorPath = emulator,
            DryRun = raw.Flags.Contains("dry-run"),
            NoProvision = raw.Flags.Contains("no-provision"),
            MonogameDll = monogameDll,
            ContentReadersDll = contentReaders,
            NoContentReaders = raw.Flags.Contains("no-content-readers"),
            ContentReadersCli = contentReadersCli,
            SaveSerializationDll = saveSerialization,
            JsonSaves = raw.Flags.Contains("json-saves"),
            SaveJsonCli = saveJsonCli,
            SmapiDll = smapiDll,
            SmapiDir = smapiDir,
            NoBake = raw.Flags.Contains("no-bake"),
            FullAotInputs = fullAotInputs,
            MinimalAotInputs = minimalAotInputs,
            BuildHarmony = raw.Flags.Contains("build-harmony"),
            Transpilers = raw.Flags.Contains("no-transpilers") ? "off" : raw.Flags.Contains("transpilers") ? "on" : null,
            Version = version,
            Fresh = raw.Flags.Contains("fresh"),
            AotMode = normalizedAotMode,
            ScriptsDir = scriptsDir,
            DockerMode = useDocker ? "always" : noDocker ? "never" : null,
            DockerImage = dockerImage,
            InputsDir = inputsDir,
            Nsp = raw.Flags.Contains("nsp"),
            Lz4Xnb = raw.Flags.Contains("lz4-xnb"),
            Lz4XnbCategories = lz4XnbCategories,
            PerfLogging = perfLogging,
            NoPerfLogging = noPerfLogging,
            ContentRoot = contentRootValue ?? (contentRootFlag ? NspSupport.DefaultContentRoot : null),
            NoContentRoot = noContentRoot,
            KeysPath = keys,
            ContentDir = contentDir,
            NoContent = raw.Flags.Contains("no-content"),
            UserContentDirs = userContentResult.GetValueOrThrow(),
            LinkDir = linkDir,
            TitleId = titleId,
            Title = title,
            IconPath = icon,
            KeyGeneration = keyGeneration,
            HacbrewpackPath = hacbrewpack,
            HactoolPath = hactool,
            NoModData = raw.Flags.Contains("no-mod-data"),
            PatcherDll = patcherDll,
            GamePatcherDll = gamePatcherDll,
            NativeStubsDll = nativeStubsDll,
            BakingDll = bakingDll,
            Json = HasJson(raw),
            JsonOutputPath = GetJsonOutputPath(raw),
            NoColor = raw.Flags.Contains("no-color"),
            Verbose = raw.Flags.Contains("verbose"),
            PluginId = pluginId,
        });
    }

    private static bool HasJson(ParsedTokens raw) =>
        raw.Flags.Contains("json") || raw.Values.ContainsKey("json");

    private static string? GetJsonOutputPath(ParsedTokens raw) =>
        raw.Values.TryGetValue("json", out var values) && values.Count > 0 ? values[^1] : null;

    private static Result<IReadOnlyList<string>> GetModsValues(ParsedTokens raw)
    {
        var mods = new List<string>();
        if (raw.Values.TryGetValue("mods", out var values))
        {
            foreach (var value in values)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return Result<IReadOnlyList<string>>.Fail("Option '--mods/--mods-dir' requires a non-empty directory.");
                }

                mods.Add(value);
            }
        }

        return Result<IReadOnlyList<string>>.Ok(mods);
    }

    private static Result<IReadOnlyList<string>> GetRepeatedValues(ParsedTokens raw, string key)
    {
        var values = new List<string>();
        if (!raw.Values.TryGetValue(key, out var rawValues))
        {
            return Result<IReadOnlyList<string>>.Ok(values);
        }

        foreach (var value in rawValues)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return Result<IReadOnlyList<string>>.Fail($"Option '--{key}' requires a non-empty value.");
            }

            values.Add(value);
        }

        return Result<IReadOnlyList<string>>.Ok(values);
    }

    private static Result<ParsedTokens> ParseTokens(IReadOnlyList<string> tokens, OptionSet set, bool allowPositionals)
    {
        var values = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var positionals = new List<string>();

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token == "--")
            {
                if (!allowPositionals)
                {
                    return Result<ParsedTokens>.Fail("Unexpected '--'.");
                }

                for (var restIndex = index + 1; restIndex < tokens.Count; restIndex++)
                {
                    positionals.Add(tokens[restIndex]);
                }

                break;
            }

            if (token.Length > 1 && token[0] == '-')
            {
                var text = token.StartsWith("--", StringComparison.Ordinal) ? token[2..] : token[1..];
                if (text.Length == 0)
                {
                    return Result<ParsedTokens>.Fail("Invalid option '-'.");
                }

                string name;
                string? inlineValue = null;
                var equalsIndex = text.IndexOf('=', StringComparison.Ordinal);
                if (equalsIndex >= 0)
                {
                    name = text[..equalsIndex];
                    inlineValue = text[(equalsIndex + 1)..];
                }
                else
                {
                    name = text;
                }

                if (set.FlagOptions.TryGetValue(name, out var canonicalFlag))
                {
                    if (inlineValue is not null)
                    {
                        return Result<ParsedTokens>.Fail($"Option '--{name}' does not take a value.");
                    }

                    flags.Add(canonicalFlag);
                    continue;
                }

                if (set.OptionalValueOptions is not null &&
                    set.OptionalValueOptions.TryGetValue(name, out var canonicalOptional))
                {
                    string? optionalValue;
                    if (inlineValue is not null)
                    {
                        if (string.IsNullOrWhiteSpace(inlineValue))
                        {
                            return Result<ParsedTokens>.Fail($"Option '--{name}' requires a non-empty value when '=' is used.");
                        }

                        optionalValue = inlineValue;
                    }
                    else if (index + 1 < tokens.Count &&
                             (tokens[index + 1] == "-" ||
                              !(tokens[index + 1].Length > 1 && tokens[index + 1][0] == '-')))
                    {
                        index++;
                        optionalValue = tokens[index];
                    }
                    else
                    {
                        optionalValue = null;
                    }

                    if (string.IsNullOrEmpty(optionalValue) || optionalValue == "-")
                    {
                        flags.Add(canonicalOptional);
                    }
                    else
                    {
                        if (!values.TryGetValue(canonicalOptional, out var optionalList))
                        {
                            optionalList = [];
                            values[canonicalOptional] = optionalList;
                        }

                        optionalList.Add(optionalValue);
                    }

                    continue;
                }

                if (set.ValueOptions.TryGetValue(name, out var canonicalValue))
                {
                    string value;
                    if (inlineValue is not null)
                    {
                        value = inlineValue;
                    }
                    else if (index + 1 < tokens.Count && !(tokens[index + 1].Length > 1 && tokens[index + 1][0] == '-'))
                    {
                        index++;
                        value = tokens[index];
                    }
                    else
                    {
                        return Result<ParsedTokens>.Fail($"Option '--{name}' requires a value.");
                    }

                    if (!values.TryGetValue(canonicalValue, out var list))
                    {
                        list = [];
                        values[canonicalValue] = list;
                    }

                    list.Add(value);
                    continue;
                }

                return Result<ParsedTokens>.Fail($"Unknown option '{token}'.");
            }

            if (!allowPositionals)
            {
                return Result<ParsedTokens>.Fail($"Unexpected argument '{token}'.");
            }

            positionals.Add(token);
        }

        return Result<ParsedTokens>.Ok(new ParsedTokens(values, flags, positionals));
    }

    private static bool TryGetSingle(ParsedTokens raw, string key, out string? value, out string? error)
    {
        value = null;
        error = null;
        if (!raw.Values.TryGetValue(key, out var list) || list.Count == 0)
        {
            return true;
        }

        if (list.Count > 1)
        {
            error = $"Option '--{key}' can only be specified once.";
            return false;
        }

        value = list[0];
        return true;
    }

    private static string[] Slice(IReadOnlyList<string> args, int start)
    {
        if (args.Count <= start)
        {
            return [];
        }

        var result = new string[args.Count - start];
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = args[start + index];
        }

        return result;
    }

    private static string? InferHelpTopic(string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith('-', StringComparison.Ordinal))
        {
            return null;
        }

        var command = args[0].ToLowerInvariant();
        if (args.Length > 1 && !args[1].StartsWith('-', StringComparison.Ordinal))
        {
            var subcommand = args[1].ToLowerInvariant();
            return (command, subcommand) switch
            {
                ("game", "inspect") => "game-inspect",
                ("plugin", "list") or ("plugins", "list") => "plugin-list",
                ("plugin", "probe") or ("plugins", "probe") => "plugin-probe",
                ("mods", "validate") => "mods-validate",
                ("mods", "inspect") or ("mods", "scan") or ("mods", "list") => "mods-inspect",
                _ => command,
            };
        }

        return command switch
        {
            "inspect" => "game-inspect",
            "plugins" => "plugin",
            _ => command,
        };
    }

    private sealed record ParsedTokens(
        Dictionary<string, List<string>> Values,
        HashSet<string> Flags,
        List<string> Positionals);
}
