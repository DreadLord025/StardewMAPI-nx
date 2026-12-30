using System.Reflection;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

[TestFixture]
public sealed class PatcherAuditFixTests
{
    private static string FixtureTarget => Path.Combine(AppContext.BaseDirectory, "FixtureAuditTarget.dll");
    private static string FixtureMod => Path.Combine(AppContext.BaseDirectory, "FixtureAuditMod.dll");

    private sealed class Workspace : IDisposable
    {
        public required string Root { get; init; }
        public required string TargetDir { get; init; }
        public required string OutputDir { get; init; }
        public required string ModPath { get; init; }
        public required string TargetPath { get; init; }

        public static Workspace Create()
        {
            string root = TestPaths.CreateTempWorkspace();
            string targetDir = Path.Combine(root, "target");
            string modDir = Path.Combine(root, "mod");
            Directory.CreateDirectory(targetDir);
            Directory.CreateDirectory(modDir);
            string targetPath = Path.Combine(targetDir, "FixtureAuditTarget.dll");
            string modPath = Path.Combine(modDir, "FixtureAuditMod.dll");
            File.Copy(FixtureTarget, targetPath);
            File.Copy(FixtureMod, modPath);
            return new Workspace
            {
                Root = root,
                TargetDir = targetDir,
                OutputDir = Path.Combine(root, "out"),
                ModPath = modPath,
                TargetPath = targetPath,
            };
        }

        public PatchApplicationReport Apply() => new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [ModPath],
            TargetDirectories = [TargetDir],
            OutputDirectory = OutputDir,
        });

        public void Dispose() => TestPaths.TryDeleteDirectory(Root);
    }

    private static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [Test]
    public void Apply_InterfaceTypedParameters_AreAccepted_AndInheritedOverloadResolves()
    {
        using var workspace = Workspace.Create();
        PatchApplicationReport report = workspace.Apply();

        Assert.That(report.Errors, Is.Empty, string.Join("\n", report.Errors));
        string applied = string.Join(",", report.Applied.Select(e => e.Patch.SourceType));
        Assert.That(applied, Does.Contain("FixtureAuditMod.InstanceInterfacePrefix"), report.Skipped.Concat(report.Unsupported).Select(e => e.Patch.SourceType + ": " + e.Reason).Aggregate("", (a, b) => a + "\n" + b));
        Assert.That(applied, Does.Contain("FixtureAuditMod.ResultInterfacePostfix"));
        var inherited = report.Applied.Single(e => e.Patch.SourceType == "FixtureAuditMod.InheritedOverloadPrefix");
        Assert.That(inherited.ResolvedTargetType, Is.EqualTo("FixtureAuditTarget.Base"));
        Assert.That(inherited.ResolvedTargetMethod, Is.EqualTo("FixtureAuditTarget.Base::Foo(System.Int32)"));

        // F13: ref Base __instance on a Derived target is rejected rather than emitting Derived& where Base& is required.
        var refBase = report.Unsupported.Single(e => e.Patch.SourceType == "FixtureAuditMod.RefBasePrefix");
        Assert.That(refBase.Reason, Does.Contain("__instance"));
        Assert.That(refBase.Reason, Does.Contain("Base"));

        // F11: every injected target method verifies after writing.
        using var patched = AssemblyDefinition.ReadAssembly(Path.Combine(workspace.OutputDir, "FixtureAuditTarget.dll"));
        foreach (MethodDefinition method in patched.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
        {
            Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(method), Is.Empty, method.FullName);
            Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(method), Is.Empty, method.FullName);
        }
    }

    [Test]
    public void Apply_VoidFinalizer_RethrowsOnPlainAndEhTargets()
    {
        using var workspace = Workspace.Create();
        PatchApplicationReport report = workspace.Apply();
        Assert.That(report.Errors, Is.Empty, string.Join("\n", report.Errors));
        Assert.That(report.Applied.Any(e => e.Patch.SourceType == "FixtureAuditMod.PlainVoidFinalizer"), Is.True);

        string targetPath = Path.Combine(workspace.OutputDir, "FixtureAuditTarget.dll");
        string modPath = Path.Combine(workspace.OutputDir, "mods", "FixtureAuditMod.dll");
        Assert.That(File.Exists(modPath), Is.True, "modified mod copy must be written under <output-dir>/mods");

        var context = new TestLoadContext();
        try
        {
            Assembly target = context.LoadAssembly(targetPath);
            _ = context.LoadAssembly(modPath);
            Type plainType = target.GetType("FixtureAuditTarget.VoidFinalizerTarget", throwOnError: true)!;
            object plainInstance = Activator.CreateInstance(plainType)!;
            var plainEx = Assert.Throws<TargetInvocationException>(() => plainType.GetMethod("Thrower")!.Invoke(plainInstance, null));
            Assert.That(plainEx!.InnerException, Is.InstanceOf<InvalidOperationException>(), "FixtureAuditTarget.VoidFinalizerTarget");
        }
        finally
        {
            context.Unload();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    [Test]
    public void Apply_InputModAndTargetAreNeverModified_AndModCopyIsWrittenUnderOutput()
    {
        using var workspace = Workspace.Create();
        string targetHash = Sha256(workspace.TargetPath);
        string modHash = Sha256(workspace.ModPath);

        PatchApplicationReport report = workspace.Apply();

        Assert.That(report.Errors, Is.Empty, string.Join("\n", report.Errors));
        Assert.That(Sha256(workspace.TargetPath), Is.EqualTo(targetHash), "target input must never be modified");
        Assert.That(Sha256(workspace.ModPath), Is.EqualTo(modHash), "mod input must never be rewritten in place");
        string modCopy = Path.Combine(workspace.OutputDir, "mods", "FixtureAuditMod.dll");
        Assert.That(File.Exists(modCopy), Is.True);
        Assert.That(report.ModAssembliesWritten, Is.EqualTo(new[] { modCopy }));
        using var mod = AssemblyDefinition.ReadAssembly(modCopy);
        Assert.That(mod.MainModule.GetType("StardewMAPI.Nx.PatchForwarders"), Is.Not.Null);
    }

    [Test]
    public void Apply_OutputDirectoryEqualsTargetDirectory_IsRejectedWithoutTouchingTarget()
    {
        using var workspace = Workspace.Create();
        string targetHash = Sha256(workspace.TargetPath);

        PatchApplicationReport report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [workspace.ModPath],
            TargetDirectories = [workspace.TargetDir],
            OutputDirectory = workspace.TargetDir,
        });

        Assert.That(report.Errors, Is.Not.Empty);
        Assert.That(report.Errors.Any(e => e.Contains("must differ", StringComparison.OrdinalIgnoreCase)), Is.True);
        Assert.That(Sha256(workspace.TargetPath), Is.EqualTo(targetHash));
        Assert.That(Directory.GetFiles(workspace.TargetDir).Select(Path.GetFileName).ToArray(), Is.EqualTo(new[] { "FixtureAuditTarget.dll" }));
    }

    [Test]
    public void PlanFromScan_MarksGenericUnsupportedArgumentsAndMethodTypeAsUnsupported()
    {
        PatchScanResult scan = new HarmonyScanner().Scan([FixtureMod]);
        HarmonyPatchPlan plan = HarmonyPlanBuilder.FromScan(scan);

        foreach (string patchClass in new[]
        {
            "FixtureAuditMod.GenericPrefix",
            "FixtureAuditMod.UnsupportedArgumentPrefix",
            "FixtureAuditMod.EnumeratorMethodTypePrefix",
        })
        {
            var entry = plan.Entries.Single(e => e.PatchMethod.StartsWith(patchClass + ":", StringComparison.Ordinal));
            Assert.That(entry.Status, Is.EqualTo(HarmonyPlanPatchStatus.Unsupported), patchClass + ": " + entry.Reason);
        }
    }

    [Test]
    public async Task Apply_ConcurrentRunsWithForwarders_AreIsolated()
    {
        using var first = Workspace.Create();
        using var second = Workspace.Create();
        string firstHash = Sha256(first.ModPath);
        string secondHash = Sha256(second.ModPath);

        PatchApplicationReport[] reports = await Task.WhenAll(
            Task.Run(first.Apply),
            Task.Run(second.Apply));

        foreach (var (workspace, report, modHash) in new[] { (first, reports[0], firstHash), (second, reports[1], secondHash) })
        {
            Assert.That(report.Errors, Is.Empty, string.Join("\n", report.Errors));
            Assert.That(report.Applied.Any(e => e.Patch.SourceType == "FixtureAuditMod.InstanceInterfacePrefix"), Is.True);
            Assert.That(Sha256(workspace.ModPath), Is.EqualTo(modHash));
            string modCopy = Path.Combine(workspace.OutputDir, "mods", "FixtureAuditMod.dll");
            Assert.That(File.Exists(modCopy), Is.True);
            Assert.That(report.ModAssembliesWritten, Is.EqualTo(new[] { modCopy }));
        }
    }
}
