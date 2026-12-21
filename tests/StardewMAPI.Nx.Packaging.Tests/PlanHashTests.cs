namespace StardewMAPI.Nx.Packaging.Tests;

public sealed class PlanHashTests
{
    private static BuildPlan CreatePlan() => new()
    {
        SchemaVersion = 1,
        CreatedAt = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero),
        ToolVersion = "0.1.0",
        Game = new GameInfo { Path = @"C:\Games\Stardew Valley", Version = "1.6.15.13" },
        Renderer = Renderer.Vulkan,
        ModRoots = [@"C:\Mods\B", @"C:\Mods\A"],
        Mods =
        [
            new PlannedMod { Id = "Mod.A", Name = "A", Version = "1.0.0", Dll = "Mods/A/A.dll", ContentPack = false },
            new PlannedMod { Id = "Mod.B", Name = "B", Version = "2.0.0", ContentPack = true },
        ],
        SelectedPlugins = ["SwitchSmapi", "Analyzer"],
        Stages =
        [
            new BuildStage
            {
                Id = "validate",
                Name = "Validate inputs",
                Description = "Validate inputs.",
                Status = BuildStageStatus.Done,
                Inputs = ["C:/Games/Stardew Valley"],
                Outputs = [],
                Command = "package",
            },
            new BuildStage
            {
                Id = "stage-content",
                Name = "Stage content",
                Description = "Copy content.",
                Status = BuildStageStatus.Done,
                Inputs = ["C:/Games/Stardew Valley/Content"],
                Outputs = ["switch/StardewMAPI-nx/Content"],
            },
        ],
        Warnings = [],
        Errors = [],
        OutputDir = @"C:\out\sd",
    };

    [Fact]
    public void Compute_ReturnsLowercaseSha256Hex()
    {
        var hash = PlanHash.Compute(CreatePlan());

        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(Sha256Util.ComputeStringHash("abc"), Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("abc"u8)));
    }

    [Fact]
    public void Compute_IgnoresTimestampsStatusesWarningsErrorsAndOutputDir()
    {
        var baseline = CreatePlan();
        var variant = baseline with
        {
            CreatedAt = baseline.CreatedAt.AddDays(7),
            OutputDir = @"D:\other\out",
            Warnings = ["some warning"],
            Errors = ["some error"],
            Stages = baseline.Stages
                .Select(stage => stage with { Status = BuildStageStatus.Skipped })
                .ToArray(),
        };

        Assert.NotEqual(baseline.CreatedAt, variant.CreatedAt);
        Assert.Equal(PlanHash.Compute(baseline), PlanHash.Compute(variant));
    }

    [Fact]
    public void Compute_IsStableAcrossSerializationRoundTrip()
    {
        var plan = CreatePlan();
        var json = PackagingJson.Serialize(plan);
        var roundTripped = PackagingJson.Deserialize<BuildPlan>(json);

        Assert.Equal(PlanHash.Compute(plan), PlanHash.Compute(roundTripped));
    }

    [Fact]
    public void Compute_SortsUnorderedCollections()
    {
        var baseline = CreatePlan();
        var reordered = baseline with
        {
            ModRoots = ["C:/Mods/A/", @"C:\Mods\B"],
            SelectedPlugins = ["Analyzer", "SwitchSmapi"],
            Stages =
            [
                baseline.Stages[0],
                baseline.Stages[1] with { Inputs = [@"C:\Games\Stardew Valley\Content"] },
            ],
        };

        // Path separators/trailing slashes are normalized; stage input order isn't changed here.
        Assert.Equal(PlanHash.Compute(baseline), PlanHash.Compute(reordered));
    }

    [Fact]
    public void Compute_DetectsCriticalChanges()
    {
        var baseline = CreatePlan();
        var baselineHash = PlanHash.Compute(baseline);

        Assert.NotEqual(baselineHash, PlanHash.Compute(baseline with { Renderer = Renderer.OpenGl }));
        Assert.NotEqual(baselineHash, PlanHash.Compute(baseline with { ToolVersion = "0.2.0" }));
        Assert.NotEqual(
            baselineHash,
            PlanHash.Compute(baseline with { Game = baseline.Game with { Version = "1.6.16.0" } }));
        Assert.NotEqual(
            baselineHash,
            PlanHash.Compute(baseline with
            {
                Mods = [baseline.Mods[1], baseline.Mods[0]],
            }));
        Assert.NotEqual(
            baselineHash,
            PlanHash.Compute(baseline with
            {
                Mods = [baseline.Mods[0] with { Version = "9.9.9" }, baseline.Mods[1]],
            }));
        Assert.NotEqual(
            baselineHash,
            PlanHash.Compute(baseline with { ModRoots = [@"C:\Mods\B"] }));
        Assert.NotEqual(
            baselineHash,
            PlanHash.Compute(baseline with
            {
                Stages = [baseline.Stages[0] with { ScriptHint = "extra" }, baseline.Stages[1]],
            }));
    }

    [Fact]
    public void Sha256Util_ComputesKnownVectors()
    {
        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            Sha256Util.ComputeStringHash("abc"));
        Assert.Equal(
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            Sha256Util.ComputeHash([]));

        using var temp = new TempDirectory();
        var file = temp.WriteText("hash-me.txt", "abc");
        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            Sha256Util.ComputeFileHash(file));
    }
}
