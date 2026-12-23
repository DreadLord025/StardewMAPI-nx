using System.Text.Json;
using System.Text.Json.Serialization;
using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

[TestFixture]
public sealed class HarmonyPlanTests
{
    private enum ContractPatchKind
    {
        Prefix,
        Postfix,
        Transpiler,
        Finalizer,
    }

    private enum ContractPatchStatus
    {
        Applied,
        Skipped,
        Unsupported,
    }

    /// <summary>Independent mirror of the SMAPI no-JIT HarmonyPatchPlanEntry contract (field names only, no SMAPI reference).</summary>
    private sealed record ContractPlanEntry
    {
        public string ModId { get; init; } = "";

        public string Owner { get; init; } = "";

        public string Target { get; init; } = "";

        public string? TargetAssembly { get; init; }

        public ContractPatchKind Kind { get; init; }

        public string PatchMethod { get; init; } = "";

        public int Priority { get; init; } = 400;

        public string[] Before { get; init; } = [];

        public string[] After { get; init; } = [];

        public string? Category { get; init; }

        public string Discovery { get; init; } = "";

        public ContractPatchStatus Status { get; init; } = ContractPatchStatus.Applied;

        public string? Reason { get; init; }
    }

    private static readonly JsonSerializerOptions ContractOptions = CreateContractOptions();

    private static JsonSerializerOptions CreateContractOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    private static PatchApplicationReport ApplyFixture(out string workspace)
    {
        workspace = TestPaths.CreateTempWorkspace();
        string targetDirectory = Path.Combine(workspace, "target");
        Directory.CreateDirectory(targetDirectory);
        File.Copy(TestPaths.FixtureTargetAssembly, Path.Combine(targetDirectory, "FixtureTarget.dll"));
        return new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [TestPaths.FixtureModAssembly],
            TargetDirectories = [targetDirectory],
            OutputDirectory = Path.Combine(workspace, "out"),
        });
    }

    [Test]
    public void PlanFromReport_MapsStatusesResolvedTargetsAndDynamicCalls()
    {
        string workspace = "";
        try
        {
            var report = ApplyFixture(out workspace);
            var plan = HarmonyPlanBuilder.FromReport(report);

            Assert.That(plan.Entries, Has.Count.EqualTo(46));
            Assert.That(plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Applied), Is.EqualTo(37));
            Assert.That(plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Skipped), Is.EqualTo(3));
            Assert.That(plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Unsupported), Is.EqualTo(6));
            Assert.That(plan.DynamicCalls, Has.Count.EqualTo(3));

            var add = plan.Entries.Single(e => e.PatchMethod == "FixtureMod.AddPrefixPatch:Prefix");
            Assert.That(add.ModId, Is.EqualTo("FixtureMod"));
            Assert.That(add.Owner, Is.EqualTo("FixtureMod"));
            Assert.That(add.Target, Is.EqualTo("FixtureTarget.Calculator::Add(System.Int32,System.Int32)"));
            Assert.That(add.TargetAssembly, Is.EqualTo("FixtureTarget"));
            Assert.That(add.Kind, Is.EqualTo(HarmonyPlanPatchKind.Prefix));
            Assert.That(add.Priority, Is.EqualTo(400));
            Assert.That(add.Category, Is.EqualTo("fixture-category"));
            Assert.That(add.Discovery, Is.EqualTo("attribute"));
            Assert.That(add.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
            Assert.That(add.Reason, Is.Null);
            Assert.That(add.TargetType, Is.EqualTo("FixtureTarget.Calculator"));
            Assert.That(add.TargetMethod, Is.EqualTo("Add"));
            Assert.That(add.Arguments, Is.EqualTo(new[] { "__instance", "a", "b", "__result" }));
            Assert.That(add.Before, Is.Empty);
            Assert.That(add.After, Is.Empty);

            var finalizer = plan.Entries.Single(e => e.PatchMethod == "FixtureMod.FinalizerReplacePatch:Finalizer");
            Assert.That(finalizer.Kind, Is.EqualTo(HarmonyPlanPatchKind.Finalizer));
            Assert.That(finalizer.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
            Assert.That(finalizer.Target, Is.EqualTo("FixtureTarget.Probe::FinalizerReplace(System.Int32)"));

            var skipped = plan.Entries.Single(e => e.PatchMethod == "FixtureMod.MissingMethodPrefixPatch:Prefix");
            Assert.That(skipped.Status, Is.EqualTo(HarmonyPlanPatchStatus.Skipped));
            Assert.That(skipped.Reason, Does.Contain("NoSuchMethod"));

            var unsupported = plan.Entries.Single(e => e.PatchMethod == "FixtureMod.StateConflictingPatch:Postfix");
            Assert.That(unsupported.Status, Is.EqualTo(HarmonyPlanPatchStatus.Unsupported));
            Assert.That(unsupported.Reason, Does.Contain("__state"));

            var transpiler = plan.Entries.Single(e => e.PatchMethod == "FixtureMod.SubtractTranspilerPatch:Transpiler");
            Assert.That(transpiler.Kind, Is.EqualTo(HarmonyPlanPatchKind.Transpiler));
            Assert.That(transpiler.Status, Is.EqualTo(HarmonyPlanPatchStatus.Unsupported));

            var dynamicPatch = plan.DynamicCalls.Single(c => c.Api == "Patch");
            Assert.That(dynamicPatch.ModId, Is.EqualTo("FixtureMod"));
            Assert.That(dynamicPatch.SourceType, Is.EqualTo("FixtureMod.DynamicPatchCalls"));
            Assert.That(dynamicPatch.SourceMethod, Is.EqualTo("ApplyDynamic"));
            Assert.That(dynamicPatch.TargetHint, Is.EqualTo("Untouched"));
            Assert.That(dynamicPatch.Status, Is.EqualTo(HarmonyPlanPatchStatus.Unsupported));
            Assert.That(dynamicPatch.Reason, Is.Not.Empty);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
    }

    [Test]
    public void PlanFromScan_ClassifiesKnownUnsupportedAndMarksOthersSkipped()
    {
        var scan = new HarmonyScanner().Scan([TestPaths.FixtureModAssembly]);
        var plan = HarmonyPlanBuilder.FromScan(scan);

        Assert.That(plan.Entries, Has.Count.EqualTo(46));
        Assert.That(plan.DynamicCalls, Has.Count.EqualTo(3));
        Assert.That(plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Applied), Is.EqualTo(0));
        Assert.That(plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Unsupported), Is.EqualTo(3));
        Assert.That(plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Skipped), Is.EqualTo(43));

        Assert.That(
            plan.Entries.Single(e => e.PatchMethod == "FixtureMod.SubtractTranspilerPatch:Transpiler").Status,
            Is.EqualTo(HarmonyPlanPatchStatus.Unsupported));
        Assert.That(
            plan.Entries.Single(e => e.PatchMethod == "FixtureMod.NegateInstancePrefixPatch:Prefix").Status,
            Is.EqualTo(HarmonyPlanPatchStatus.Unsupported));
        Assert.That(
            plan.Entries.Single(e => e.PatchMethod == "FixtureMod.InvalidFinalizerReturn:Finalizer").Status,
            Is.EqualTo(HarmonyPlanPatchStatus.Unsupported));

        var getter = plan.Entries.Single(e => e.PatchMethod == "FixtureMod.TotalGetterPostfixPatch:Postfix");
        Assert.That(getter.Target, Is.EqualTo("FixtureTarget.Calculator::get_Total()"));
        Assert.That(getter.TargetMethod, Is.EqualTo("get_Total"));

        var compute = plan.Entries.Single(e => e.PatchMethod == "FixtureMod.ComputeThreePostfixPatch:Postfix");
        Assert.That(compute.Target, Is.EqualTo("FixtureTarget.Calculator::Compute(System.Int32,System.Int32,System.Int32)"));
        Assert.That(compute.TargetParameters, Is.EqualTo(new[] { "System.Int32", "System.Int32", "System.Int32" }));

        Assert.That(plan.DynamicCalls.All(c => c.Status == HarmonyPlanPatchStatus.Unsupported), Is.True);
        Assert.That(plan.DynamicCalls.All(c => c.Reason.Length > 0), Is.True);
    }

    [Test]
    public void PlanFromScan_UsesModIdResolverForEntriesAndDynamicCalls()
    {
        var scan = new HarmonyScanner().Scan([TestPaths.FixtureModAssembly]);
        var plan = HarmonyPlanBuilder.FromScan(scan, _ => "Author.FixtureMod");

        Assert.That(plan.Entries.All(e => e.ModId == "Author.FixtureMod" && e.Owner == "Author.FixtureMod"), Is.True);
        Assert.That(plan.DynamicCalls.All(c => c.ModId == "Author.FixtureMod"), Is.True);
    }

    [Test]
    public void RegistryJson_MatchesHarmonyPlanRegistryContractAndRoundTrips()
    {
        var scan = new HarmonyScanner().Scan([TestPaths.FixtureModAssembly]);
        var plan = HarmonyPlanBuilder.FromScan(scan);

        string registryJson = HarmonyPlanJson.SerializeRegistry(plan);
        using (var document = JsonDocument.Parse(registryJson))
        {
            Assert.That(document.RootElement.ValueKind, Is.EqualTo(JsonValueKind.Array));
            Assert.That(document.RootElement.GetArrayLength(), Is.EqualTo(plan.Entries.Count));

            var addElement = document.RootElement.EnumerateArray()
                .First(e => e.GetProperty("patchMethod").GetString() == "FixtureMod.AddPrefixPatch:Prefix");
            foreach (var propertyName in new[]
            {
                "modId", "owner", "target", "targetAssembly", "kind", "patchMethod", "priority",
                "before", "after", "discovery", "status",
            })
            {
                Assert.That(addElement.TryGetProperty(propertyName, out _), Is.True, $"Missing contract field '{propertyName}'.");
            }

            Assert.That(addElement.GetProperty("kind").GetString(), Is.EqualTo("prefix"));
            Assert.That(addElement.GetProperty("status").GetString(), Is.EqualTo("skipped"));
            Assert.That(addElement.GetProperty("priority").GetInt32(), Is.EqualTo(400));
            Assert.That(addElement.GetProperty("modId").GetString(), Is.EqualTo("FixtureMod"));
            Assert.That(addElement.GetProperty("targetAssembly").GetString(), Is.EqualTo("FixtureTarget"));

            var transpilerElement = document.RootElement.EnumerateArray()
                .First(e => e.GetProperty("patchMethod").GetString() == "FixtureMod.SubtractTranspilerPatch:Transpiler");
            Assert.That(transpilerElement.GetProperty("kind").GetString(), Is.EqualTo("transpiler"));
            Assert.That(transpilerElement.GetProperty("status").GetString(), Is.EqualTo("unsupported"));
        }

        // Deserialize into an independent model matching the SMAPI no-JIT HarmonyPatchPlanEntry contract.
        var contractEntries = JsonSerializer.Deserialize<List<ContractPlanEntry>>(registryJson, ContractOptions);
        Assert.That(contractEntries, Is.Not.Null);
        var parsedContracts = contractEntries!;
        Assert.That(parsedContracts, Has.Count.EqualTo(46));
        Assert.That(parsedContracts.Count(e => e.Status == ContractPatchStatus.Skipped), Is.EqualTo(43));
        Assert.That(parsedContracts.Count(e => e.Status == ContractPatchStatus.Unsupported), Is.EqualTo(3));
        var contractAdd = parsedContracts.Single(e => e.PatchMethod == "FixtureMod.AddPrefixPatch:Prefix");
        Assert.That(contractAdd.Kind, Is.EqualTo(ContractPatchKind.Prefix));
        Assert.That(contractAdd.Target, Is.EqualTo("FixtureTarget.Calculator::Add()"));
        Assert.That(contractAdd.Priority, Is.EqualTo(400));
        Assert.That(contractAdd.Category, Is.EqualTo("fixture-category"));
        Assert.That(contractAdd.Before, Is.Empty);
        Assert.That(contractAdd.After, Is.Empty);

        // Patcher's own round-trip.
        var roundTripped = HarmonyPlanJson.DeserializeRegistry(registryJson);
        Assert.That(roundTripped, Is.Not.Null);
        var parsedRoundTrip = roundTripped!;
        Assert.That(parsedRoundTrip, Has.Count.EqualTo(46));
        Assert.That(
            parsedRoundTrip.Single(e => e.PatchMethod == "FixtureMod.AddPrefixPatch:Prefix").Kind,
            Is.EqualTo(HarmonyPlanPatchKind.Prefix));

        // Full plan JSON keeps both entries and the dynamic-call section.
        string fullJson = HarmonyPlanJson.SerializePlan(plan);
        Assert.That(fullJson, Does.Contain("\"dynamicCalls\""));
        Assert.That(fullJson, Does.Contain("\"api\": \"Patch\""));
        var full = HarmonyPlanJson.DeserializePlan(fullJson);
        Assert.That(full, Is.Not.Null);
        Assert.That(full!.Entries, Has.Count.EqualTo(46));
        Assert.That(full.DynamicCalls, Has.Count.EqualTo(3));
    }
}
