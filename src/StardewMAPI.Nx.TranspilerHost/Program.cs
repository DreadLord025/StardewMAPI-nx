using System.Text;
using System.Text.Json;

namespace StardewMAPI.Nx.TranspilerHost;

/// <summary>
/// Offline transpiler worker: reads a <c>stardewmapi-nx.transpiler-job/1</c> JSON file, executes the
/// mod's transpiler chain against the target method's original IL with real Harmony 2.3.3, and writes a
/// <c>stardewmapi-nx.transpiler-result/1</c> JSON file. One process handles one target method.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        string? jobPath = null;
        string? resultPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--job" when i + 1 < args.Length:
                    jobPath = args[++i];
                    break;
                case "--result" when i + 1 < args.Length:
                    resultPath = args[++i];
                    break;
                case "-h":
                case "--help":
                    Console.WriteLine("usage: StardewMAPI.Nx.TranspilerHost --job <job.json> --result <result.json>");
                    return 0;
                default:
                    Console.Error.WriteLine($"error: unknown or incomplete argument '{args[i]}'");
                    return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(jobPath) || string.IsNullOrWhiteSpace(resultPath))
        {
            Console.Error.WriteLine("usage: StardewMAPI.Nx.TranspilerHost --job <job.json> --result <result.json>");
            return 2;
        }

        // The worker executes mod-provided build-time code. Re-exec once with a minimal, freshly built
        // environment so startup secrets are not present in /proc/self/environ, then drop non-essential
        // variables, switch to a fresh temporary working directory, and keep the client-side timeout/kill-tree.
        int? reexecExitCode = TranspilerSandbox.TryReexecWithCleanEnvironment(args);
        if (reexecExitCode is not null)
            return reexecExitCode.Value;

        TranspilerSandbox.Harden();

        Console.Error.WriteLine(
            "warning: StardewMAPI.Nx.TranspilerHost runs mod [HarmonyTranspiler] code on this build host with your user privileges; only build mod packs you trust (disable transpilers with --no-transpilers for untrusted packs).");

        TranspilerResult result;
        try
        {
            TranspilerJob job = JsonSerializer.Deserialize<TranspilerJob>(File.ReadAllText(jobPath), TranspilerProtocol.JsonOptions)
                ?? throw new InvalidOperationException("job file is empty");
            result = TranspilerRunner.Run(job);
        }
        catch (Exception ex)
        {
            result = TranspilerResult.Failure("job", ex.Message, ex.ToString());
        }

        try
        {
            string fullResultPath = Path.GetFullPath(resultPath);
            string? directory = Path.GetDirectoryName(fullResultPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(fullResultPath, JsonSerializer.Serialize(result, TranspilerProtocol.JsonOptions), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: failed to write result '{resultPath}': {ex.Message}");
            return 1;
        }

        if (!result.Success)
        {
            Console.Error.WriteLine($"transpiler host: {result.Error?.Stage}: {result.Error?.Message}");
            return 1;
        }

        return 0;
    }
}
