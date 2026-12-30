using System.Diagnostics;
using Mono.Cecil;
using StardewMAPI.Nx.SaveSerialization;

// stardewmapi-nx-save-json generate --game <Stardew Valley.dll> --out <dir> [--mod <dll> ...] [--mods-dir <dir> ...] [--ref-dir <dir> ...] [--no-compile] [--tfm net9.0]
if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("usage: stardewmapi-nx-save-json generate --game <Stardew Valley.dll> --out <dir> [--mods-dir <dir>...] [--mod <dll>...] [--ref-dir <dir>...] [--tfm <tfm>] [--assembly-name <name>] [--no-compile]");
    Console.WriteLine();
    Console.WriteLine("  --game <dll>         Stardew Valley.dll to scan (required).");
    Console.WriteLine("  --out <dir>          Output directory for the generated project and SaveSerialization.dll (required).");
    Console.WriteLine("  --mods-dir <dir>     SMAPI mods root (repeatable): every *.dll under a folder containing manifest.json is scanned");
    Console.WriteLine("                       and emitted as a possible save-graph subclass (framework/game copies are skipped).");
    Console.WriteLine("  --mod <dll>          Explicit mod assembly to scan (repeatable).");
    Console.WriteLine("  --ref-dir <dir>      Managed reference directory (repeatable; defaults to the --game directory).");
    Console.WriteLine("  --tfm <tfm>          Target framework of the generated assembly (default net9.0).");
    Console.WriteLine("  --assembly-name <n>  Generated assembly name (default SaveSerialization).");
    Console.WriteLine("  --no-compile         Only write the generated sources/csproj; do not run dotnet build.");
    Console.WriteLine("Output: <out>/SaveSerialization.dll (copied from bin/Release/<tfm>) after a successful build.");
    return args.Length == 0 ? 2 : 0;
}

if (args[0] != "generate")
{
    Console.Error.WriteLine($"error: unknown command '{args[0]}'.");
    return 2;
}

string? game = null, output = null, tfm = "net9.0", assemblyName = "SaveSerialization";
var mods = new List<string>();
var modsDirs = new List<string>();
var refDirs = new List<string>();
bool compile = true;
for (int i = 1; i < args.Length; i++)
{
    string arg = args[i];
    string? Next() => i + 1 < args.Length ? args[++i] : null;
    switch (arg)
    {
        case "--game": game = Next(); break;
        case "--out": output = Next(); break;
        case "--mod": { string? m = Next(); if (m is not null) mods.Add(m); break; }
        case "--mods-dir": { string? d = Next(); if (d is not null) modsDirs.Add(d); break; }
        case "--tfm": tfm = Next() ?? tfm; break;
        case "--assembly-name": assemblyName = Next() ?? assemblyName; break;
        case "--no-compile": compile = false; break;
        case "--ref-dir": { string? r = Next(); if (r is not null) refDirs.Add(r); break; }
        default:
            Console.Error.WriteLine($"error: unknown option '{arg}'.");
            return 2;
    }
}

if (string.IsNullOrWhiteSpace(game) || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("error: --game and --out are required.");
    return 2;
}

game = Path.GetFullPath(game);
output = Path.GetFullPath(output);
if (refDirs.Count == 0)
{
    refDirs.Add(Path.GetDirectoryName(game)!);
}
refDirs = refDirs.Where(static d => !string.IsNullOrWhiteSpace(d)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

// Framework/library file names that mods often bundle but that must never be scanned as mod assemblies (the
// versions from --ref-dir / the game directory win).
var skipNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "0Harmony.dll", "StardewModdingAPI.dll", "SMAPI.Toolkit.dll", "SMAPI.Toolkit.CoreInterfaces.dll",
    "Newtonsoft.Json.dll", "Newtonsoft.Json.Bson.dll", "Mono.Cecil.dll", "Mono.Cecil.Pdb.dll", "Mono.Cecil.Mdb.dll",
    "Mono.Cecil.Rocks.dll", "MonoMod.RuntimeDetour.dll", "MonoMod.Utils.dll", "MonoMod.ILHelpers.dll", "MonoMod.Backports.dll",
    "MonoMod.Common.dll", "SkiaSharp.dll", "BakedMods.dll", "netstandard.dll", "mscorlib.dll", "TMXTile.dll", "Pathoschild.Http.Client.dll",
    "Markdig.dll", "System.Net.Http.Formatting.dll", "HtmlAgilityPack.dll", "Pintail.dll", "VdfConverter.dll",
};
foreach (string dir in refDirs)
{
    if (Directory.Exists(dir))
    {
        foreach (string dll in Directory.GetFiles(dir, "*.dll"))
        {
            skipNames.Add(Path.GetFileName(dll));
        }
    }
}

var warnings = new List<string>();
var seenModPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var skipCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
void Skip(string reason) => skipCounts[reason] = skipCounts.TryGetValue(reason, out int count) ? count + 1 : 1;

// Cheap managed-PE probe so native DLLs bundled in mod folders (libSkiaSharp.dll, SDL2.dll, ...) are
// reported as skipped instead of being handed to the scanner. Deferred reads headers only.
bool IsManagedAssemblyFile(string path)
{
    try
    {
        using AssemblyDefinition? assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { ReadingMode = ReadingMode.Deferred, ReadSymbols = false });
        return assembly is not null;
    }
    catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
    {
        return false;
    }
}

void AddMod(string path, string source)
{
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
    {
        Skip("missing");
        warnings.Add($"Mod assembly not found ({source}): {path}");
        return;
    }

    string full = Path.GetFullPath(path);
    string name = Path.GetFileName(full);
    if (skipNames.Contains(name) || string.Equals(name, Path.GetFileName(game), StringComparison.OrdinalIgnoreCase))
    {
        Skip("framework/game file name");
        return;
    }

    // Deduplicate identical paths only: two different mods can legitimately ship different assemblies with
    // the same file name. Scanner.Load deduplicates by assembly identity (first loaded wins) and reports
    // duplicates in the result summary/warning instead of losing the second distinct assembly here.
    if (!seenModPaths.Add(full))
    {
        Skip("duplicate path");
        return;
    }

    if (!IsManagedAssemblyFile(full))
    {
        Skip("not a managed assembly");
        return;
    }

    mods.Add(full);
}

var explicitMods = mods.ToArray();
mods.Clear();
foreach (string m in explicitMods)
{
    AddMod(m, "--mod");
}

foreach (string modsDir in modsDirs)
{
    if (string.IsNullOrWhiteSpace(modsDir))
    {
        continue;
    }

    string root = Path.GetFullPath(modsDir);
    if (!Directory.Exists(root))
    {
        warnings.Add($"Mods directory not found: {root}");
        continue;
    }

    // SMAPI mod folders are the directories that contain manifest.json directly; everything under such a folder
    // (the entry DLL, subfolder libraries, etc.) is a candidate mod assembly.
    foreach (string manifest in Directory.EnumerateFiles(root, "manifest.json", SearchOption.AllDirectories))
    {
        string modDir = Path.GetDirectoryName(manifest)!;
        foreach (string dll in Directory.EnumerateFiles(modDir, "*.dll", SearchOption.AllDirectories))
        {
            AddMod(dll, modsDir);
        }
    }
}

SaveSerializationGenerationResult result = SaveJsonGenerator.Generate(new SaveSerializationGenerationOptions
{
    GameAssemblyPath = game,
    ModAssemblyPaths = mods,
    ReferenceDirectories = refDirs,
    OutputDirectory = output,
    TargetFramework = tfm,
    AssemblyName = assemblyName,
});

foreach (string warning in warnings) Console.WriteLine($"warning: {warning}");
foreach (string warning in result.Warnings) Console.WriteLine($"warning: {warning}");
foreach (string error in result.Errors) Console.Error.WriteLine($"error: {error}");
if (!result.Success)
{
    return 1;
}

Console.WriteLine($"Scanned {mods.Count} mod assembly(ies)");
if (skipCounts.Count > 0)
{
    Console.WriteLine("Skipped DLL candidates: " + string.Join(", ", skipCounts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}")));
}
Console.WriteLine($"Assemblies: {result.AssembliesLoaded} loaded, {result.AssembliesSkippedDuplicate} duplicate identity skipped, {result.AssembliesSkippedInvalid} invalid/non-managed skipped; duplicate types skipped: {result.DuplicateTypesSkipped}");
Console.WriteLine($"Generated {result.SourcePath} ({result.TypeCount} types, {result.MemberCount} members), {result.ProjectPath}");

if (!compile)
{
    return 0;
}

var startInfo = new ProcessStartInfo
{
    FileName = Environment.GetEnvironmentVariable("DOTNET") is { Length: > 0 } dotnetEnv ? dotnetEnv : "dotnet",
    RedirectStandardOutput = true,
    RedirectStandardError = true,
    UseShellExecute = false,
    WorkingDirectory = Path.GetDirectoryName(result.ProjectPath)!,
};
startInfo.ArgumentList.Add("build");
startInfo.ArgumentList.Add(result.ProjectPath!);
startInfo.ArgumentList.Add("-c");
startInfo.ArgumentList.Add("Release");
startInfo.ArgumentList.Add("--nologo");
startInfo.ArgumentList.Add("-v:minimal");
using Process? process = Process.Start(startInfo);
if (process is null)
{
    Console.Error.WriteLine("error: failed to start dotnet build.");
    return 1;
}

// Drain stdout and stderr concurrently: reading one stream to EOF before the other deadlocks when dotnet build
// fills the other pipe buffer.
Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
Task<string> stderrTask = process.StandardError.ReadToEndAsync();
if (!process.WaitForExit(600_000))
{
    try { process.Kill(entireProcessTree: true); } catch { /* already exited */ }
    Console.Error.WriteLine("error: dotnet build timed out.");
    return 1;
}

string stdout = stdoutTask.GetAwaiter().GetResult();
string stderr = stderrTask.GetAwaiter().GetResult();
Console.Write(stdout);
Console.Error.Write(stderr);
if (process.ExitCode != 0)
{
    return process.ExitCode;
}

string built = Path.Combine(Path.GetDirectoryName(result.ProjectPath)!, "bin", "Release", tfm, assemblyName + ".dll");
if (!File.Exists(built))
{
    Console.Error.WriteLine($"error: dotnet build succeeded but '{built}' was not produced.");
    return 1;
}

string finalDll = Path.Combine(output, assemblyName + ".dll");
File.Copy(built, finalDll, overwrite: true);
Console.WriteLine($"Output {finalDll}");
Console.WriteLine($"Built {finalDll} ({new FileInfo(finalDll).Length} bytes)");
return 0;
