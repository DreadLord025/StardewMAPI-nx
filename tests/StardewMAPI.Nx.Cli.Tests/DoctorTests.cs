using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

public sealed class DoctorTests
{
    private static readonly string[] CanonicalScripts =
    [
        "stage_prepare.sh",
        "stage_patch.sh",
        "stage_aot.sh",
        "stage_link.sh",
        "stage_package.sh",
    ];

    [Fact]
    public void CheckStageScripts_AllPresent_ReturnsOk()
    {
        using var temp = new TemporaryDirectory();
        foreach (var name in CanonicalScripts)
        {
            temp.CreateFile($"scripts/{name}", "#!/usr/bin/env bash\n");
        }

        var check = DoctorCommand.CheckStageScripts(temp.Path);

        Assert.Equal("stage-scripts", check.Id);
        Assert.Equal("ok", check.Status);
        Assert.Contains("5/5", check.Details);
        Assert.Null(check.Hint);
    }

    [Fact]
    public void CheckStageScripts_MissingScripts_ReturnsWarnWithMissingNames()
    {
        using var temp = new TemporaryDirectory();
        temp.CreateFile("scripts/stage_prepare.sh", "#!/usr/bin/env bash\n");

        var check = DoctorCommand.CheckStageScripts(temp.Path);

        Assert.Equal("stage-scripts", check.Id);
        Assert.Equal("warn", check.Status);
        Assert.Contains("1/5", check.Details);
        Assert.Contains("stage_package.sh", check.Details);
        Assert.NotNull(check.Hint);
    }

    [Fact]
    public void CheckStageScripts_NullRoot_ReturnsWarn()
    {
        var check = DoctorCommand.CheckStageScripts(null);

        Assert.Equal("warn", check.Status);
        Assert.NotNull(check.Hint);
    }

    [Fact]
    public void CheckNativeTestNros_Present_ReturnsOk_Absent_ReturnsSkipped()
    {
        using var temp = new TemporaryDirectory();
        temp.CreateFile("native/hello/out/hello.nro", "fake");
        temp.CreateFile("native/vk-smoke/out/vk-smoke.nro", "fake");

        var ok = DoctorCommand.CheckNativeTestNros(temp.Path);

        Assert.Equal("native-test-nros", ok.Id);
        Assert.Equal("ok", ok.Status);
        Assert.Contains("hello.nro", ok.Details);
        Assert.Contains("vk-smoke.nro", ok.Details);

        using var empty = new TemporaryDirectory();
        var skipped = DoctorCommand.CheckNativeTestNros(empty.Path);

        Assert.Equal("skipped", skipped.Status);
    }

    [Fact]
    public void CheckMtpTool_BuiltExe_ReturnsOk_Absent_ReturnsSkipped()
    {
        using var temp = new TemporaryDirectory();
        temp.CreateFile("tools/mtp-tool/bin/Release/net11.0/mtp-tool.exe", "fake");

        var ok = DoctorCommand.CheckMtpTool(temp.Path);

        Assert.Equal("mtp-tool", ok.Id);
        Assert.Equal("ok", ok.Status);
        Assert.Contains("mtp-tool.exe", ok.Details);

        using var empty = new TemporaryDirectory();
        var skipped = DoctorCommand.CheckMtpTool(empty.Path);

        Assert.Equal("skipped", skipped.Status);
    }

    [Fact]
    public void CheckMtpTool_DebugExe_ReturnsOk()
    {
        using var temp = new TemporaryDirectory();
        temp.CreateFile("tools/mtp-tool/bin/Debug/net11.0/mtp-tool.exe", "fake");

        var check = DoctorCommand.CheckMtpTool(temp.Path);

        Assert.Equal("ok", check.Status);
        Assert.Contains("Debug", check.Details);
    }

    [Fact]
    public void CheckNexiumEmulator_ExplicitPath_ReturnsOkOrWarn()
    {
        using var temp = new TemporaryDirectory();
        var exePath = temp.CreateFile("nexium.exe", "fake");

        var ok = DoctorCommand.CheckNexiumEmulator(new CommandOptions { EmulatorPath = exePath });

        Assert.Equal("nexium", ok.Id);
        Assert.Equal("ok", ok.Status);
        Assert.Contains(exePath, ok.Details);
        Assert.Contains("--emulator", ok.Details);

        var missing = DoctorCommand.CheckNexiumEmulator(new CommandOptions { EmulatorPath = temp.PathOf("missing-nexium.exe") });

        Assert.Equal("warn", missing.Status);
        Assert.Contains("not found", missing.Details);
        Assert.NotNull(missing.Hint);
    }

    [Fact]
    public async Task Doctor_Json_ReportsReadOnlyToolchainChecksWithoutFailing()
    {
        var result = await CliRunner.RunAsync("doctor", "--json");

        using var document = result.ParseJson();
        var root = document.RootElement;
        var checks = root.GetProperty("Checks").EnumerateArray().ToArray();
        var newCheckIds = new[] { "nexium", "stage-scripts", "native-test-nros", "mtp-tool", "docker-images" };
        foreach (var id in newCheckIds)
        {
            var check = checks.Single(candidate => candidate.GetProperty("Id").GetString() == id);
            var status = check.GetProperty("Status").GetString();
            Assert.Contains(status, new[] { "ok", "warn", "skipped" });
            Assert.False(string.IsNullOrWhiteSpace(check.GetProperty("Title").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(check.GetProperty("Details").GetString()));
        }

        var summary = root.GetProperty("Summary");
        var fail = summary.GetProperty("Fail").GetInt32();
        Assert.Equal(fail == 0 ? 0 : 1, result.ExitCode);
        Assert.Equal(fail == 0, summary.GetProperty("Success").GetBoolean());
        Assert.Equal(checks.Length, summary.GetProperty("Ok").GetInt32() + summary.GetProperty("Warn").GetInt32() + fail + summary.GetProperty("Skipped").GetInt32());
    }

    [Fact]
    public async Task Doctor_HumanOutput_ListsNewChecks()
    {
        var result = await CliRunner.RunAsync("doctor");

        Assert.Contains("NeXium emulator", result.StdOut);
        Assert.Contains("Canonical stage scripts", result.StdOut);
        Assert.Contains("Native test NROs", result.StdOut);
        Assert.Contains("mtp-tool", result.StdOut);
        Assert.Contains("Docker toolchain images", result.StdOut);
        Assert.Contains("Summary", result.StdOut);
    }
}
