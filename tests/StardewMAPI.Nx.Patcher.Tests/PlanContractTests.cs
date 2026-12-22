using ContractTarget;
using NUnit.Framework;
using StardewMAPI.Nx.Patcher.Cli;
using StardewModdingAPI.Hosting;
using SmapiPlanEntry = StardewModdingAPI.Hosting.HarmonyPatchPlanEntry;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>
/// Plan-contract tests: apply-derived plan export (`apply --plan-out`), manifest UniqueID owners,
/// nested type naming (Cecil '/' vs reflection '+'), and runtime lookup through the real no-JIT
/// SMAPI <see cref="HarmonyPlanRegistry"/> (compiled into this test project from the submodule).
/// </summary>
[TestFixture]
public sealed class PlanContractTests
{
    private const string ModUniqueId = "Author.PlanContract";
    private const string PlainModUniqueId = "Author.PlainMod";
    private const string NestedTarget = "ContractTarget.Outer+Inner::NestedAdd(System.Int32,System.Int32)";
    private const string DeepTarget = "ContractTarget.Outer+Deep+Deeper::DeepValue(System.Int32)";
    private const string OuterAddTarget = "ContractTarget.Outer::OuterAdd(System.Int32,System.Int32)";

    private sealed class ContractWorkspace : IDisposable
    {
        public ContractWorkspace()
        {
            Root = TestPaths.CreateTempWorkspace();
            ModsDir = Path.Combine(Root, "mods");
            TargetDir = Path.Combine(Root, "target");
            OutputDir = Path.Combine(Root, "out");
            Directory.CreateDirectory(TargetDir);

            string contractModDir = Path.Combine(ModsDir, "ContractMod");
            Directory.CreateDirectory(contractModDir);
            File.WriteAllText(
                Path.Combine(contractModDir, "manifest.json"),
                $$"""
                {
                  "Name": "Plan Contract Mod",
                  "Author": "Tests",
                  "Version": "1.0.0",
                  "Description": "Nested-type and owner contract fixture",
                  "UniqueID": "{{ModUniqueId}}",
                  "EntryDll": "PlanContractMod.dll"
                }
                """);
            ModAssembly = Path.Combine(contractModDir, "PlanContractMod.dll");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "PlanContractMod.dll"), ModAssembly, overwrite: true);
            DependencyAssembly = Path.Combine(contractModDir, "PlanContractTarget.dll");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "PlanContractTarget.dll"), DependencyAssembly, overwrite: true);

            string plainModDir = Path.Combine(ModsDir, "PlainMod");
            Directory.CreateDirectory(plainModDir);
            File.WriteAllText(
                Path.Combine(plainModDir, "manifest.json"),
                $$"""
                {
                  "Name": "Plain Mod",
                  "Author": "Tests",
                  "Version": "1.0.0",
                  "Description": "Mod without Harmony patches",
                  "UniqueID": "{{PlainModUniqueId}}",
                  "EntryDll": "FixtureTarget.dll"
                }
                """);
            PlainModAssembly = Path.Combine(plainModDir, "FixtureTarget.dll");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "FixtureTarget.dll"), PlainModAssembly, overwrite: true);

            File.Copy(Path.Combine(AppContext.BaseDirectory, "PlanContractTarget.dll"), Path.Combine(TargetDir, "PlanContractTarget.dll"), overwrite: true);

            ReportPath = Path.Combine(Root, "patch-application-report.json");
            PlanPath = Path.Combine(Root, "patch-plan.json");
            FullPlanPath = Path.Combine(Root, "patch-plan-full.json");
        }

        public string Root { get; }

        public string ModsDir { get; }

        public string TargetDir { get; }

        public string OutputDir { get; }

        public string ModAssembly { get; }

        public string DependencyAssembly { get; }

        public string PlainModAssembly { get; }

        public string ReportPath { get; }

        public string PlanPath { get; }

        public string FullPlanPath { get; }

        public string[] ModAssemblies => [ModAssembly, DependencyAssembly, PlainModAssembly];

        public int RunApply()
        {
            return Program.Main(
            [
                "apply",
                "--mod", .. ModAssemblies,
                "--target-dir", TargetDir,
                "--output-dir", OutputDir,
                "--report", ReportPath,
                "--mods-dir", ModsDir,
                "--plan-out", PlanPath,
                "--full-plan-out", FullPlanPath,
            ]);
        }

        public int RunPlan()
        {
            return Program.Main(
            [
                "plan", .. ModAssemblies,
                "--mods-dir", ModsDir,
                "--json", PlanPath,
                "--full-json", FullPlanPath,
            ]);
        }

        public void Dispose() => TestPaths.TryDeleteDirectory(Root);
    }

    private static string ReflectTarget(Type type, string method, params Type[] parameters) =>
        $"{type.FullName}::{method}({string.Join(",", parameters.Select(parameter => parameter.FullName))})";

    [Test]
    public void ApplyCli_ExportsAppliedPlanWithManifestOwnerAndReflectionNestedTypeNames()
    {
        using var workspace = new ContractWorkspace();

        Assert.That(workspace.RunApply(), Is.EqualTo(0));
        Assert.That(File.Exists(workspace.PlanPath), Is.True);
        Assert.That(File.Exists(workspace.FullPlanPath), Is.True);

        var entries = HarmonyPlanJson.DeserializeRegistry(File.ReadAllText(workspace.PlanPath));
        Assert.That(entries, Is.Not.Null);
        var planEntries = entries!;
        Assert.That(planEntries, Has.Count.EqualTo(9));
        Assert.That(planEntries.Count(e => e.Status == HarmonyPlanPatchStatus.Applied), Is.EqualTo(7));
        Assert.That(planEntries.Count(e => e.Status == HarmonyPlanPatchStatus.Skipped), Is.EqualTo(1));
        Assert.That(planEntries.Count(e => e.Status == HarmonyPlanPatchStatus.Unsupported), Is.EqualTo(1));

        // Every entry is owned by the manifest UniqueID, not the assembly simple name.
        Assert.That(planEntries.All(e => e.ModId == ModUniqueId && e.Owner == ModUniqueId), Is.True);
        Assert.That(planEntries.Any(e => e.ModId == "PlanContractMod" || e.Owner == "PlanContractMod"), Is.False);

        // No Cecil nested separators leak into any exported name field.
        Assert.That(planEntries.All(e => !e.Target.Contains('/') && !e.PatchMethod.Contains('/') && (e.TargetType is null || !e.TargetType.Contains('/'))), Is.True);
        Assert.That(planEntries.SelectMany(e => e.TargetParameters).All(p => !p.Contains('/')), Is.True);

        var nestedPrefix = planEntries.Single(e => e.PatchMethod == "PlanContractMod.NestedPrefixPatch:Prefix");
        Assert.That(nestedPrefix.Kind, Is.EqualTo(HarmonyPlanPatchKind.Prefix));
        Assert.That(nestedPrefix.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
        Assert.That(nestedPrefix.Target, Is.EqualTo(NestedTarget));
        Assert.That(nestedPrefix.TargetType, Is.EqualTo("ContractTarget.Outer+Inner"));
        Assert.That(nestedPrefix.TargetMethod, Is.EqualTo("NestedAdd"));
        // targetParameters carries [HarmonyPatch(..., argumentTypes)] metadata only (none on this attribute).
        Assert.That(nestedPrefix.TargetParameters, Is.Empty);
        Assert.That(nestedPrefix.TargetAssembly, Is.EqualTo("PlanContractTarget"));
        Assert.That(nestedPrefix.Discovery, Is.EqualTo("attribute"));

        var nestedPostfix = planEntries.Single(e => e.PatchMethod == "PlanContractMod.NestedPostfixPatch:Postfix");
        Assert.That(nestedPostfix.Kind, Is.EqualTo(HarmonyPlanPatchKind.Postfix));
        Assert.That(nestedPostfix.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
        Assert.That(nestedPostfix.Target, Is.EqualTo(NestedTarget));

        var nestedStringPrefix = planEntries.Single(e => e.PatchMethod == "PlanContractMod.NestedStringPrefixPatch:Prefix");
        Assert.That(nestedStringPrefix.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
        Assert.That(nestedStringPrefix.Target, Is.EqualTo(NestedTarget));

        var finalizer = planEntries.Single(e => e.PatchMethod == "PlanContractMod.OuterFinalizerPatch:Finalizer");
        Assert.That(finalizer.Kind, Is.EqualTo(HarmonyPlanPatchKind.Finalizer));
        Assert.That(finalizer.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
        Assert.That(finalizer.Target, Is.EqualTo(OuterAddTarget));

        var deepPrefix = planEntries.Single(e => e.PatchMethod == "PlanContractMod.DeepPrefixPatch:Prefix");
        Assert.That(deepPrefix.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
        Assert.That(deepPrefix.Target, Is.EqualTo(DeepTarget));
        Assert.That(deepPrefix.TargetType, Is.EqualTo("ContractTarget.Outer+Deep+Deeper"));

        var nestedPatchType = planEntries.Single(e => e.PatchMethod == "PlanContractMod.PatchContainer+NestedPrefixPatchInNestedType:Prefix");
        Assert.That(nestedPatchType.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
        Assert.That(nestedPatchType.Target, Is.EqualTo(OuterAddTarget));

        var takesInner = planEntries.Single(e => e.PatchMethod == "PlanContractMod.TakesInnerPrefixPatch:Prefix");
        Assert.That(takesInner.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
        Assert.That(takesInner.Target, Is.EqualTo("ContractTarget.Outer::TakesInner(ContractTarget.Outer+Inner)"));
        Assert.That(takesInner.TargetParameters, Is.EqualTo(new[] { "ContractTarget.Outer+Inner" }));
        Assert.That(takesInner.TargetParameters.All(p => !p.Contains('/')), Is.True);

        var transpiler = planEntries.Single(e => e.PatchMethod == "PlanContractMod.OuterTranspilerPatch:Transpiler");
        Assert.That(transpiler.Kind, Is.EqualTo(HarmonyPlanPatchKind.Transpiler));
        Assert.That(transpiler.Status, Is.EqualTo(HarmonyPlanPatchStatus.Unsupported));

        var missing = planEntries.Single(e => e.PatchMethod == "PlanContractMod.MissingTargetPrefixPatch:Prefix");
        Assert.That(missing.Status, Is.EqualTo(HarmonyPlanPatchStatus.Skipped));
        Assert.That(missing.Target, Is.EqualTo("ContractTarget.Outer::NoSuchMethod()"));
        Assert.That(missing.Reason, Does.Contain("NoSuchMethod"));

        // The full plan matches the registry array and keeps the (empty) dynamic-call list.
        var full = HarmonyPlanJson.DeserializePlan(File.ReadAllText(workspace.FullPlanPath));
        Assert.That(full, Is.Not.Null);
        Assert.That(full!.Entries.Select(e => e.PatchMethod), Is.EqualTo(planEntries.Select(e => e.PatchMethod)));
        Assert.That(full.DynamicCalls, Is.Empty);

        // Plan entries are emitted in a deterministic order (two apply runs produce identical JSON).
        string firstPlan = File.ReadAllText(workspace.PlanPath);
        Assert.That(workspace.RunApply(), Is.EqualTo(0));
        Assert.That(File.ReadAllText(workspace.PlanPath), Is.EqualTo(firstPlan));
    }

    [Test]
    public void PlanCli_ScanOnlyPlan_UsesManifestOwnerAndNestedNames_ButStaysSkipped()
    {
        using var workspace = new ContractWorkspace();

        Assert.That(workspace.RunPlan(), Is.EqualTo(0));
        var entries = HarmonyPlanJson.DeserializeRegistry(File.ReadAllText(workspace.PlanPath));
        Assert.That(entries, Is.Not.Null);
        var planEntries = entries!;
        Assert.That(planEntries, Has.Count.EqualTo(9));
        Assert.That(planEntries.Count(e => e.Status == HarmonyPlanPatchStatus.Applied), Is.EqualTo(0));
        Assert.That(planEntries.Count(e => e.Status == HarmonyPlanPatchStatus.Unsupported), Is.EqualTo(1));
        Assert.That(planEntries.Count(e => e.Status == HarmonyPlanPatchStatus.Skipped), Is.EqualTo(8));
        Assert.That(planEntries.All(e => e.ModId == ModUniqueId && e.Owner == ModUniqueId), Is.True);

        var nestedPrefix = planEntries.Single(e => e.PatchMethod == "PlanContractMod.NestedPrefixPatch:Prefix");
        // Scan-only plans do not resolve target overloads, so the nested type is canonical ('+') but the
        // parameter list is the (empty) attribute-supplied one.
        Assert.That(nestedPrefix.Target, Is.EqualTo("ContractTarget.Outer+Inner::NestedAdd()"));
        Assert.That(nestedPrefix.TargetType, Is.EqualTo("ContractTarget.Outer+Inner"));
        Assert.That(nestedPrefix.Status, Is.EqualTo(HarmonyPlanPatchStatus.Skipped));

        var nestedPatchType = planEntries.Single(e => e.PatchMethod == "PlanContractMod.PatchContainer+NestedPrefixPatchInNestedType:Prefix");
        Assert.That(nestedPatchType.Target, Is.EqualTo("ContractTarget.Outer::OuterAdd()"));
        Assert.That(nestedPatchType.Status, Is.EqualTo(HarmonyPlanPatchStatus.Skipped));

        var deepPrefix = planEntries.Single(e => e.PatchMethod == "PlanContractMod.DeepPrefixPatch:Prefix");
        Assert.That(deepPrefix.Target, Is.EqualTo("ContractTarget.Outer+Deep+Deeper::DeepValue()"));

        // Explicit attribute argumentTypes still canonicalize the nested parameter type in scan-only plans.
        var takesInner = planEntries.Single(e => e.PatchMethod == "PlanContractMod.TakesInnerPrefixPatch:Prefix");
        Assert.That(takesInner.Target, Is.EqualTo("ContractTarget.Outer::TakesInner(ContractTarget.Outer+Inner)"));
        Assert.That(takesInner.TargetParameters, Is.EqualTo(new[] { "ContractTarget.Outer+Inner" }));
    }

    [Test]
    public void ModOwnerResolver_MapsMultipleAssembliesPerMod_AndFallsBackForUnknownAssemblies()
    {
        using var workspace = new ContractWorkspace();
        var resolver = ModOwnerResolver.FromModsDirectory(workspace.ModsDir);

        Assert.That(resolver.Resolve("PlanContractMod"), Is.EqualTo(ModUniqueId));
        Assert.That(resolver.Resolve("PlanContractTarget"), Is.EqualTo(ModUniqueId));
        Assert.That(resolver.Resolve("FixtureTarget"), Is.EqualTo(PlainModUniqueId));
        Assert.That(resolver.Resolve("Unclaimed.Assembly"), Is.EqualTo("Unclaimed.Assembly"));
        Assert.That(resolver.TryGetOwner("PlanContractMod", out var owner), Is.True);
        Assert.That(owner, Is.EqualTo(ModUniqueId));
        Assert.That(resolver.TryGetOwner("Unclaimed.Assembly", out _), Is.False);
        Assert.That(resolver.OwnersByAssembly.Keys, Is.Ordered.Ascending);
    }

    [Test]
    public void ModOwnerResolver_AmbiguousAssemblyNameIsLeftUnmapped()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        try
        {
            foreach (string mod in new[] { "ModA", "ModB" })
            {
                string directory = Path.Combine(workspace, mod);
                Directory.CreateDirectory(directory);
                File.WriteAllText(
                    Path.Combine(directory, "manifest.json"),
                    $$"""{ "Name": "{{mod}}", "Author": "Tests", "Version": "1.0.0", "Description": "x", "UniqueID": "Author.{{mod}}", "EntryDll": "FixtureTarget.dll" }""");
                File.Copy(Path.Combine(AppContext.BaseDirectory, "FixtureTarget.dll"), Path.Combine(directory, "FixtureTarget.dll"));
            }

            var resolver = ModOwnerResolver.FromModsDirectory(workspace);
            Assert.That(resolver.OwnersByAssembly, Is.Empty);
            Assert.That(resolver.Resolve("FixtureTarget"), Is.EqualTo("FixtureTarget"));
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
    }

    [Test]
    public void ModOwnerResolver_IgnoresBundledFrameworkAssemblies()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        try
        {
            string modDir = Path.Combine(workspace, "BundledMod");
            Directory.CreateDirectory(modDir);
            File.WriteAllText(
                Path.Combine(modDir, "manifest.json"),
                """{ "Name": "Bundled", "Author": "Tests", "Version": "1.0.0", "Description": "x", "UniqueID": "Author.Bundled", "EntryDll": "FixtureTarget.dll" }""");
            string fixture = Path.Combine(AppContext.BaseDirectory, "FixtureTarget.dll");
            File.Copy(fixture, Path.Combine(modDir, "FixtureTarget.dll"));
            foreach (string frameworkDll in new[] { "0Harmony.dll", "StardewModdingAPI.dll", "Newtonsoft.Json.dll", "SkiaSharp.dll" })
            {
                // Only the file name matters for the skip; the content is any readable assembly.
                File.Copy(fixture, Path.Combine(modDir, frameworkDll));
            }

            var resolver = ModOwnerResolver.FromModsDirectory(workspace);

            Assert.That(resolver.Resolve("FixtureTarget"), Is.EqualTo("Author.Bundled"));
            Assert.That(resolver.OwnersByAssembly.ContainsKey("0Harmony"), Is.False);
            Assert.That(resolver.OwnersByAssembly.ContainsKey("StardewModdingAPI"), Is.False);
            Assert.That(resolver.OwnersByAssembly.ContainsKey("Newtonsoft.Json"), Is.False);
            Assert.That(resolver.OwnersByAssembly.ContainsKey("SkiaSharp"), Is.False);
            Assert.That(resolver.Resolve("0Harmony"), Is.EqualTo("0Harmony"));
            Assert.That(resolver.Resolve("StardewModdingAPI"), Is.EqualTo("StardewModdingAPI"));
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
    }

    [Test]
    public void RuntimeLookup_RealHarmonyPlanRegistry_ReportsAppliedPatches()
    {
        using var workspace = new ContractWorkspace();
        Assert.That(workspace.RunApply(), Is.EqualTo(0));

        var diagnostics = new List<string>();
        HarmonyPlanRegistry.Reset();
        try
        {
            HarmonyPlanRegistry.SetDiagnosticSink(diagnostics.Add);
            HarmonyPlanRegistry.LoadFromJson(File.ReadAllText(workspace.PlanPath));

            Assert.That(diagnostics, Is.Empty);
            Assert.That(HarmonyPlanRegistry.CountApplied, Is.EqualTo(7));
            Assert.That(HarmonyPlanRegistry.CountSkipped, Is.EqualTo(1));
            Assert.That(HarmonyPlanRegistry.CountUnsupported, Is.EqualTo(1));
            Assert.That(HarmonyPlanRegistry.GetSummary(), Is.EqualTo("Pre-applied 7 Harmony patches from 1 mod; 1 skipped; 1 unsupported."));

            // Targets are formatted exactly like the 0Harmony facade: reflection FullName ('+' for nested types).
            string nestedTarget = ReflectTarget(typeof(Outer.Inner), nameof(Outer.Inner.NestedAdd), typeof(int), typeof(int));
            string deepTarget = ReflectTarget(typeof(Outer.Deep.Deeper), nameof(Outer.Deep.Deeper.DeepValue), typeof(int));
            string outerAddTarget = ReflectTarget(typeof(Outer), nameof(Outer.OuterAdd), typeof(int), typeof(int));
            string takesInnerTarget = ReflectTarget(typeof(Outer), nameof(Outer.TakesInner), typeof(Outer.Inner));
            Assert.That(nestedTarget, Is.EqualTo(NestedTarget));
            Assert.That(deepTarget, Is.EqualTo(DeepTarget));
            Assert.That(outerAddTarget, Is.EqualTo(OuterAddTarget));
            Assert.That(takesInnerTarget, Is.EqualTo("ContractTarget.Outer::TakesInner(ContractTarget.Outer+Inner)"));

            // Owner is the manifest UniqueID (a mod's Harmony instance id), not the assembly simple name.
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch("PlanContractMod", nestedTarget, HarmonyPatchKind.Prefix, "PlanContractMod.NestedPrefixPatch:Prefix"),
                Is.EqualTo(HarmonyRuntimePatchResult.NotPlanned));

            // Applied: top-level, nested and doubly nested targets; prefix, postfix and finalizer kinds.
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, nestedTarget, HarmonyPatchKind.Prefix, "PlanContractMod.NestedPrefixPatch:Prefix"),
                Is.EqualTo(HarmonyRuntimePatchResult.AlreadyApplied));
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, nestedTarget, HarmonyPatchKind.Prefix, "PlanContractMod.NestedStringPrefixPatch:Prefix"),
                Is.EqualTo(HarmonyRuntimePatchResult.AlreadyApplied));
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, nestedTarget, HarmonyPatchKind.Prefix),
                Is.EqualTo(HarmonyRuntimePatchResult.AlreadyApplied));
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, nestedTarget, HarmonyPatchKind.Postfix, "PlanContractMod.NestedPostfixPatch:Postfix"),
                Is.EqualTo(HarmonyRuntimePatchResult.AlreadyApplied));
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, nestedTarget, HarmonyPatchKind.Postfix),
                Is.EqualTo(HarmonyRuntimePatchResult.AlreadyApplied));
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, deepTarget, HarmonyPatchKind.Prefix, "PlanContractMod.DeepPrefixPatch:Prefix"),
                Is.EqualTo(HarmonyRuntimePatchResult.AlreadyApplied));
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, outerAddTarget, HarmonyPatchKind.Finalizer, "PlanContractMod.OuterFinalizerPatch:Finalizer"),
                Is.EqualTo(HarmonyRuntimePatchResult.AlreadyApplied));
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, outerAddTarget, HarmonyPatchKind.Prefix, "PlanContractMod.PatchContainer+NestedPrefixPatchInNestedType:Prefix"),
                Is.EqualTo(HarmonyRuntimePatchResult.AlreadyApplied));
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, outerAddTarget, HarmonyPatchKind.Prefix),
                Is.EqualTo(HarmonyRuntimePatchResult.AlreadyApplied));
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, takesInnerTarget, HarmonyPatchKind.Prefix, "PlanContractMod.TakesInnerPrefixPatch:Prefix"),
                Is.EqualTo(HarmonyRuntimePatchResult.AlreadyApplied));

            // Planned-but-not-applied outcomes keep their own status.
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, "ContractTarget.Outer::NoSuchMethod()", HarmonyPatchKind.Prefix, "PlanContractMod.MissingTargetPrefixPatch:Prefix"),
                Is.EqualTo(HarmonyRuntimePatchResult.Skipped));
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, outerAddTarget, HarmonyPatchKind.Transpiler, "PlanContractMod.OuterTranspilerPatch:Transpiler"),
                Is.EqualTo(HarmonyRuntimePatchResult.Unsupported));

            // Non-patch mod / unknown target: NotPlanned.
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(PlainModUniqueId, outerAddTarget, HarmonyPatchKind.Prefix),
                Is.EqualTo(HarmonyRuntimePatchResult.NotPlanned));
            Assert.That(HarmonyPlanRegistry.Entries.Any(entry => entry.ModId == PlainModUniqueId || entry.Owner == PlainModUniqueId), Is.False);
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, "ContractTarget.Outer::Missing(System.Int32)", HarmonyPatchKind.Prefix),
                Is.EqualTo(HarmonyRuntimePatchResult.NotPlanned));

            // Entry lookup by exact patch method returns the matching applied entry (prefix+postfix on one target).
            Assert.That(
                HarmonyPlanRegistry.TryGetEntry(ModUniqueId, nestedTarget, HarmonyPatchKind.Prefix, out SmapiPlanEntry? prefixEntry, "PlanContractMod.NestedStringPrefixPatch:Prefix"),
                Is.True);
            Assert.That(prefixEntry!.PatchMethod, Is.EqualTo("PlanContractMod.NestedStringPrefixPatch:Prefix"));
            Assert.That(prefixEntry.Status, Is.EqualTo(HarmonyPatchStatus.Applied));
            Assert.That(prefixEntry.EffectiveOwner, Is.EqualTo(ModUniqueId));
            Assert.That(
                HarmonyPlanRegistry.TryGetEntry(ModUniqueId, nestedTarget, HarmonyPatchKind.Postfix, out SmapiPlanEntry? postfixEntry, "PlanContractMod.NestedPostfixPatch:Postfix"),
                Is.True);
            Assert.That(postfixEntry!.Kind, Is.EqualTo(HarmonyPatchKind.Postfix));
            Assert.That(postfixEntry.Status, Is.EqualTo(HarmonyPatchStatus.Applied));
        }
        finally
        {
            HarmonyPlanRegistry.Reset();
        }
    }

    [Test]
    public void RuntimeLookup_ScanOnlyPlan_ReportsSkippedNotApplied()
    {
        using var workspace = new ContractWorkspace();
        Assert.That(workspace.RunPlan(), Is.EqualTo(0));

        HarmonyPlanRegistry.Reset();
        try
        {
            HarmonyPlanRegistry.LoadFromJson(File.ReadAllText(workspace.PlanPath));

            Assert.That(HarmonyPlanRegistry.CountApplied, Is.EqualTo(0));
            // Scan-only plans cannot resolve target overloads, so their target strings carry the attribute's
            // parameter list (empty here): a runtime lookup with that scan-shaped target reports Skipped.
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, "ContractTarget.Outer+Inner::NestedAdd()", HarmonyPatchKind.Prefix, "PlanContractMod.NestedPrefixPatch:Prefix"),
                Is.EqualTo(HarmonyRuntimePatchResult.Skipped));
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, "ContractTarget.Outer+Deep+Deeper::DeepValue()", HarmonyPatchKind.Prefix, "PlanContractMod.DeepPrefixPatch:Prefix"),
                Is.EqualTo(HarmonyRuntimePatchResult.Skipped));
            // The resolved reflection target (with parameter types) does not match a scan-only plan at all.
            Assert.That(
                HarmonyPlanRegistry.CheckRuntimePatch(ModUniqueId, NestedTarget, HarmonyPatchKind.Prefix, "PlanContractMod.NestedPrefixPatch:Prefix"),
                Is.EqualTo(HarmonyRuntimePatchResult.NotPlanned));
        }
        finally
        {
            HarmonyPlanRegistry.Reset();
        }
    }

    [Test]
    public void ApplyCli_WithoutModsDir_FallsBackToAssemblySimpleNameOwners()
    {
        using var workspace = new ContractWorkspace();
        string planPath = Path.Combine(workspace.Root, "fallback-plan.json");

        int exit = Program.Main(
        [
            "apply",
            "--mod", workspace.ModAssembly,
            "--target-dir", workspace.TargetDir,
            "--output-dir", workspace.OutputDir,
            "--report", workspace.ReportPath,
            "--plan-out", planPath,
        ]);
        Assert.That(exit, Is.EqualTo(0));

        var entries = HarmonyPlanJson.DeserializeRegistry(File.ReadAllText(planPath));
        Assert.That(entries, Is.Not.Null);
        var planEntries = entries!;
        Assert.That(planEntries.All(e => e.ModId == "PlanContractMod" && e.Owner == "PlanContractMod"), Is.True);
        Assert.That(planEntries.Count(e => e.Status == HarmonyPlanPatchStatus.Applied), Is.EqualTo(7));
    }

    [Test]
    public void ApplyCli_MissingModsDir_ReturnsErrorExitCode()
    {
        using var workspace = new ContractWorkspace();
        int exit = Program.Main(
        [
            "apply",
            "--mod", workspace.ModAssembly,
            "--target-dir", workspace.TargetDir,
            "--output-dir", workspace.OutputDir,
            "--mods-dir", Path.Combine(workspace.Root, "missing-mods"),
            "--plan-out", Path.Combine(workspace.Root, "plan.json"),
        ]);
        Assert.That(exit, Is.EqualTo(1));

        Assert.That(
            Program.Main(["plan", workspace.ModAssembly, "--mods-dir", Path.Combine(workspace.Root, "missing-mods")]),
            Is.EqualTo(1));
    }

    [Test]
    public void ApplyCli_InvalidOptionCombinations_ReturnUsageExitCode()
    {
        Assert.That(Program.Main(["plan", "a.dll", "--mods-dir"]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply", "--mod", "a.dll", "--target-dir", "t", "--output-dir", "o", "--plan-out"]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply", "--mod", "a.dll", "--target-dir", "t", "--output-dir", "o", "--full-plan-out"]), Is.EqualTo(2));
        Assert.That(Program.Main(["apply", "--mod", "a.dll", "--target-dir", "t", "--output-dir", "o", "--mods-dir"]), Is.EqualTo(2));
    }
}
