using Xunit;

namespace StardewMAPI.Nx.Baking.Tests;

public sealed class EntryTypeResolutionTests
{
    [Fact]
    public void Generate_ModWithoutModSubclass_FailsWithEntryTypeNotFound()
    {
        using var temp = new TempDirectory("no-entry");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "bad.noentry", "FixtureModNoEntry.dll");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(result.Success);
        BakingDiagnostic diagnostic = Assert.Single(result.Diagnostics, item => item.Code == "ENTRY_TYPE_NOT_FOUND");
        Assert.Equal(BakingSeverity.Error, diagnostic.Severity);
        Assert.Equal("bad.noentry", diagnostic.ModId);
        Assert.Contains("FixtureModNoEntry.dll", diagnostic.Message);
    }

    [Fact]
    public void Generate_ModWithMultipleModSubclasses_FailsWithAmbiguousEntryType()
    {
        using var temp = new TempDirectory("multi-entry");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "bad.multi", "FixtureModMulti.dll");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(result.Success);
        BakingDiagnostic diagnostic = Assert.Single(result.Diagnostics, item => item.Code == "ENTRY_TYPE_AMBIGUOUS");
        Assert.Contains("FixtureModMulti.FirstEntry", diagnostic.Message);
        Assert.Contains("FixtureModMulti.SecondEntry", diagnostic.Message);
    }

    [Fact]
    public void Generate_EntryTypeWithoutPublicDefaultConstructor_Fails()
    {
        using var temp = new TempDirectory("private-ctor");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "bad.privatector", "FixtureModPrivateCtor.dll");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "ENTRY_TYPE_NO_DEFAULT_CTOR" && diagnostic.ModId == "bad.privatector");
    }

    [Fact]
    public void Generate_ExplicitUnknownEntryType_Fails()
    {
        using var temp = new TempDirectory("explicit-unknown");
        string directory = temp.CreateDirectory("Mod");
        File.Copy(BakingTestData.FixtureAssemblyPath("FixtureModZulu.dll"), Path.Combine(directory, "FixtureModZulu.dll"));

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "z.core",
                    Name = "Zulu Core",
                    Author = "Baking Tests",
                    Version = "1.0.0",
                    Directory = directory,
                    EntryDll = "FixtureModZulu.dll",
                    EntryType = "FixtureModZulu.DoesNotExist",
                },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "ENTRY_TYPE_NOT_FOUND" && diagnostic.Message.Contains("FixtureModZulu.DoesNotExist"));
    }

    [Fact]
    public void Generate_ExplicitModSubclassDerivedThroughIntermediateClass_Resolves()
    {
        using var temp = new TempDirectory("explicit-valid");
        string directory = temp.CreateDirectory("Mod");
        File.Copy(BakingTestData.FixtureAssemblyPath("FixtureModZulu.dll"), Path.Combine(directory, "FixtureModZulu.dll"));

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "z.core",
                    Name = "Zulu Core",
                    Author = "Baking Tests",
                    Version = "1.0.0",
                    Directory = directory,
                    EntryDll = "FixtureModZulu.dll",
                    EntryType = "FixtureModZulu.ModEntry",
                },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal("FixtureModZulu.ModEntry", result.Manifest!.Mods[0].EntryType);
    }

    [Theory]
    [InlineData(false, "ENTRY_TYPE_NOT_PUBLIC")]
    [InlineData(true, null)]
    public void Generate_InternalEntryType_FailsWithoutPublicize_AndSucceedsWithPublicize(bool publicize, string? expectedErrorCode)
    {
        using var temp = new TempDirectory("publicize-entry");
        string directory = temp.CreateDirectory("Mod");
        string dll = Path.Combine(directory, "FixtureModZulu.dll");
        File.Copy(BakingTestData.FixtureAssemblyPath("FixtureModZulu.dll"), dll, overwrite: true);

        // Real-world shape (ContentPatcher/SpaceCore/GMCM): `internal class ModEntry : Mod`.
        using (var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(dll, new Mono.Cecil.ReaderParameters { InMemory = true }))
        {
            var entry = assembly.MainModule.GetType("FixtureModZulu.ModEntry");
            Assert.NotNull(entry);
            entry!.Attributes = (entry.Attributes & ~Mono.Cecil.TypeAttributes.VisibilityMask) | Mono.Cecil.TypeAttributes.NotPublic;
            assembly.Write(dll + ".tmp");
        }

        File.Move(dll + ".tmp", dll, overwrite: true);

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "z.core",
                    Name = "Zulu Core",
                    Author = "Baking Tests",
                    Version = "1.0.0",
                    Directory = directory,
                    EntryDll = "FixtureModZulu.dll",
                },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PublicizeEntryTypes = publicize,
        });

        if (expectedErrorCode is not null)
        {
            Assert.False(result.Success);
            Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == expectedErrorCode && diagnostic.ModId == "z.core");
            return;
        }

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal("FixtureModZulu.ModEntry", result.Manifest!.Mods[0].EntryType);

        // The rewritten DLL must keep its identity and IL and expose the entry type publicly.
        using var rewritten = Mono.Cecil.AssemblyDefinition.ReadAssembly(dll);
        var type = rewritten.MainModule.GetType("FixtureModZulu.ModEntry");
        Assert.NotNull(type);
        Assert.True(type!.IsPublic);
        Assert.Equal("FixtureModZulu", rewritten.Name.Name);
    }

    [Fact]
    public void Generate_CorruptEntryDll_FailsWithInvalidDllDiagnostic()
    {
        using var temp = new TempDirectory("corrupt-dll");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "bad.corrupt", "Broken.dll");
        temp.CreateFile("mods/bad.corrupt/Broken.dll", "this is not a PE assembly");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "ENTRY_DLL_INVALID");
    }

    [Fact]
    public void Generate_ManifestEntryDllMissing_Fails()
    {
        using var temp = new TempDirectory("missing-dll");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "bad.missing", "Missing.dll", manifestEntryDll: "Missing.dll");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Severity == BakingSeverity.Error && diagnostic.Message.Contains("Missing.dll"));
    }

    [Fact]
    public void Generate_ExplicitSpecWithMissingEntryDllFile_FailsWithEntryDllNotFound()
    {
        using var temp = new TempDirectory("explicit-missing-dll");
        string directory = temp.CreateDirectory("Mod");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "bad.missing",
                    Name = "Missing",
                    Author = "Baking Tests",
                    Version = "1.0.0",
                    Directory = directory,
                    EntryDll = "Missing.dll",
                },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "ENTRY_DLL_NOT_FOUND" && diagnostic.ModId == "bad.missing");
    }

    [Fact]
    public void Generate_ExplicitSpecEntryDllOutsideModDirectory_Fails()
    {
        using var temp = new TempDirectory("outside-dll");
        string directory = temp.CreateDirectory("Mod");
        File.Copy(BakingTestData.FixtureAssemblyPath("FixtureModZulu.dll"), temp.PathOf("Outside.dll"));

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "bad.outside",
                    Name = "Outside",
                    Author = "Baking Tests",
                    Version = "1.0.0",
                    Directory = directory,
                    EntryDll = "../Outside.dll",
                },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(result.Success);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Severity == BakingSeverity.Error
                && diagnostic.ModId == "bad.outside"
                && (diagnostic.Code == "MOD_INVALID" || diagnostic.Code == "ENTRY_DLL_OUTSIDE_MOD"));
    }
}
