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
        Assert.Contains("--workdir", result.StdOut);
        Assert.Contains("--overlay", result.StdOut);
        Assert.Contains("--full-aot-inputs", result.StdOut);
        Assert.Contains("--minimal-aot-inputs", result.StdOut);
        Assert.DoesNotContain("--zip", result.StdOut);
        Assert.DoesNotContain("--from-stage", result.StdOut);
        Assert.DoesNotContain("--author", result.StdOut);
        Assert.Contains("--emulator", result.StdOut);
        Assert.Contains("scripts/stage_*.sh", result.StdOut);
    }

    [Fact]
    public void ArgumentParser_BuildWorkdirOverlayAndAotInputFlags_AreParsed()
    {
        var result = ArgumentParser.Parse(
        [
            "build",
            "--output",
            "out",
            "--workdir",
            "work",
            "--overlay",
            "overlay-dir",
            "--full-aot-inputs",
            "--allow-missing-overlay",
        ]);

        Assert.True(result.IsSuccess);
        var options = result.GetValueOrThrow();
        Assert.Equal("build", options.Command);
        Assert.Equal("out", options.OutputDir);
        Assert.Equal("work", options.Workdir);
        Assert.Equal("overlay-dir", options.OverlayDir);
        Assert.True(options.FullAotInputs);
        Assert.False(options.MinimalAotInputs);
        Assert.True(options.AllowMissingOverlay);

        var minimal = ArgumentParser.Parse(["build", "--minimal-aot-inputs"]);
        Assert.True(minimal.IsSuccess, minimal.Error);
        Assert.True(minimal.GetValueOrThrow().MinimalAotInputs);

        var both = ArgumentParser.Parse(["build", "--full-aot-inputs", "--minimal-aot-inputs"]);
        Assert.False(both.IsSuccess);
        Assert.Contains("mutually exclusive", both.Error);
    }

    [Fact]
    public void ArgumentParser_PlanWorkdirOption_IsParsedAndValidated()
    {
        var result = ArgumentParser.Parse(["plan", "--workdir", "work", "--json"]);
        Assert.True(result.IsSuccess);
        var options = result.GetValueOrThrow();
        Assert.Equal("plan", options.Command);
        Assert.Equal("work", options.Workdir);
        Assert.True(options.Json);

        var empty = ArgumentParser.Parse(["build", "--workdir", " "]);
        Assert.False(empty.IsSuccess);
        Assert.Contains("--workdir", empty.Error);

        var emptyOverlay = ArgumentParser.Parse(["build", "--overlay="]);
        Assert.False(emptyOverlay.IsSuccess);
        Assert.Contains("--overlay", emptyOverlay.Error);
    }

    [Fact]
    public void ArgumentParser_DoctorEmulatorOption_IsParsed()
    {
        var result = ArgumentParser.Parse(["doctor", "--emulator", @"C:\tools\nexium.exe", "--json"]);

        Assert.True(result.IsSuccess);
        var options = result.GetValueOrThrow();
        Assert.Equal("doctor", options.Command);
        Assert.Equal(@"C:\tools\nexium.exe", options.EmulatorPath);
        Assert.True(options.Json);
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
