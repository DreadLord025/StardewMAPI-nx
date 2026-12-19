using System.Text.Json;
using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

internal sealed record CliRunResult(int ExitCode, string StdOut, string StdErr)
{
    public string Output => StdOut + StdErr;

    public JsonDocument ParseJson()
    {
        Assert.False(string.IsNullOrWhiteSpace(StdOut), $"Expected JSON on stdout. Exit code {ExitCode}; stderr: {StdErr}");
        return JsonDocument.Parse(StdOut);
    }
}

internal static class CliRunner
{
    public static async Task<CliRunResult> RunAsync(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = await CliApplication.ExecuteAsync(args, stdout, stderr).ConfigureAwait(false);
        return new CliRunResult(exitCode, stdout.ToString(), stderr.ToString());
    }

    public static CliRunResult Run(params string[] args) => RunAsync(args).GetAwaiter().GetResult();
}
