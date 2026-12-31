using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class ProcessRunnerTests
{
    private static (string FileName, IReadOnlyList<string> Arguments) Shell(string script) =>
        OperatingSystem.IsWindows()
            ? ("cmd.exe", ["/d", "/c", script])
            : ("/bin/sh", ["-c", script]);

    [Fact]
    public async Task RunAsync_StreamsStdoutAndStderr_AndReturnsExitCode()
    {
        var (fileName, arguments) = Shell(OperatingSystem.IsWindows()
            ? "echo out-line & echo err-line 1>&2 & echo info: stage 'prepare': ok & exit /b 7"
            : "echo out-line; echo err-line >&2; echo \"info: stage 'prepare': ok\"; exit 7");
        var lines = new List<OutputLine>();
        var parser = new StageProgressParser();
        var updates = new List<StageUpdate>();

        var result = await new BuildProcessRunner().RunAsync(
            fileName,
            arguments,
            workingDirectory: null,
            environment: null,
            onLine: line =>
            {
                lock (lines)
                {
                    lines.Add(line);
                    updates.AddRange(parser.Feed(line.Text));
                }
            },
            CancellationToken.None);

        Assert.True(result.Started);
        Assert.False(result.Cancelled);
        Assert.Equal(7, result.ExitCode);
        Assert.Null(result.Error);
        Assert.Contains(lines, line => line.Stream == OutputStreamKind.StandardOutput && line.Text.Trim() == "out-line");
        Assert.Contains(lines, line => line.Stream == OutputStreamKind.StandardError && line.Text.Trim() == "err-line");
        Assert.Contains(new StageUpdate(BuildStage.Prepare, StageStatus.Running), updates);
    }

    [Fact]
    public async Task RunAsync_PassesEnvironmentAndWorkingDirectory()
    {
        var (fileName, arguments) = Shell(OperatingSystem.IsWindows() ? "echo value=%SMAPI_GUI_TEST%" : "echo value=$SMAPI_GUI_TEST");
        var output = new List<string>();

        var result = await new BuildProcessRunner().RunAsync(
            fileName,
            arguments,
            workingDirectory: Path.GetTempPath(),
            environment: new Dictionary<string, string> { ["SMAPI_GUI_TEST"] = "hello-env" },
            onLine: line =>
            {
                lock (output)
                {
                    output.Add(line.Text);
                }
            },
            CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(output, text => text.Contains("value=hello-env", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_Cancellation_KillsProcessTreePromptly()
    {
        var (fileName, arguments) = Shell(OperatingSystem.IsWindows()
            ? "ping -n 30 127.0.0.1 > nul"
            : "sleep 30");
        using var cts = new CancellationTokenSource();

        var runTask = new BuildProcessRunner().RunAsync(
            fileName,
            arguments,
            workingDirectory: null,
            environment: null,
            onLine: _ => { },
            cts.Token);

        await Task.Delay(600);
        cts.Cancel();
        var result = await runTask;

        Assert.True(result.Started);
        Assert.True(result.Cancelled);
        Assert.True(result.Duration < TimeSpan.FromSeconds(15), $"Cancellation took {result.Duration}.");
    }

    [Fact]
    public async Task RunAsync_PreCancelledToken_DoesNotStart()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await new BuildProcessRunner().RunAsync(
            "definitely-not-a-real-program-stardewmapi",
            [],
            workingDirectory: null,
            environment: null,
            onLine: _ => { },
            cts.Token);

        Assert.False(result.Started);
        Assert.True(result.Cancelled);
    }

    [Fact]
    public async Task RunAsync_MissingExecutable_ReportsStartError()
    {
        var result = await new BuildProcessRunner().RunAsync(
            "definitely-not-a-real-program-stardewmapi",
            ["--help"],
            workingDirectory: null,
            environment: null,
            onLine: _ => { },
            CancellationToken.None);

        Assert.False(result.Started);
        Assert.False(result.Cancelled);
        Assert.NotNull(result.Error);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Fact]
    public async Task RunAsync_Cancellation_RemovesTrackedDockerContainerWithResolvedEngine()
    {
        using var temp = new TemporaryDirectory();
        var marker = temp.Combine("removed.txt");
        string engine;
        string fileName;
        IReadOnlyList<string> arguments;
        if (OperatingSystem.IsWindows())
        {
            engine = temp.Combine("fake-docker.cmd");
            File.WriteAllText(engine,
                "@echo off\r\nif \"%1\"==\"rm\" (echo %* > \"" + marker + "\")\r\nexit /b 0\r\n");
            fileName = "cmd.exe";
            arguments = ["/d", "/c", "echo info: stage 'aot': docker run --rm --name stardewmapi-aot-test123 --platform linux/amd64 image & ping -n 30 127.0.0.1 > nul"];
        }
        else
        {
            engine = temp.Combine("fake-docker");
            File.WriteAllText(engine, "#!/bin/sh\nif [ \"$1\" = \"rm\" ]; then printf '%s' \"$*\" > \"" + marker + "\"; fi\nexit 0\n");
            File.SetUnixFileMode(engine, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            fileName = "/bin/sh";
            arguments = ["-c", "echo \"info: stage 'aot': docker run --rm --name stardewmapi-aot-test123 --platform linux/amd64 image\"; sleep 30"];
        }

        using var cts = new CancellationTokenSource();
        var lines = new List<OutputLine>();
        var runTask = new BuildProcessRunner().RunAsync(
            fileName,
            arguments,
            workingDirectory: null,
            environment: new Dictionary<string, string> { ["DOCKER"] = engine },
            onLine: line =>
            {
                lock (lines)
                {
                    lines.Add(line);
                }
            },
            cts.Token);

        await Task.Delay(700);
        cts.Cancel();
        var result = await runTask;

        Assert.True(result.Started);
        Assert.True(result.Cancelled);
        Assert.True(File.Exists(marker), "fake engine was not invoked for container cleanup; lines: " + string.Join(" | ", lines.Select(line => line.Text)));
        Assert.Contains("stardewmapi-aot-test123", File.ReadAllText(marker));
        Assert.Contains(lines, line => line.Text.Contains("removed container", StringComparison.OrdinalIgnoreCase));
    }
}
