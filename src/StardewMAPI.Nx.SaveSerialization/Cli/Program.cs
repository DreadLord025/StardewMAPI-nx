using System.Diagnostics;
using StardewMAPI.Nx.SaveSerialization;

// stardewmapi-nx-save-json generate --game <Stardew Valley.dll> --out <dir> [--mod <dll> ...] [--no-compile] [--tfm net9.0]
if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("usage: stardewmapi-nx-save-json generate --game <Stardew Valley.dll> --out <dir> [--mod <dll>...] [--tfm <tfm>] [--assembly-name <name>] [--no-compile]");
    return args.Length == 0 ? 2 : 0;
}

if (args[0] != "generate")
{
    Console.Error.WriteLine($"error: unknown command '{args[0]}'.");
    return 2;
}

string? game = null, output = null, tfm = "net9.0", assemblyName = "SaveSerialization";
var mods = new List<string>();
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

SaveSerializationGenerationResult result = SaveJsonGenerator.Generate(new SaveSerializationGenerationOptions
{
    GameAssemblyPath = game,
    ModAssemblyPaths = mods,
    ReferenceDirectories = refDirs,
    OutputDirectory = output,
    TargetFramework = tfm,
    AssemblyName = assemblyName,
});

foreach (string warning in result.Warnings) Console.WriteLine($"warning: {warning}");
foreach (string error in result.Errors) Console.Error.WriteLine($"error: {error}");
if (!result.Success)
{
    return 1;
}

Console.WriteLine($"Generated {result.SourcePath} ({result.TypeCount} types, {result.MemberCount} members), {result.ProjectPath}");

if (!compile)
{
    return 0;
}

var startInfo = new ProcessStartInfo
{
    FileName = "dotnet",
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

string stdout = process.StandardOutput.ReadToEnd();
string stderr = process.StandardError.ReadToEnd();
process.WaitForExit();
Console.Write(stdout);
Console.Error.Write(stderr);
if (process.ExitCode != 0)
{
    return process.ExitCode;
}

string dll = Path.Combine(Path.GetDirectoryName(result.ProjectPath)!, "bin", "Release", tfm, assemblyName + ".dll");
Console.WriteLine($"Built {dll} ({new FileInfo(dll).Length} bytes)");
return 0;
