using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

public sealed class CliMiscTests
{
    [Fact]
    public async Task Version_Json_IncludesCoreAndAnalyzerLibraries()
    {
        var result = await CliRunner.RunAsync("version", "--json");

        Assert.Equal(0, result.ExitCode);
        using var document = result.ParseJson();
        var libraries = document.RootElement.GetProperty("Libraries").EnumerateArray().ToArray();
        var core = libraries.Single(library => library.GetProperty("Id").GetString() == "core");
        var analyzer = libraries.Single(library => library.GetProperty("Id").GetString() == "analyzer");
        Assert.False(string.IsNullOrWhiteSpace(core.GetProperty("Version").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(analyzer.GetProperty("Version").GetString()));
        Assert.Matches(@"^\d+\.\d+", core.GetProperty("Version").GetString()!);
        Assert.Matches(@"^\d+\.\d+", analyzer.GetProperty("Version").GetString()!);
        Assert.Contains("StardewMAPI.Nx.Core", core.GetProperty("Name").GetString());
        Assert.Contains("StardewMAPI.Nx.Analyzer", analyzer.GetProperty("Name").GetString());
    }

    [Fact]
    public async Task Version_HumanOutput_ListsLibraries()
    {
        var result = await CliRunner.RunAsync("version");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Libraries", result.StdOut);
        Assert.Contains("core", result.StdOut);
        Assert.Contains("analyzer", result.StdOut);
    }

    [Fact]
    public async Task Help_General_ListsNewCommandsAndOptions()
    {
        var result = await CliRunner.RunAsync("--help");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("mods validate", result.StdOut);
        Assert.Contains("analyze", result.StdOut);
        Assert.Contains("--skip-analyze", result.StdOut);
        Assert.Contains("--assembly", result.StdOut);
        Assert.Contains("--json [<file>]", result.StdOut);
    }

    [Fact]
    public async Task Help_Topics_DescribeModsValidateAndAnalyze()
    {
        var validateHelp = await CliRunner.RunAsync("mods", "validate", "--help");
        Assert.Equal(0, validateHelp.ExitCode);
        Assert.Contains("--skip-analyze", validateHelp.StdOut);
        Assert.Contains("Exit codes:", validateHelp.StdOut);
        Assert.Contains("Dependency errors", validateHelp.StdOut);

        var analyzeHelp = await CliRunner.RunAsync("analyze", "--help");
        Assert.Equal(0, analyzeHelp.ExitCode);
        Assert.Contains("Exit codes:", analyzeHelp.StdOut);
        Assert.Contains("Analysis completed", analyzeHelp.StdOut);
        Assert.Contains("--assembly", analyzeHelp.StdOut);
        Assert.Contains("--verbose", analyzeHelp.StdOut);
    }

    [Fact]
    public void ArgumentParser_OptionalJsonValue_SupportsStdoutDashAndFile()
    {
        var stdoutResult = ArgumentParser.Parse(["analyze", "--mods", "mods", "--json", "-"]);
        Assert.True(stdoutResult.IsSuccess);
        var stdoutOptions = stdoutResult.GetValueOrThrow();
        Assert.Equal("analyze", stdoutOptions.Command);
        Assert.True(stdoutOptions.Json);
        Assert.Null(stdoutOptions.JsonOutputPath);
        Assert.Equal(new[] { "mods" }, stdoutOptions.ModsPaths);

        var fileResult = ArgumentParser.Parse(["analyze", "--mods", "mods", "--json", "out.json"]);
        Assert.True(fileResult.IsSuccess);
        var fileOptions = fileResult.GetValueOrThrow();
        Assert.True(fileOptions.Json);
        Assert.Equal("out.json", fileOptions.JsonOutputPath);

        var inlineResult = ArgumentParser.Parse(["plan", "--json=-"]);
        Assert.True(inlineResult.IsSuccess);
        var inlineOptions = inlineResult.GetValueOrThrow();
        Assert.True(inlineOptions.Json);
        Assert.Null(inlineOptions.JsonOutputPath);

        var planFlagResult = ArgumentParser.Parse(["plan", "--json"]);
        Assert.True(planFlagResult.IsSuccess);
        Assert.True(planFlagResult.GetValueOrThrow().Json);
        Assert.Null(planFlagResult.GetValueOrThrow().JsonOutputPath);
    }

    [Fact]
    public async Task UnknownModsSubcommand_ReturnsUsageErrorExitTwo()
    {
        var result = await CliRunner.RunAsync("mods", "explode");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Unknown mods subcommand", result.StdErr);
    }
}
