using System.Text.RegularExpressions;
using StardewMAPI.Nx.Gui.Core;

namespace StardewMAPI.Nx.Gui.Core.Tests;

internal sealed class TemporaryDirectory : IDisposable
{
    public string Path { get; }

    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "StardewMAPI-nx-gui-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal sealed class FakeProbe : ISystemProbe
{
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _binaryFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unwritable = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ProcessProbeResult> _runs = new(StringComparer.Ordinal);

    public bool IsWindows { get; set; } = true;

    public bool IsMacOS { get; set; }

    public void AddFile(string path, string content = "") => _files[Normalize(path)] = content;

    public void AddBytes(string path, byte[] content) => _binaryFiles[Normalize(path)] = content;

    public void AddDirectory(string path) => _directories.Add(TrimEnd(Normalize(path)));

    public void RemoveFile(string path)
    {
        var key = Normalize(path);
        _files.Remove(key);
        _binaryFiles.Remove(key);
    }

    public void RemoveDirectory(string path) => _directories.Remove(TrimEnd(Normalize(path)));

    public void MarkUnwritable(string path) => _unwritable.Add(TrimEnd(Normalize(path)));

    public void SetRun(string fileName, IReadOnlyList<string> arguments, ProcessProbeResult result) =>
        _runs[RunKey(fileName, arguments)] = result;

    public bool FileExists(string path)
    {
        var key = Normalize(path);
        return _files.ContainsKey(key) || _binaryFiles.ContainsKey(key);
    }

    public bool DirectoryExists(string path) => _directories.Contains(TrimEnd(Normalize(path)));

    public IReadOnlyList<string> GetDirectories(string path)
    {
        var parent = TrimEnd(Normalize(path));
        return _directories
            .Where(dir => string.Equals(GetParent(dir), parent, StringComparison.OrdinalIgnoreCase))
            .OrderBy(dir => dir, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public IReadOnlyList<string> FindFiles(string directory, string searchPattern, bool recursive)
    {
        var root = TrimEnd(Normalize(directory));
        var pattern = "^" + Regex.Escape(searchPattern).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$";
        var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return _files.Keys
            .Concat(_binaryFiles.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(file =>
            {
                var parent = GetParent(file);
                var inDirectory = recursive
                    ? parent.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(parent, root, StringComparison.OrdinalIgnoreCase);
                return inDirectory && regex.IsMatch(System.IO.Path.GetFileName(file));
            })
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public bool IsWritableDirectory(string path) => !_unwritable.Contains(TrimEnd(Normalize(path)));

    public string? ReadAllText(string path) => _files.TryGetValue(Normalize(path), out var content) ? content : null;

    public byte[]? ReadAllBytes(string path) => _binaryFiles.TryGetValue(Normalize(path), out var bytes) ? bytes : null;

    public ProcessProbeResult Run(string fileName, IReadOnlyList<string> arguments, int timeoutMs = 8000, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ProcessProbeResult.NotFound;
        }

        if (_runs.TryGetValue(RunKey(fileName, arguments), out var result))
        {
            return result;
        }

        return _runs.TryGetValue("*" + fileName, out var fallback) ? fallback : ProcessProbeResult.NotFound;
    }

    private static string Normalize(string path) => System.IO.Path.GetFullPath(path);

    private static string TrimEnd(string path) => path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);

    private static string GetParent(string path) => System.IO.Path.GetDirectoryName(path) ?? string.Empty;

    private static string RunKey(string fileName, IReadOnlyList<string> arguments) =>
        fileName + "|" + string.Join("|", arguments);
}

internal static class TestIcons
{
    /// <summary>Synthetic JPEG: SOI, APP0 (JFIF), SOF0 with the given size, EOI.</summary>
    public static byte[] Jpeg(int width, int height)
    {
        var bytes = new List<byte>
        {
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
            0xFF, 0xC0, 0x00, 0x11, 0x08,
            (byte)(height >> 8), (byte)(height & 0xFF),
            (byte)(width >> 8), (byte)(width & 0xFF),
            0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01,
            0xFF, 0xD9,
        };
        return [.. bytes];
    }
}

internal sealed class FakeRepo
{
    public const string BaselineHelp = """
        stardewmapi-nx build [--game-dir <dir>] [--mods-dir <dir> ...] [--workdir <dir>] [--output <dir>] [options]

        Options:
          --game-dir <dir>              Stardew Valley install directory
          --mods-dir <dir>              Mod root directory
          --workdir <dir>               Work/cache directory
          --out-dir <dir>               Output directory
          --version <value>             Version string (default 1.00)
          --minimal-aot-inputs          Collect minimal mod AOT inputs (recommended)
          --full-aot-inputs             Collect all mod AOT inputs
          --no-content-readers          Skip ContentReaders.dll generation
          --fresh                       Re-run stage_prepare.sh with --clean
          --inputs-dir <dir>            Link inputs directory
          --docker / --no-docker        Force or disable Docker wrapping
          --docker-image <image>        Toolchain image
          --no-color                    Disable ANSI colors
          --perf-logging                Force stage_patch performance diagnostics
          --no-perf-logging             Disable stage_patch performance diagnostics
        """;

    public const string NspHelp = BaselineHelp + """

          --nsp                         Build a single installable NSP
          --keys <path>                 prod.keys (read-only)
          --title-id <hex>              Title id (default 0100535444570000)
          --title <name>                NACP title name
          --icon <path>                 256x256 JPEG icon
          --content-root <value>        Content root
          --json-saves                  Generate SaveSerialization.dll and enable the json-saves pass
          --aot-mode <fast|optimized>   AOT profile: fast = standard Mono AOT; optimized = LLVM AOT + dedup
          --lz4-xnb                     Opt-in XNB LZX -> LZ4 transcode (default off)
          --lz4-xnb-categories <list>   Content folders for --lz4-xnb (default all)
        """;

    public static readonly (string Project, string Dll)[] ToolDlls =
    [
        ("StardewMAPI.Nx.GamePatcher", "StardewMAPI.Nx.GamePatcher.Cli.dll"),
        ("StardewMAPI.Nx.Patcher", "StardewMAPI.Nx.Patcher.Cli.dll"),
        ("StardewMAPI.Nx.NativeStubs", "stardewmapi-nx-native-stubs.dll"),
        ("StardewMAPI.Nx.Baking", "stardewmapi-nx-baking.dll"),
        ("StardewMAPI.Nx.ContentReaders", "stardewmapi-nx-content-readers.dll"),
        ("StardewMAPI.Nx.SaveSerialization", "stardewmapi-nx-save-json.dll"),
    ];

    public required string Root { get; init; }

    public required string GameDir { get; init; }

    public required string ModsDir { get; init; }

    public required string KeysFile { get; init; }

    public required string OutputDir { get; init; }

    public required string WorkDir { get; init; }

    public required string CliDll { get; init; }

    public required FakeProbe Probe { get; init; }

    public static FakeRepo Create(TemporaryDirectory temp, string helpText = BaselineHelp)
    {
        var probe = new FakeProbe();
        var root = temp.Combine("repo");
        probe.AddDirectory(root);
        probe.AddFile(Path.Combine(root, "StardewMAPI-nx.sln"));
        probe.AddDirectory(Path.Combine(root, "scripts"));
        probe.AddDirectory(Path.Combine(root, "scripts", "nsp"));
        foreach (var script in new[]
                 {
                     "stage_prepare.sh", "stage_patch.sh", "stage_bake.sh", "stage_aot.sh",
                     "stage_link.sh", "stage_package.sh", "stage_nsp.sh", "build_hacbrewpack.sh",
                 })
        {
            probe.AddFile(Path.Combine(root, "scripts", script));
        }

        probe.AddFile(Path.Combine(root, "scripts", "nsp", "npdm.json"), "{}");
        probe.AddBytes(Path.Combine(root, "scripts", "nsp", "icon-256.jpg"), TestIcons.Jpeg(256, 256));

        var cliDll = Path.Combine(root, "src", "StardewMAPI.Nx.Cli", "bin", "Release", "net11.0", "stardewmapi-nx.dll");
        probe.AddFile(cliDll);
        foreach (var (project, dll) in ToolDlls)
        {
            probe.AddFile(Path.Combine(root, "src", project, "Cli", "bin", "Release", "net11.0", dll));
        }

        probe.AddFile(Path.Combine(root, "native", "monogame-compat", "out", "MonoGame.Framework.dll"));
        probe.AddFile(Path.Combine(root, "external", "Switch-Smapi", "upstream", "SMAPI", "src", "SMAPI", "bin", "Release", "StardewModdingAPI.dll"));

        var gameDir = temp.Combine("game");
        probe.AddDirectory(gameDir);
        probe.AddDirectory(Path.Combine(gameDir, "Content"));
        probe.AddFile(Path.Combine(gameDir, "Stardew Valley.exe"));
        probe.AddFile(Path.Combine(gameDir, "Stardew Valley.dll"));
        probe.AddFile(Path.Combine(gameDir, "MonoGame.Framework.dll"));

        var modsDir = temp.Combine("mods");
        probe.AddDirectory(modsDir);
        probe.AddDirectory(Path.Combine(modsDir, "MyMod"));
        probe.AddFile(Path.Combine(modsDir, "MyMod", "manifest.json"), "{}");

        var keysFile = temp.Combine("keys", "prod.keys");
        probe.AddFile(keysFile, "header_key = 00112233445566778899aabbccddeeff\nkey_area_key_application_00 = ffeeddccbbaa99887766554433221100\n");

        var outputDir = temp.Combine("out");
        var workDir = temp.Combine("work");

        probe.SetRun("dotnet", ["--list-runtimes"], new ProcessProbeResult(true, 0,
            "Microsoft.NETCore.App 11.0.1 [C:\\Program Files\\dotnet\\shared\\Microsoft.NETCore.App]\nMicrosoft.WindowsDesktop.App 11.0.1 [C:\\Program Files\\dotnet\\shared\\Microsoft.WindowsDesktop.App]\n", ""));
        probe.SetRun("dotnet", ["--list-sdks"], new ProcessProbeResult(true, 0,
            "11.0.101 [C:\\Program Files\\dotnet\\sdk]\n", ""));
        probe.SetRun("dotnet", [cliDll, "build", "--help"], new ProcessProbeResult(true, 0, helpText, ""));
        probe.SetRun("docker", ["--version"], new ProcessProbeResult(true, 0, "Docker version 29.10.1, build c48360f\n", ""));
        probe.SetRun("docker", ["image", "inspect", GuiSettings.DefaultDockerImage, "--format", "{{.Id}}"],
            new ProcessProbeResult(true, 0, "sha256:135d763f3dc01635374bded9c7ab8fb71670b0ae992ba54c48f33053c04ec021\n", ""));

        return new FakeRepo
        {
            Root = root,
            GameDir = gameDir,
            ModsDir = modsDir,
            KeysFile = keysFile,
            OutputDir = outputDir,
            WorkDir = workDir,
            CliDll = cliDll,
            Probe = probe,
        };
    }

    public PreflightRequest Request(OutputKind kind = OutputKind.Nsp) => new()
    {
        RepoRoot = Root,
        GameDir = GameDir,
        ModsDir = ModsDir,
        KeysFile = KeysFile,
        OutputDir = OutputDir,
        WorkDir = WorkDir,
        IconPath = string.Empty,
        OutputKind = kind,
        DockerImage = GuiSettings.DefaultDockerImage,
        Docker = DockerMode.Auto,
        GenerateContentReaders = true,
        JsonSaves = false,
        ModAot = ModAotMode.Full,
    };
}
