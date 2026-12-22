using System.Text.Json;

namespace StardewMAPI.Nx.Packaging.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage(Console.Error);
            return 2;
        }

        switch (args[0])
        {
            case "-h":
            case "--help":
            case "help":
                PrintUsage(Console.Out);
                return 0;
            case "plan-hash":
                return await RunPlanHashAsync(args[1..]).ConfigureAwait(false);
            case "package":
                return await RunPackageAsync(args[1..]).ConfigureAwait(false);
            default:
                Console.Error.WriteLine($"error: unknown command '{args[0]}'.");
                PrintUsage(Console.Error);
                return 2;
        }
    }

    private static async Task<int> RunPlanHashAsync(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("error: 'plan-hash' expects exactly one <plan.json> argument.");
            return 2;
        }

        try
        {
            var json = await File.ReadAllTextAsync(args[0]).ConfigureAwait(false);
            var plan = PackagingJson.DeserializePlan(json);
            Console.Out.WriteLine(PlanHash.Compute(plan));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunPackageAsync(string[] args)
    {
        string? game = null;
        string? output = null;
        string? modsManifestPath = null;
        string? nro = null;
        string? overlay = null;
        string? contentSource = null;
        var userContentDirs = new List<string>();
        string? gameVersion = null;
        string? monoVersion = null;
        string? smapiVersion = null;
        string? toolVersion = null;
        var rendererText = "vulkan";
        var dryRun = false;
        var parseErrors = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "--help")
            {
                PrintUsage(Console.Out);
                return 0;
            }

            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                parseErrors.Add($"Unexpected argument '{arg}'.");
                continue;
            }

            string name;
            string? inlineValue = null;
            var equalsIndex = arg.IndexOf('=');
            if (equalsIndex > 0)
            {
                name = arg[..equalsIndex];
                inlineValue = arg[(equalsIndex + 1)..];
            }
            else
            {
                name = arg;
            }

            string? NextValue()
            {
                if (inlineValue is not null)
                {
                    return inlineValue;
                }

                if (i + 1 >= args.Length)
                {
                    parseErrors.Add($"Option '{name}' requires a value.");
                    return null;
                }

                return args[++i];
            }

            switch (name)
            {
                case "--game":
                    game = NextValue();
                    break;
                case "--output":
                    output = NextValue();
                    break;
                case "--mods-manifest":
                    modsManifestPath = NextValue();
                    break;
                case "--nro":
                    nro = NextValue();
                    break;
                case "--overlay":
                    overlay = NextValue();
                    break;
                case "--content-source":
                    contentSource = NextValue();
                    break;
                case "--user-content":
                    var userContentValue = NextValue();
                    if (userContentValue is not null)
                    {
                        userContentDirs.Add(userContentValue);
                    }

                    break;
                case "--renderer":
                    rendererText = NextValue() ?? rendererText;
                    break;
                case "--game-version":
                    gameVersion = NextValue();
                    break;
                case "--mono-version":
                    monoVersion = NextValue();
                    break;
                case "--smapi-version":
                    smapiVersion = NextValue();
                    break;
                case "--tool-version":
                    toolVersion = NextValue();
                    break;
                case "--dry-run":
                    if (inlineValue is null)
                    {
                        dryRun = true;
                    }
                    else if (bool.TryParse(inlineValue, out var parsedDryRun))
                    {
                        dryRun = parsedDryRun;
                    }
                    else
                    {
                        parseErrors.Add($"Option '--dry-run' expects 'true' or 'false', got '{inlineValue}'.");
                    }

                    break;
                default:
                    parseErrors.Add($"Unknown option '{name}'.");
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(game))
        {
            parseErrors.Add("Missing required option '--game <dir>'.");
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            parseErrors.Add("Missing required option '--output <dir>'.");
        }

        if (string.IsNullOrWhiteSpace(modsManifestPath))
        {
            parseErrors.Add("Missing required option '--mods-manifest <json>'.");
        }

        if (!RendererNames.TryParse(rendererText, out var renderer))
        {
            parseErrors.Add($"Invalid renderer '{rendererText}'. Expected 'vulkan' or 'opengl'.");
        }

        if (parseErrors.Count > 0)
        {
            foreach (var error in parseErrors)
            {
                Console.Error.WriteLine($"error: {error}");
            }

            PrintUsage(Console.Error);
            return 2;
        }

        IReadOnlyList<ModManifest> manifests;
        try
        {
            var manifestJson = await File.ReadAllTextAsync(modsManifestPath!).ConfigureAwait(false);
            manifests = PackagingJson.DeserializeModManifests(manifestJson);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"error: could not read mods manifest '{modsManifestPath}': {ex.Message}");
            return 1;
        }

        var options = new PayloadBuildOptions
        {
            OutputDir = output!,
            GamePath = game!,
            ContentSourceDir = contentSource,
            UserContentDirs = userContentDirs,
            NativeNroPath = nro,
            SwitchOverlayDir = overlay,
            ModManifest = manifests,
            Renderer = renderer,
            DryRun = dryRun,
            GameVersion = gameVersion,
            MonoVersion = monoVersion,
            SmapiVersion = smapiVersion,
            ToolVersion = toolVersion,
        };

        var result = await SdPayloadBuilder.BuildAsync(options).ConfigureAwait(false);

        foreach (var warning in result.Warnings)
        {
            Console.Error.WriteLine($"warning: {warning}");
        }

        if (!result.Success)
        {
            foreach (var error in result.Errors)
            {
                Console.Error.WriteLine($"error: {error}");
            }

            return 1;
        }

        Console.Out.WriteLine(result.DryRun
            ? $"Dry run succeeded: {result.Files.Count} planned file(s), {result.TotalBytes} byte(s)."
            : $"Package succeeded: {result.Files.Count} file(s), {result.TotalBytes} byte(s).");
        Console.Out.WriteLine($"Output: {result.OutputDir}");
        Console.Out.WriteLine($"Plan hash: {result.PlanHash}");

        if (result.DryRun)
        {
            foreach (var file in result.Files)
            {
                Console.Out.WriteLine($"  planned {file.RelativePath} ({file.SizeBytes} bytes)");
            }
        }

        return 0;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("StardewMAPI.Nx.Packaging.Cli - StardewMAPI-nx SD payload packaging utility");
        writer.WriteLine();
        writer.WriteLine("Usage:");
        writer.WriteLine("  StardewMAPI.Nx.Packaging.Cli plan-hash <plan.json>");
        writer.WriteLine("  StardewMAPI.Nx.Packaging.Cli package --game <dir> --output <dir> --mods-manifest <json>");
        writer.WriteLine("                                    [--nro <path>] [--overlay <dir>] [--renderer vulkan|opengl]");
        writer.WriteLine("                                    [--content-source <dir>] [--user-content <dir> ...] [--game-version <ver>]");
        writer.WriteLine("                                    [--mono-version <ver>] [--smapi-version <ver>]");
        writer.WriteLine("                                    [--tool-version <ver>] [--dry-run]");
        writer.WriteLine();
        writer.WriteLine("Commands:");
        writer.WriteLine("  plan-hash   Compute the deterministic SHA-256 hash of a build-plan JSON file.");
        writer.WriteLine("  package     Build the SD-card payload (or plan it with --dry-run).");
        writer.WriteLine();
        writer.WriteLine("The mods manifest JSON may be a top-level array of mod entries or an object");
        writer.WriteLine("with a 'mods' array. Mod entry fields: id, name, version, dll, orderIndex,");
        writer.WriteLine("contentPack, flags, contentPackFor, contentPacks.");
    }
}
