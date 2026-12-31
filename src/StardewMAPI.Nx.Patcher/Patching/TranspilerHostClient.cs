using System.Diagnostics;
using System.Text;

namespace StardewMAPI.Nx.Patcher;

// Wire DTOs for the offline transpiler worker (src/StardewMAPI.Nx.TranspilerHost). The worker has its
// own copy of these shapes (net8.0 project); property names must stay in sync (camelCase JSON, nulls
// omitted). See docs/research/transpiler-harmony.md §3.2.

internal static class TranspilerProtocol
{
    public const string JobSchema = "stardewmapi-nx.transpiler-job/1";
    public const string ResultSchema = "stardewmapi-nx.transpiler-result/1";
    public const int DefaultMaxInstructions = 50000;
    public const string HostAssemblyFileName = "StardewMAPI.Nx.TranspilerHost.dll";
    public const string HostPathEnvironmentVariable = "STARDEWMAPI_NX_TRANSPILER_HOST";
}

internal sealed class TranspilerJob
{
    public string Schema { get; set; } = TranspilerProtocol.JobSchema;

    public string TargetAssembly { get; set; } = "";

    public string TargetType { get; set; } = "";

    public string TargetMethod { get; set; } = "";

    public List<string> TargetParameters { get; set; } = [];

    public int TargetMetadataToken { get; set; }

    public List<string> ProbeDirectories { get; set; } = [];

    public List<TranspilerJobItem> Transpilers { get; set; } = [];

    public int MaxInstructions { get; set; } = TranspilerProtocol.DefaultMaxInstructions;
}

internal sealed class TranspilerJobItem
{
    public string Id { get; set; } = "";

    public string Assembly { get; set; } = "";

    public string Type { get; set; } = "";

    public string Method { get; set; } = "";

    public List<string> ParameterTypes { get; set; } = [];
}

internal sealed class TranspilerResult
{
    public string Schema { get; set; } = TranspilerProtocol.ResultSchema;

    public bool Success { get; set; }

    public string? HarmonyVersion { get; set; }

    public string? Runtime { get; set; }

    public TranspilerError? Error { get; set; }

    public List<TranspilerStep> Steps { get; set; } = [];

    public List<TranspilerLocal> Locals { get; set; } = [];

    public List<TranspilerInstruction> Instructions { get; set; } = [];
}

internal sealed class TranspilerError
{
    public string Stage { get; set; } = "";

    public string Message { get; set; } = "";

    public string? Detail { get; set; }

    public string? Transpiler { get; set; }
}

internal sealed class TranspilerStep
{
    public string Transpiler { get; set; } = "";

    public int Before { get; set; }

    public int After { get; set; }

    public bool ReturnedNull { get; set; }
}

internal sealed class TranspilerLocal
{
    public int Index { get; set; }

    public string Type { get; set; } = "";

    public string? Assembly { get; set; }
}

internal sealed class TranspilerInstruction
{
    public int Opcode { get; set; }

    public string? OpcodeName { get; set; }

    public TranspilerOperand? Operand { get; set; }

    public List<int>? Labels { get; set; }

    public List<TranspilerBlock>? Blocks { get; set; }
}

internal sealed class TranspilerOperand
{
    public string Kind { get; set; } = "null";

    public long? Int { get; set; }

    public double? Float { get; set; }

    public string? String { get; set; }

    public List<int>? Labels { get; set; }

    public string? Type { get; set; }

    public string? Assembly { get; set; }

    public string? Name { get; set; }

    public string? ReturnType { get; set; }

    public string? FieldType { get; set; }

    public List<string>? Parameters { get; set; }

    public List<string>? GenericArguments { get; set; }

    public string? Module { get; set; }

    public int? Token { get; set; }
}

internal sealed class TranspilerBlock
{
    public string Type { get; set; } = "";

    public string? CatchType { get; set; }

    public string? CatchAssembly { get; set; }
}

internal sealed class TranspilerHostResult
{
    public bool Success { get; init; }

    public TranspilerResult? Result { get; init; }

    public string Error { get; init; } = "";

    public string? HostPath { get; init; }

    public long DurationMs { get; init; }
}

/// <summary>
/// Spawns the out-of-process <c>StardewMAPI.Nx.TranspilerHost</c> worker (net8.0 + Lib.Harmony 2.3.3) for
/// one target method, enforces a timeout (killing the process tree) and parses the result JSON. Mod
/// transpiler code runs as untrusted build-time code inside that worker, never inside the Patcher.
/// </summary>
internal sealed class TranspilerHostClient
{
    private readonly string? _explicitHostPath;
    private readonly TimeSpan _timeout;

    public TranspilerHostClient(string? hostPath, int timeoutSeconds)
    {
        _explicitHostPath = string.IsNullOrWhiteSpace(hostPath) ? null : hostPath;
        _timeout = TimeSpan.FromSeconds(timeoutSeconds > 0 ? timeoutSeconds : TranspilerHostClient.DefaultTimeoutSeconds);
    }

    public static int DefaultTimeoutSeconds => 30;

    /// <summary>Locates the worker DLL: explicit path / env var / next to the Patcher assembly.</summary>
    public string? ResolveHostPath()
    {
        if (_explicitHostPath is not null)
        {
            return File.Exists(_explicitHostPath) ? Path.GetFullPath(_explicitHostPath) : null;
        }

        var candidates = new List<string>();
        string? environmentPath = Environment.GetEnvironmentVariable(TranspilerProtocol.HostPathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environmentPath))
        {
            candidates.Add(environmentPath!);
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, TranspilerProtocol.HostAssemblyFileName));
        string? assemblyDirectory = Path.GetDirectoryName(typeof(TranspilerHostClient).Assembly.Location);
        if (!string.IsNullOrEmpty(assemblyDirectory))
        {
            candidates.Add(Path.Combine(assemblyDirectory, TranspilerProtocol.HostAssemblyFileName));
        }

        // Repo-relative fallback (dotnet build output next to the Patcher CLI): walk up from the
        // binary directory looking for src/StardewMAPI.Nx.TranspilerHost/bin/<config>/net8.0/.
        string? directory = AppContext.BaseDirectory;
        for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(directory); depth++)
        {
            foreach (string configuration in new[] { "Release", "Debug" })
            {
                candidates.Add(Path.Combine(directory, "src", "StardewMAPI.Nx.TranspilerHost", "bin", configuration, "net8.0", TranspilerProtocol.HostAssemblyFileName));
            }

            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    public TranspilerHostResult Run(TranspilerJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        string? hostPath = ResolveHostPath();
        if (hostPath is null)
        {
            string expected = _explicitHostPath ?? Path.Combine(AppContext.BaseDirectory, TranspilerProtocol.HostAssemblyFileName);
            return new TranspilerHostResult
            {
                Success = false,
                Error = $"transpiler host '{TranspilerProtocol.HostAssemblyFileName}' was not found (expected at '{expected}'); build src/StardewMAPI.Nx.TranspilerHost (net8.0) and pass --transpiler-host <path> or set {TranspilerProtocol.HostPathEnvironmentVariable}",
            };
        }

        string workDirectory = Path.Combine(Path.GetTempPath(), "stardewmapi-transpiler", Guid.NewGuid().ToString("N"));
        string jobPath = Path.Combine(workDirectory, "job.json");
        string resultPath = Path.Combine(workDirectory, "result.json");
        try
        {
            Directory.CreateDirectory(workDirectory);
            PatcherJson.WriteFile(jobPath, job);

            var startInfo = new ProcessStartInfo
            {
                FileName = ResolveDotnetHost(),
                WorkingDirectory = workDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(hostPath);
            startInfo.ArgumentList.Add("--job");
            startInfo.ArgumentList.Add(jobPath);
            startInfo.ArgumentList.Add("--result");
            startInfo.ArgumentList.Add(resultPath);

            var standardOutput = new StringBuilder();
            var standardError = new StringBuilder();
            var stopwatch = Stopwatch.StartNew();
            using var process = new Process { StartInfo = startInfo };
            process.OutputDataReceived += (_, args) =>
            {
                if (args.Data is not null)
                {
                    lock (standardOutput)
                    {
                        standardOutput.AppendLine(args.Data);
                    }
                }
            };
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is not null)
                {
                    lock (standardError)
                    {
                        standardError.AppendLine(args.Data);
                    }
                }
            };

            try
            {
                if (!process.Start())
                {
                    return new TranspilerHostResult { Success = false, Error = $"failed to start transpiler host '{hostPath}'", HostPath = hostPath };
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                return new TranspilerHostResult { Success = false, Error = $"failed to start transpiler host '{hostPath}': {ex.Message}", HostPath = hostPath };
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            int timeoutMs = (int)Math.Min(_timeout.TotalMilliseconds, int.MaxValue);
            if (!process.WaitForExit(timeoutMs))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // Process already exited or cannot be killed; best effort.
                }

                try
                {
                    process.WaitForExit(5000);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Best effort.
                }

                stopwatch.Stop();
                return new TranspilerHostResult
                {
                    Success = false,
                    Error = $"transpiler host timed out after {_timeout.TotalSeconds:0.#}s and was killed",
                    HostPath = hostPath,
                    DurationMs = stopwatch.ElapsedMilliseconds,
                };
            }

            // Flush the asynchronous output readers before looking at the result.
            process.WaitForExit();
            stopwatch.Stop();

            TranspilerResult? result = null;
            string? parseError = null;
            if (File.Exists(resultPath))
            {
                try
                {
                    result = PatcherJson.Deserialize<TranspilerResult>(File.ReadAllText(resultPath));
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException)
                {
                    parseError = ex.Message;
                }
            }

            if (result is null)
            {
                string detail = CombineOutput(standardOutput, standardError);
                string message = $"transpiler host exited with code {process.ExitCode} without a valid result file" +
                                 (parseError is null ? "" : $" ({parseError})") +
                                 (detail.Length == 0 ? "" : $": {detail}");
                return new TranspilerHostResult { Success = false, Error = message, HostPath = hostPath, DurationMs = stopwatch.ElapsedMilliseconds };
            }

            if (!result.Success)
            {
                TranspilerError? error = result.Error;
                string message = error is null
                    ? "transpiler host reported failure without details"
                    : $"transpiler host {error.Stage} error{(string.IsNullOrEmpty(error.Transpiler) ? "" : $" in '{error.Transpiler}'")}: {error.Message}";
                return new TranspilerHostResult { Success = false, Result = result, Error = message, HostPath = hostPath, DurationMs = stopwatch.ElapsedMilliseconds };
            }

            if (process.ExitCode != 0)
            {
                string detail = CombineOutput(standardOutput, standardError);
                string message = $"transpiler host exited with code {process.ExitCode} after reporting success" +
                                 (detail.Length == 0 ? "" : $": {detail}");
                return new TranspilerHostResult { Success = false, Result = result, Error = message, HostPath = hostPath, DurationMs = stopwatch.ElapsedMilliseconds };
            }

            return new TranspilerHostResult { Success = true, Result = result, HostPath = hostPath, DurationMs = stopwatch.ElapsedMilliseconds };
        }
        finally
        {
            try
            {
                if (Directory.Exists(workDirectory))
                {
                    Directory.Delete(workDirectory, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup only.
            }
        }
    }

    private static string ResolveDotnetHost()
    {
        string? hostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(hostPath) && File.Exists(hostPath))
        {
            return hostPath;
        }

        return "dotnet";
    }

    private static string CombineOutput(StringBuilder standardOutput, StringBuilder standardError)
    {
        string output;
        lock (standardOutput)
        {
            output = standardOutput.ToString();
        }

        string error;
        lock (standardError)
        {
            error = standardError.ToString();
        }

        string combined = string.Join(" ", new[] { output.Trim(), error.Trim() }.Where(static text => text.Length > 0));
        combined = combined.ReplaceLineEndings(" ");
        return combined.Length <= 600 ? combined : combined[..600] + "…";
    }
}
