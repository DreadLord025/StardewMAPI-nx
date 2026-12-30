using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;
using StardewMAPI.Nx.Patcher.Cli;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>
/// End-to-end tests for the opt-in offline transpiler pipeline: <see cref="PatchApplier"/> spawns the
/// StardewMAPI.Nx.TranspilerHost worker (net8.0 + real Lib.Harmony 2.3.3), imports the normalized IL
/// back into Cecil and writes the patched target assembly.
/// </summary>
[TestFixture]
public sealed class TranspilerTests
{
    private sealed class TranspilerApplyResult : IDisposable
    {
        public required PatchApplicationReport Report { get; init; }

        public required string Workspace { get; init; }

        public required string TargetDirectory { get; init; }

        public required string OutputDirectory { get; init; }

        public required string OutputAssemblyPath { get; init; }

        public void Dispose() => TestPaths.TryDeleteDirectory(Workspace);
    }

    private static string FixtureModTranspilerAssembly => Path.Combine(AppContext.BaseDirectory, "FixtureModTranspiler.dll");

    private static string FixtureTargetTranspilerAssembly => Path.Combine(AppContext.BaseDirectory, "FixtureTargetTranspiler.dll");

    private static TranspilerApplyResult Apply(bool enableTranspilers, int timeoutSeconds = 30, string? hostPath = null)
    {
        string workspace = TestPaths.CreateTempWorkspace();
        string targetDirectory = Path.Combine(workspace, "target");
        Directory.CreateDirectory(targetDirectory);
        File.Copy(FixtureTargetTranspilerAssembly, Path.Combine(targetDirectory, "FixtureTargetTranspiler.dll"));
        string outputDirectory = Path.Combine(workspace, "out");

        var report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [FixtureModTranspilerAssembly],
            TargetDirectories = [targetDirectory],
            OutputDirectory = outputDirectory,
            EnableTranspilers = enableTranspilers,
            TranspilerTimeoutSeconds = timeoutSeconds,
            TranspilerHostPath = hostPath,
        });

        return new TranspilerApplyResult
        {
            Report = report,
            Workspace = workspace,
            TargetDirectory = targetDirectory,
            OutputDirectory = outputDirectory,
            OutputAssemblyPath = Path.Combine(outputDirectory, "FixtureTargetTranspiler.dll"),
        };
    }

    [Test]
    public void Apply_WithoutTranspilers_KeepsTranspilersUnsupportedAndUnchanged()
    {
        using var fixture = Apply(enableTranspilers: false);
        var report = fixture.Report;

        Assert.That(report.Errors, Is.Empty);
        Assert.That(report.Applied.Select(e => e.Patch.SourceType), Is.EquivalentTo(new[]
        {
            "FixtureModTranspiler.ScalePostfixPatch",
            "FixtureModTranspiler.ThrowMePrefixPatch",
        }));
        Assert.That(report.Unsupported, Has.Count.EqualTo(16));
        Assert.That(report.Unsupported.All(e => e.Patch.PatchKind == PatchKind.Transpiler), Is.True);
        Assert.That(report.Unsupported.All(e => e.Reason.Contains("not supported", StringComparison.OrdinalIgnoreCase)), Is.True);
        Assert.That(report.Unsupported.All(e => e.Reason.Contains("--transpilers", StringComparison.Ordinal)), Is.True);
        Assert.That(report.Applied.Any(e => e.TranspilerRun is not null), Is.False);
    }

    [Test]
    public void Apply_WithTranspilers_ReportsAppliedAndUnsupportedOutcomes()
    {
        using var fixture = Apply(enableTranspilers: true);
        var report = fixture.Report;

        Assert.That(report.Errors, Is.Empty);
        Assert.That(report.Skipped, Is.Empty);

        var applied = report.Applied.Select(e => $"{e.Patch.SourceType}:{e.Patch.SourceMethod}").ToHashSet(StringComparer.Ordinal);
        Assert.That(applied, Is.EquivalentTo(new[]
        {
            "FixtureModTranspiler.LinearReplacePatch:Transpiler",
            "FixtureModTranspiler.ScalePostfixPatch:Postfix",
            "FixtureModTranspiler.CodeMatcherInsertPatch:Transpiler",
            "FixtureModTranspiler.LabelAndLocalPatch:Transpiler",
            "FixtureModTranspiler.ChainFirstPatch:Transpiler",
            "FixtureModTranspiler.ChainSecondPatch:Transpiler",
            "FixtureModTranspiler.PreserveBlocksPatch:Transpiler",
            "FixtureModTranspiler.HelperCallPatch:Transpiler",
            "FixtureModTranspiler.FieldOperandPatch:Transpiler",
            "FixtureModTranspiler.GenericOperandPatch:Transpiler",
            "FixtureModTranspiler.NullReturnPatch:Transpiler",
            "FixtureModTranspiler.HangingTranspilerPatch:Transpiler",
            "FixtureModTranspiler.ThrowMePrefixPatch:Prefix",
        }));

        var unsupported = report.Unsupported.ToDictionary(e => e.Patch.SourceType, e => e.Reason, StringComparer.Ordinal);
        Assert.That(unsupported.Keys, Is.EquivalentTo(new[]
        {
            "FixtureModTranspiler.ThrowingTranspilerPatch",
            "FixtureModTranspiler.BadParameterTranspilerPatch",
            "FixtureModTranspiler.MalformedBlockTranspilerPatch",
            "FixtureModTranspiler.UndefinedLabelTranspilerPatch",
            "FixtureModTranspiler.CapturedClosureTranspilerPatch",
        }));
        Assert.That(unsupported["FixtureModTranspiler.ThrowingTranspilerPatch"], Does.Contain("transpiler-boom"));
        Assert.That(unsupported["FixtureModTranspiler.ThrowingTranspilerPatch"], Does.Contain("InvalidOperationException"));
        // Rejected by the Patcher's up-front transpiler signature validation (no worker spawn needed).
        Assert.That(unsupported["FixtureModTranspiler.BadParameterTranspilerPatch"], Does.Contain("HarmonyLib.Harmony"));
        Assert.That(unsupported["FixtureModTranspiler.BadParameterTranspilerPatch"], Does.Contain("not supported"));
        Assert.That(unsupported["FixtureModTranspiler.MalformedBlockTranspilerPatch"], Does.Contain("BeginCatchBlock without an open try block"));
        Assert.That(unsupported["FixtureModTranspiler.UndefinedLabelTranspilerPatch"], Does.Contain("not attached to any instruction"));
        Assert.That(unsupported["FixtureModTranspiler.CapturedClosureTranspilerPatch"], Does.Contain("CallClosure").And.Contain("dynamic"));
        Assert.That(report.Unsupported.All(e => e.OutputAssemblyPath is null), Is.True);

        // The throwing transpiler fails in degraded mode: the prefix on the same target still applies.
        Assert.That(applied.Contains("FixtureModTranspiler.ThrowMePrefixPatch:Prefix"), Is.True);

        // Host diagnostics on applied transpiler entries.
        var linear = report.Applied.Single(e => e.Patch.SourceType == "FixtureModTranspiler.LinearReplacePatch");
        Assert.That(linear.TranspilerRun, Is.Not.Null);
        Assert.That(linear.TranspilerRun!.HarmonyVersion, Is.EqualTo("2.3.3.0"));
        Assert.That(linear.TranspilerRun.Host, Is.EqualTo("harmony-2.3.3.0"));
        Assert.That(linear.TranspilerRun.Runtime, Does.StartWith("8."));
        Assert.That(linear.TranspilerRun.Steps, Has.Count.EqualTo(1));
        Assert.That(linear.TranspilerRun.Steps[0].Transpiler, Is.EqualTo("FixtureModTranspiler.LinearReplacePatch:Transpiler"));
        Assert.That(linear.TranspilerRun.Steps[0].ReturnedNull, Is.False);
        Assert.That(linear.TranspilerRun.InstructionsAfter, Is.EqualTo(4));
        Assert.That(linear.Reason, Does.Contain("transpiler chain applied by harmony-2.3.3.0"));

        // Chained transpilers run in priority order (600 before 300) in one worker invocation.
        var chain = report.Applied.Single(e => e.Patch.SourceType == "FixtureModTranspiler.ChainFirstPatch");
        Assert.That(chain.TranspilerRun!.Steps.Select(s => s.Transpiler), Is.EqualTo(new[]
        {
            "FixtureModTranspiler.ChainFirstPatch:Transpiler",
            "FixtureModTranspiler.ChainSecondPatch:Transpiler",
        }));
        Assert.That(chain.TranspilerRun.Steps[0].After, Is.EqualTo(chain.TranspilerRun.Steps[1].Before));

        var nullReturn = report.Applied.Single(e => e.Patch.SourceType == "FixtureModTranspiler.NullReturnPatch");
        Assert.That(nullReturn.TranspilerRun!.Steps[0].ReturnedNull, Is.True);

        // Report round-trips through JSON with the transpiler diagnostics.
        var roundTripped = PatcherJson.Deserialize<PatchApplicationReport>(PatcherJson.Serialize(report));
        Assert.That(roundTripped, Is.Not.Null);
        Assert.That(roundTripped!.Applied.Single(e => e.Patch.SourceType == "FixtureModTranspiler.ChainFirstPatch").TranspilerRun!.Steps, Has.Count.EqualTo(2));
        Assert.That(roundTripped.Unsupported.Single(e => e.Patch.SourceType == "FixtureModTranspiler.ThrowingTranspilerPatch").Reason, Does.Contain("transpiler-boom"));
    }

    [Test]
    public void Apply_WithTranspilers_TimedOutTranspiler_IsKilledAndReported()
    {
        string flagDirectory = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.Patcher.Tests");
        Directory.CreateDirectory(flagDirectory);
        string hangFlag = Path.Combine(flagDirectory, "hang-transpiler.flag");
        File.WriteAllText(hangFlag, "1");
        try
        {
            using var fixture = Apply(enableTranspilers: true, timeoutSeconds: 2);
            Assert.That(fixture.Report.Errors, Is.Empty);

            // The runaway worker was killed after the timeout and reported as unsupported; its target body
            // is left untouched and even the prefix on the same target still applies.
            var hangingMatches = fixture.Report.Unsupported.Where(e => e.Patch.SourceType == "FixtureModTranspiler.HangingTranspilerPatch").ToList();
            Assert.That(hangingMatches, Is.Not.Empty,
                "Unsupported: " + string.Join(" | ", fixture.Report.Unsupported.Select(e => e.Patch.SourceType + "=" + e.Reason))
                + " // Skipped: " + string.Join(" | ", fixture.Report.Skipped.Select(e => e.Patch.SourceType + "=" + e.Reason))
                + " // Applied: " + string.Join(",", fixture.Report.Applied.Select(e => e.Patch.SourceType)));
            var hanging = hangingMatches.Single();
            Assert.That(hanging.Reason, Does.Contain("timed out"));
            Assert.That(hanging.OutputAssemblyPath, Is.Null);
            Assert.That(fixture.Report.Unsupported.All(e => e.OutputAssemblyPath is null), Is.True);

            using var assembly = AssemblyDefinition.ReadAssembly(fixture.OutputAssemblyPath);
            var hangTarget = GetMethod(assembly.MainModule, "HangTarget", 1);
            Assert.That(hangTarget.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.DeclaringType.FullName.StartsWith("FixtureModTranspiler", StringComparison.Ordinal)), Is.False);
        }
        finally
        {
            try { File.Delete(hangFlag); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Test]
    public void Apply_WithTranspilers_PatchedIlExecutesViaReflection()
    {
        using var fixture = Apply(enableTranspilers: true);
        Assert.That(fixture.Report.Errors, Is.Empty);

        // Every method of the patched target passes the shared IL verifier after transpile + injection.
        using (var assembly = AssemblyDefinition.ReadAssembly(fixture.OutputAssemblyPath))
        {
            var targets = assembly.MainModule.GetType("FixtureTargetTranspiler.TranspilerTargets")!;
            foreach (MethodDefinition method in targets.Methods.Where(m => m.HasBody))
            {
                Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(method), Is.Empty, $"IL verification failed for {method.Name}");
            }

            // Scale: ldc.i4.3 -> ldc.i4 7, then postfix (+1000) injected on the transpiled body.
            var scale = GetMethod(assembly.MainModule, "Scale", 1);
            Assert.That(scale.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldc_I4 && i.Operand is int v && v == 7), Is.True);
            Assert.That(CountCalls(scale, "FixtureModTranspiler.ScalePostfixPatch", "Postfix"), Is.EqualTo(1));

            // AddWithBranch: new local + new label + short branch widened to long form; the transpiler
            // added a third ret ahead of the original body (which itself has two returns).
            var branch = GetMethod(assembly.MainModule, "AddWithBranch", 2);
            Assert.That(branch.Body.Variables, Has.Count.EqualTo(1));
            Assert.That(branch.Body.Instructions.Any(i => i.OpCode.Code == Code.Blt_S), Is.False);
            Assert.That(branch.Body.Instructions.Any(i => i.OpCode.Code == Code.Blt), Is.True);
            Assert.That(branch.Body.Instructions.Count(i => i.OpCode.Code == Code.Ret), Is.EqualTo(3));

            // Chain: high-priority +10 rewritten to +20 by the second transpiler.
            var chain = GetMethod(assembly.MainModule, "Chain", 1);
            Assert.That(chain.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldc_I4 && i.Operand is int v && v == 20), Is.True);
            Assert.That(chain.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldc_I4 && i.Operand is int v && v == 10), Is.False);

            // WithTryFinally: original finally region preserved through transpiler import.
            var tryFinally = GetMethod(assembly.MainModule, "WithTryFinally", 1);
            Assert.That(tryFinally.Body.ExceptionHandlers, Has.Count.EqualTo(1));
            Assert.That(tryFinally.Body.ExceptionHandlers[0].HandlerType, Is.EqualTo(ExceptionHandlerType.Finally));
            Assert.That(tryFinally.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldc_I4 && i.Operand is int v && v == 100), Is.True);

            // UseHelper: call to TranspilerHelpers.Twice emitted through AccessTools + CodeInstruction.
            var useHelper = GetMethod(assembly.MainModule, "UseHelper", 1);
            Assert.That(useHelper.Body.Instructions.Any(i =>
                i.OpCode.Code == Code.Call &&
                i.Operand is MethodReference mr &&
                mr.DeclaringType.FullName == "FixtureTargetTranspiler.TranspilerHelpers" &&
                mr.Name == "Twice"), Is.True);

            // AddBonus: ldsfld TranspilerHelpers::Bonus emitted through CodeInstruction.LoadField.
            var addBonus = GetMethod(assembly.MainModule, "AddBonus", 1);
            Assert.That(addBonus.Body.Instructions.Any(i =>
                i.OpCode.Code == Code.Ldsfld &&
                i.Operand is FieldReference fr &&
                fr.DeclaringType.FullName == "FixtureTargetTranspiler.TranspilerHelpers" &&
                fr.Name == "Bonus"), Is.True);

            // CountOf: generic instance operand List<int>::get_Count; the transpiler changed callvirt to call.
            var countOf = GetMethod(assembly.MainModule, "CountOf", 1);
            Assert.That(countOf.Body.Instructions.Any(i =>
                i.OpCode.Code == Code.Call &&
                i.Operand is MethodReference mr &&
                mr.DeclaringType.FullName == "System.Collections.Generic.List`1<System.Int32>" &&
                mr.Name == "get_Count"), Is.True);

            // Failed transpilers leave their target bodies untouched (no calls to mod code).
            var closureTarget = GetMethod(assembly.MainModule, "ClosureTarget", 1);
            Assert.That(closureTarget.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.DeclaringType.FullName.StartsWith("FixtureModTranspiler", StringComparison.Ordinal)), Is.False);
        }

        var loadContext = new TestLoadContext();
        try
        {
            var targetAssembly = loadContext.LoadAssembly(fixture.OutputAssemblyPath);
            var targetsType = targetAssembly.GetType("FixtureTargetTranspiler.TranspilerTargets", throwOnError: true)!;
            var instance = Activator.CreateInstance(targetsType)!;

            int Invoke(string name, params object[] args)
            {
                object? result = targetsType.GetMethod(name, args.Select(a => a.GetType()).ToArray())!.Invoke(instance, args);
                return (int)result!;
            }

            Assert.That(Invoke("Scale", 2), Is.EqualTo(1014)); // (2 * 7) + 1000
            Assert.That(Invoke("Add", 2, 3), Is.EqualTo(11)); // 2 + 3 + bias(1) + 5
            Assert.That(Invoke("Add", 0, 0), Is.EqualTo(6)); // 0 + 0 + bias(1) + 5
            Assert.That(Invoke("AddWithBranch", 60, 1), Is.EqualTo(420)); // a >= 50 -> a * 7
            Assert.That(Invoke("AddWithBranch", 10, 1), Is.EqualTo(11)); // 10 + 1
            Assert.That(Invoke("AddWithBranch", -5, 1), Is.EqualTo(-1));
            Assert.That(Invoke("Chain", 1), Is.EqualTo(22)); // 1 + 1 + 20
            Assert.That(Invoke("Chain", 10), Is.EqualTo(31));
            Assert.That(Invoke("WithTryFinally", 4), Is.EqualTo(107)); // 0+1+2+3 + bias(1) + 100
            Assert.That(Invoke("UseHelper", 3), Is.EqualTo(7)); // Twice(3) + 1
            Assert.That(Invoke("AddBonus", 3), Is.EqualTo(9)); // 3 + 1 + Bonus(5)
            Assert.That(Invoke("CountOf", new List<int> { 1, 2, 3 }), Is.EqualTo(3));
            Assert.That(Invoke("NullTranspilerTarget", 2), Is.EqualTo(7));
            Assert.That(Invoke("ThrowMe", 7), Is.EqualTo(1007)); // throwing transpiler: prefix still applied
            Assert.That(Invoke("BadParameterTarget", 4), Is.EqualTo(4));
            Assert.That(Invoke("MalformedBlockTarget", 4), Is.EqualTo(4));
            Assert.That(Invoke("UndefinedLabelTarget", 4), Is.EqualTo(4));
            Assert.That(Invoke("ClosureTarget", 3), Is.EqualTo(6));
            Assert.That(Invoke("HangTarget", 9), Is.EqualTo(9));
        }
        finally
        {
            loadContext.Unload();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    [Test]
    public void Cli_Apply_WithTranspilers_WritesReportAndAppliedPlan()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        try
        {
            string targetDirectory = Path.Combine(workspace, "target");
            Directory.CreateDirectory(targetDirectory);
            File.Copy(FixtureTargetTranspilerAssembly, Path.Combine(targetDirectory, "FixtureTargetTranspiler.dll"));
            string outputDirectory = Path.Combine(workspace, "out");
            string reportJson = Path.Combine(workspace, "report.json");
            string fullPlanJson = Path.Combine(workspace, "full-plan.json");

            int exit = Program.Main(
            [
                "apply",
                "--mod", FixtureModTranspilerAssembly,
                "--target-dir", targetDirectory,
                "--output-dir", outputDirectory,
                "--report", reportJson,
                "--full-plan-out", fullPlanJson,
                "--transpilers",
                "--probe-dir", workspace,
            ]);
            Assert.That(exit, Is.EqualTo(0));

            var report = PatcherJson.Deserialize<PatchApplicationReport>(File.ReadAllText(reportJson));
            Assert.That(report, Is.Not.Null);
            Assert.That(report!.Errors, Is.Empty);
            Assert.That(report.TranspilersEnabled, Is.True);
            Assert.That(report.TranspilerAppliedCount, Is.GreaterThan(0));
            Assert.That(report.TranspilerUnsupportedCount, Is.GreaterThan(0));
            Assert.That(report.Applied.Any(e => e.Patch.SourceType == "FixtureModTranspiler.LinearReplacePatch"), Is.True);
            Assert.That(report.Unsupported.Any(e => e.Patch.SourceType == "FixtureModTranspiler.ThrowingTranspilerPatch"), Is.True);

            var plan = HarmonyPlanJson.DeserializePlan(File.ReadAllText(fullPlanJson));
            Assert.That(plan, Is.Not.Null);
            var transpilerEntries = plan!.Entries.Where(e => e.Kind == HarmonyPlanPatchKind.Transpiler).ToList();
            Assert.That(transpilerEntries.Any(e => e.Status == HarmonyPlanPatchStatus.Applied), Is.True);
            Assert.That(transpilerEntries.Any(e => e.Status == HarmonyPlanPatchStatus.Unsupported), Is.True);
            var linearPlan = plan.Entries.Single(e => e.PatchMethod == "FixtureModTranspiler.LinearReplacePatch:Transpiler");
            Assert.That(linearPlan.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
            Assert.That(linearPlan.Target, Is.EqualTo("FixtureTargetTranspiler.TranspilerTargets::Scale(System.Int32)"));
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
    }

    [Test]
    public void Cli_Apply_WithMissingTranspilerHost_ReportsTranspilersUnsupportedAndStillSucceeds()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        try
        {
            string targetDirectory = Path.Combine(workspace, "target");
            Directory.CreateDirectory(targetDirectory);
            File.Copy(FixtureTargetTranspilerAssembly, Path.Combine(targetDirectory, "FixtureTargetTranspiler.dll"));
            string outputDirectory = Path.Combine(workspace, "out");
            string reportJson = Path.Combine(workspace, "report.json");
            string missingHost = Path.Combine(workspace, "no-such-host", "StardewMAPI.Nx.TranspilerHost.dll");

            int exit = Program.Main(
            [
                "apply",
                "--mod", FixtureModTranspilerAssembly,
                "--target-dir", targetDirectory,
                "--output-dir", outputDirectory,
                "--report", reportJson,
                "--transpilers",
                "--transpiler-host", missingHost,
            ]);
            Assert.That(exit, Is.EqualTo(0));

            var report = PatcherJson.Deserialize<PatchApplicationReport>(File.ReadAllText(reportJson));
            Assert.That(report, Is.Not.Null);
            var transpilers = report!.Unsupported.Where(e => e.Patch.PatchKind == PatchKind.Transpiler).ToList();
            Assert.That(transpilers, Has.Count.EqualTo(16));
            // BadParameterTranspilerPatch is rejected by signature validation before the host is invoked.
            var hostFailures = transpilers.Where(e => e.Patch.SourceType != "FixtureModTranspiler.BadParameterTranspilerPatch").ToList();
            Assert.That(hostFailures, Has.Count.EqualTo(15));
            Assert.That(hostFailures.All(e => e.Reason.Contains("transpiler host", StringComparison.OrdinalIgnoreCase) && e.Reason.Contains("was not found", StringComparison.OrdinalIgnoreCase)), Is.True);
            Assert.That(transpilers.Single(e => e.Patch.SourceType == "FixtureModTranspiler.BadParameterTranspilerPatch").Reason, Does.Contain("HarmonyLib.Harmony"));
            Assert.That(report.Applied.Select(e => e.Patch.SourceType), Is.EquivalentTo(new[]
            {
                "FixtureModTranspiler.ScalePostfixPatch",
                "FixtureModTranspiler.ThrowMePrefixPatch",
            }));
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
    }

    [Test]
    public void Cli_Apply_TranspilerOptionValidation()
    {
        Assert.That(Program.Main(["apply", "--mod", "a.dll", "--target-dir", "t", "--output-dir", "o", "--transpiler-timeout", "0"]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply", "--mod", "a.dll", "--target-dir", "t", "--output-dir", "o", "--transpiler-timeout", "abc"]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply", "--mod", "a.dll", "--target-dir", "t", "--output-dir", "o", "--transpiler-timeout"]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply", "--mod", "a.dll", "--target-dir", "t", "--output-dir", "o", "--transpiler-host"]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply", "--mod", "a.dll", "--target-dir", "t", "--output-dir", "o", "--transpiler-host="]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply", "--mod", "a.dll", "--target-dir", "t", "--output-dir", "o", "--probe-dir"]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply", "--mod", "a.dll", "--target-dir", "t", "--output-dir", "o", "--probe-dir="]), Is.EqualTo(2));
    }

    private static MethodDefinition GetMethod(ModuleDefinition module, string methodName, int parameterCount)
    {
        var type = module.GetType("FixtureTargetTranspiler.TranspilerTargets")!;
        var matches = type.Methods.Where(m => m.Name == methodName && m.Parameters.Count == parameterCount).ToList();
        Assert.That(matches, Has.Count.EqualTo(1), $"Expected exactly one '{methodName}' with {parameterCount} parameter(s).");
        return matches[0];
    }

    private static int CountCalls(MethodDefinition method, string declaringTypeName, string methodName) =>
        method.Body.Instructions.Count(i =>
            i.OpCode.Code == Code.Call &&
            i.Operand is MethodReference mr &&
            mr.DeclaringType.FullName == declaringTypeName &&
            mr.Name == methodName);
}
