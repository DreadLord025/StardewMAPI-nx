using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class LogClassifierTests
{
    [Theory]
    [InlineData("error: stage 'aot' failed with exit code 7 (log: C:\\work\\logs\\aot.log).")]
    [InlineData("[ERROR] GAME_PATH_NOT_PROVIDED")]
    [InlineData("ERROR: something broke")]
    [InlineData("Unhandled exception. System.NullReferenceException: Object reference not set to an instance of an object.")]
    [InlineData("System.InvalidOperationException: There was an error generating the XML document")]
    [InlineData("error[GAME_WARNING]: Required file is missing: 'xTile.dll'")]
    [InlineData("FAILED tests/foo.py::test_bar - AssertionError: boom")]
    [InlineData("[FAIL] something")]
    [InlineData("Build failed with exit code 7 (stage 'aot' exited 7).")]
    [InlineData("error: build failed with exit code 7 in 3.4 s. Per-stage logs: C:\\work\\logs")]
    [InlineData("FATAL: cannot continue")]
    [InlineData("panic: runtime error: index out of range")]
    [InlineData("Process aborted")]
    [InlineData("Traceback (most recent call last):")]
    [InlineData("  at Foo.Bar()")]
    [InlineData("   at Foo.Bar() in C:\\src\\Foo.cs:line 42")]
    [InlineData("    at Mono.Cecil.ModuleDefinition.ReadModule(String fileName)")]
    [InlineData("   at Foo.Bar in /src/Foo.cs:line 12")]
    [InlineData("script exited with code 3")]
    [InlineData("process returned exit code 1")]
    [InlineData("✗ check failed")]
    [InlineData("  FAIL: Stardew Valley game folder: No game folder selected.")]
    [InlineData("Unhandled exception.")]
    public void Classify_ErrorLines_ReturnsError(string line)
    {
        Assert.Equal(LogLineKind.Error, LogClassifier.Classify(line));
        Assert.Equal(LogLineKind.Error, new LogClassifier().ClassifyStateful(line));
    }

    [Theory]
    [InlineData("warning: CLI capability probe: unsupported option")]
    [InlineData("warning IL2026: Mono.Cecil...: Using member 'X' can break functionality")]
    [InlineData("WARN: Compatible MonoGame.Framework.dll: Not found at native/monogame-compat/out/MonoGame.Framework.dll")]
    [InlineData("  WARN: prod.keys (NSP): No prod.keys file selected.")]
    [InlineData("stage bake: skipped")]
    [InlineData("SKIPPED native build step")]
    [InlineData("ContentReaders: skipped")]
    [InlineData("unsupported option '--foo' ignored")]
    [InlineData("I/O timeout, retrying (2/3)")]
    [InlineData("missing optional overlay directory")]
    [InlineData("optional dependency not found")]
    [InlineData("deprecated api used")]
    [InlineData("patch not applied")]
    [InlineData("verified=False")]
    [InlineData("Build warnings (2)")]
    [InlineData("ok: Plan generated successfully (5 stages, 3 contributions, 9 warning(s)).")]
    public void Classify_WarningLines_ReturnsWarning(string line)
    {
        Assert.Equal(LogLineKind.Warning, LogClassifier.Classify(line));
        Assert.Equal(LogLineKind.Warning, new LogClassifier().ClassifyStateful(line));
    }

    [Theory]
    [InlineData("ok: Build completed in 7018 ms: 5 stage(s) ran, output in C:\\out.")]
    [InlineData("ok: Plan generated successfully")]
    [InlineData("info: stage 'link' completed")]
    [InlineData("ok: stage 'prepare' completed")]
    [InlineData("Passed")]
    [InlineData("PASSED managed Main end rc=0")]
    [InlineData("verified=True")]
    [InlineData("3 edits applied")]
    [InlineData("Built 71/71 modules")]
    [InlineData("Copied 19 files")]
    [InlineData("process finished")]
    [InlineData("Build succeeded (exit code 0) in 12.3 s.")]
    [InlineData("build succeeded (exit code 0) in 1.2 s.")]
    [InlineData("✓ done")]
    [InlineData("[prepare] switch-smapi: stages done")]
    [InlineData("Tests: 87 passed, 0 failed")]
    [InlineData("manifest: C:\\out\\build-manifest.json (success=True)")]
    [InlineData("  stage prepare: completed")]
    [InlineData("  OK: Repository root & stage scripts")]
    [InlineData("exit code 0")]
    [InlineData("exited with code 0")]
    public void Classify_SuccessLines_ReturnsSuccess(string line)
    {
        Assert.Equal(LogLineKind.Success, LogClassifier.Classify(line));
        Assert.Equal(LogLineKind.Success, new LogClassifier().ClassifyStateful(line));
    }

    [Theory]
    [InlineData("info: stage 'prepare': \"C:\\repo\\scripts\\stage_prepare.sh\" --workdir C:\\work")]
    [InlineData("artifacts:")]
    [InlineData("  nro: C:\\work\\build\\link\\StardewMAPI-nx.nro (234,897,104 bytes) sha256 18d79caa...")]
    [InlineData("  env STARDEWMAPI_NX_ROOT=C:\\repo")]
    [InlineData("Mod ErrorHandler loaded")]
    [InlineData("  at least one mod enabled")]
    [InlineData("Processing 3 files")]
    [InlineData("  [dir] sdcard\\")]
    [InlineData("preflight: 0 failure(s), 0 warning(s); CLI: C:\\repo\\cli.dll; repo: C:\\repo")]
    [InlineData("Checked 12 files: 0 errors, 0 warnings")]
    [InlineData("no failures detected")]
    [InlineData("0 exceptions, 0 warnings")]
    [InlineData("> dotnet C:\\repo\\stardewmapi-nx.dll build --game-dir C:\\game --out-dir C:\\out --no-color")]
    [InlineData("  stage aot: running")]
    [InlineData("note: listing output folder")]
    public void Classify_NeutralLines_ReturnsInfo(string line)
    {
        Assert.Equal(LogLineKind.Info, LogClassifier.Classify(line));
        Assert.Equal(LogLineKind.Info, new LogClassifier().ClassifyStateful(line));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void Classify_BlankLines_ReturnsNone(string? line)
    {
        Assert.Equal(LogLineKind.None, LogClassifier.Classify(line));
        Assert.Equal(LogLineKind.None, new LogClassifier().ClassifyStateful(line));
    }

    [Fact]
    public void Classify_Precedence_ErrorOverWarningAndSuccess_WarningOverSuccess()
    {
        Assert.Equal(LogLineKind.Error, LogClassifier.Classify("warning: failed to load config"));
        Assert.Equal(LogLineKind.Error, LogClassifier.Classify("ok: completed but error: disk full"));
        Assert.Equal(LogLineKind.Warning, LogClassifier.Classify("completed with warnings"));
        Assert.Equal(LogLineKind.Warning, LogClassifier.Classify("ok: skipped optional step"));
        Assert.Equal(LogLineKind.Warning, LogClassifier.Classify("Stage done, but verification not applied"));
    }

    [Fact]
    public void Classify_WarningLineWithNonZeroExitValue_IsErrorBecauseErrorPrecedence()
    {
        Assert.Equal(LogLineKind.Error, LogClassifier.Classify("warning: 'build --help' exited with code 2"));
    }

    [Theory]
    [InlineData("\u001b[31merror:\u001b[0m failed to run stage")]
    [InlineData("\u001b[1;31mFAILED\u001b[0m")]
    public void Classify_StripsAnsiBeforeMatching_Error(string line)
    {
        Assert.Equal(LogLineKind.Error, LogClassifier.Classify(line));
    }

    [Theory]
    [InlineData("\u001b[32mok:\u001b[0m completed", "ok: completed", LogLineKind.Success)]
    [InlineData("\u001b[33mwarning:\u001b[0m retrying", "warning: retrying", LogLineKind.Warning)]
    public void Classify_StripsAnsiBeforeMatching_NotError(string line, string stripped, LogLineKind expected)
    {
        Assert.Equal(expected, LogClassifier.Classify(line));
        Assert.Equal(stripped, LogClassifier.StripAnsi(line));
        Assert.False(LogClassifier.StripAnsi(line).Contains('\u001b', StringComparison.Ordinal));
    }

    [Fact]
    public void ClassifyStateful_StackFramesAfterException_AreErrorUntilNextNormalLine()
    {
        var classifier = new LogClassifier();

        Assert.Equal(LogLineKind.Error, classifier.ClassifyStateful("System.InvalidOperationException: boom"));
        Assert.Equal(LogLineKind.Error, classifier.ClassifyStateful("   at Foo.Bar"));
        Assert.Equal(LogLineKind.Error, classifier.ClassifyStateful("   --- End of inner exception stack trace ---"));
        Assert.Equal(LogLineKind.Error, classifier.ClassifyStateful("   at Foo.Baz"));
        Assert.Equal(LogLineKind.Info, classifier.ClassifyStateful("next normal line"));
        Assert.Equal(LogLineKind.Info, classifier.ClassifyStateful("   at Foo.Bar"));
    }

    [Fact]
    public void ClassifyStateful_PythonTracebackFrames_AreError()
    {
        var classifier = new LogClassifier();

        Assert.Equal(LogLineKind.Error, classifier.ClassifyStateful("Traceback (most recent call last):"));
        Assert.Equal(LogLineKind.Error, classifier.ClassifyStateful("  File \"tools/foo.py\", line 12, in main"));
        Assert.Equal(LogLineKind.Error, classifier.ClassifyStateful("    raise ValueError(\"bad input\")"));
        Assert.Equal(LogLineKind.Error, classifier.ClassifyStateful("ValueError: bad input"));
        Assert.Equal(LogLineKind.Info, classifier.ClassifyStateful("next stage line"));
        Assert.Equal(LogLineKind.Success, classifier.ClassifyStateful("next stage done"));
    }

    [Fact]
    public void ClassifyStateful_BlankLineEndsErrorBlock()
    {
        var classifier = new LogClassifier();

        Assert.Equal(LogLineKind.Error, classifier.ClassifyStateful("error: stage 'aot' failed"));
        Assert.Equal(LogLineKind.None, classifier.ClassifyStateful(string.Empty));
        Assert.Equal(LogLineKind.Info, classifier.ClassifyStateful("   at Foo.Bar"));
    }

    [Fact]
    public void ClassifyStateful_ResetClearsErrorContext()
    {
        var classifier = new LogClassifier();
        Assert.Equal(LogLineKind.Error, classifier.ClassifyStateful("Exception: boom"));
        classifier.Reset();
        Assert.Equal(LogLineKind.Info, classifier.ClassifyStateful("   at Foo.Bar"));
    }

    [Fact]
    public void Classify_Stateless_IgnoresErrorContext_ButRecognizesRealStackFrames()
    {
        Assert.Equal(LogLineKind.Error, LogClassifier.Classify("   at Foo.Bar()"));
        Assert.Equal(LogLineKind.Info, LogClassifier.Classify("   at Foo.Bar"));
        Assert.Equal(LogLineKind.Info, LogClassifier.Classify("  File \"tools/foo.py\", line 12, in main"));
    }

    [Fact]
    public void Classify_RealCliFailureTailSnippet_ColorsErrorLines()
    {
        var lines = new[]
        {
            "error: stage 'aot' failed with exit code 7 (log: C:\\work\\logs\\aot.log).",
            "  --- last 40 log line(s) ---",
            "  Unhandled exception. System.NullReferenceException: Object reference not set to an instance of an object.",
            "     at StardewValley.Game1.Update(GameTime gameTime) in C:\\src\\Game1.cs:line 123",
            "     at Microsoft.Xna.Framework.Game.Tick()",
        };

        var kinds = lines.Select(LogClassifier.Classify).ToArray();

        Assert.Equal(LogLineKind.Error, kinds[0]);
        Assert.Equal(LogLineKind.Info, kinds[1]);
        Assert.Equal(LogLineKind.Error, kinds[2]);
        Assert.Equal(LogLineKind.Error, kinds[3]);
        Assert.Equal(LogLineKind.Error, kinds[4]);
    }

    [Fact]
    public void Classify_RealCliSuccessAndWarningSamples()
    {
        Assert.Equal(LogLineKind.Warning, LogClassifier.Classify("  warning[SWITCH_SMAPI_ARTIFACT_MISSING]: Required artifact 'SwitchSMAPI.dll' was not found."));
        Assert.Equal(LogLineKind.Warning, LogClassifier.Classify("  warning[OVERLAY_NOT_FOUND]: Default Switch assets overlay not found at 'C:\\repo\\assets\\switch'."));
        Assert.Equal(LogLineKind.Warning, LogClassifier.Classify("  warning[GAME_WARNING]: Required file is missing: 'xTile.dll'"));
        Assert.Equal(LogLineKind.Error, LogClassifier.Classify("  error[SWITCH_SMAPI_ARTIFACT_MISSING]: Required artifact 'SwitchSMAPI.dll' was not found."));
        Assert.Equal(LogLineKind.Success, LogClassifier.Classify("Build completed in 7018 ms: 5 stage(s) ran, output in C:\\out."));
        Assert.Equal(LogLineKind.Success, LogClassifier.Classify("  OK: prod.keys (NSP)"));
        Assert.Equal(LogLineKind.Warning, LogClassifier.Classify("  WARN: Mods folder (optional): No <mod>/manifest.json found"));
        Assert.Equal(LogLineKind.Error, LogClassifier.Classify("  FAIL: prod.keys (NSP): prod.keys is missing required key name(s): header_key"));
    }

    [Fact]
    public void StripAnsi_RemovesColorSequences_AndKeepsText()
    {
        Assert.Equal("info: stage 'prepare': bash", LogClassifier.StripAnsi("\u001b[36minfo:\u001b[0m stage \u001b[1m'prepare'\u001b[0m: bash"));
        Assert.Equal(string.Empty, LogClassifier.StripAnsi(null));
        Assert.Equal("plain", LogClassifier.StripAnsi("plain"));
    }
}
