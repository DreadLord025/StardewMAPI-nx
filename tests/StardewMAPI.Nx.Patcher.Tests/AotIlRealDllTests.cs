using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>
/// Real-assembly regression test for the bp41 AOT failures: SpaceCore's NPC.draw transpiler emits
/// int32*float32 arithmetic and float Rectangle constructor arguments (repaired to valid IL), while
/// HoeDirtPatcher's dayUpdate transpiler replaces an instance HoeDirt method with an instance method
/// on another type (invalid 'this'; rejected and rolled back so the original method stays valid).
/// The test is a no-op when the desktop game, SpaceCore or the SMAPI probe build are not available.
/// </summary>
[TestFixture]
public sealed class AotIlRealDllTests
{
    [Test]
    public void Apply_SpaceCoreOnRealGame_NpcDrawAndHoeDirtDayUpdateAreTypeValidIL()
    {
        string? gameDll = FindRealGameAssembly();
        string? spaceCoreDll = FindSpaceCoreAssembly();
        string? smapiProbe = FindSmapiProbeDirectory();
        if (gameDll is null || spaceCoreDll is null || smapiProbe is null)
        {
            return;
        }

        string workspace = TestPaths.CreateTempWorkspace();
        try
        {
            string gameSourceDirectory = Path.GetDirectoryName(Path.GetFullPath(gameDll))!;
            string targetDirectory = Path.Combine(workspace, "game");
            Directory.CreateDirectory(targetDirectory);
            foreach (string file in Directory.EnumerateFiles(gameSourceDirectory, "*.dll"))
            {
                File.Copy(file, Path.Combine(targetDirectory, Path.GetFileName(file)), overwrite: true);
            }

            string modDirectory = Path.Combine(workspace, "mods");
            Directory.CreateDirectory(modDirectory);
            foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(spaceCoreDll))!, "*.dll"))
            {
                File.Copy(file, Path.Combine(modDirectory, Path.GetFileName(file)), overwrite: true);
            }

            File.Copy(Path.Combine(smapiProbe, "StardewModdingAPI.dll"), Path.Combine(modDirectory, "StardewModdingAPI.dll"), overwrite: true);
            string modAssemblyPath = Path.Combine(modDirectory, "SpaceCore.dll");
            string outputDirectory = Path.Combine(workspace, "out");

            PatchApplicationReport report = new PatchApplier().Apply(new PatchApplyOptions
            {
                ModAssemblyPaths = [modAssemblyPath],
                TargetDirectories = [targetDirectory],
                OutputDirectory = outputDirectory,
                EnableTranspilers = true,
                TranspilerProbeDirectories = [smapiProbe, modDirectory],
            });

            Assert.That(report.Errors, Is.Empty, string.Join("\n", report.Errors));

            var npcEntry = report.Applied.SingleOrDefault(entry =>
                entry.Patch.SourceType == "SpaceCore.Patches.AnimatedSpriteDrawExtrasPatch3" &&
                entry.Patch.TargetMethodName == "draw");
            Assert.That(npcEntry, Is.Not.Null, "SpaceCore NPC.draw transpiler should be applied");
            Assert.That(npcEntry!.TranspilerRun, Is.Not.Null);
            Assert.That(npcEntry.TranspilerRun!.RepairedConversions, Is.GreaterThan(0));
            Assert.That(npcEntry.Reason, Does.Contain("repaired"));

            var hoeDirtEntry = report.Unsupported.SingleOrDefault(entry =>
                entry.Patch.SourceType == "SpaceCore.Patches.HoeDirtPatcher" &&
                entry.Patch.SourceMethod == "Transpile_DayUpdate");
            Assert.That(hoeDirtEntry, Is.Not.Null, "HoeDirtPatcher dayUpdate transpiler should be rejected");
            Assert.That(hoeDirtEntry!.Reason, Does.Contain("failed type verification"));
            Assert.That(hoeDirtEntry.Reason, Does.Contain("incompatible 'this'"));
            Assert.That(report.Warnings.Any(warning =>
                warning.Contains("HoeDirtPatcher", StringComparison.Ordinal) &&
                warning.Contains("was skipped (original method kept)", StringComparison.Ordinal)), Is.True);

            string outputGame = Path.Combine(outputDirectory, "Stardew Valley.dll");
            Assert.That(File.Exists(outputGame), Is.True);
            var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(targetDirectory);
            resolver.AddSearchDirectory(modDirectory);
            resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location)!);
            using (AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(outputGame, new ReaderParameters { InMemory = true, AssemblyResolver = resolver }))
            {
                ModuleDefinition module = patched.MainModule;
                MethodDefinition npcDraw = module.GetType("StardewValley.NPC")!.Methods.Single(m => m.Name == "draw" && m.Parameters.Count == 2);
                MethodDefinition hoeDirtDayUpdate = module.GetType("StardewValley.TerrainFeatures.HoeDirt")!.Methods.Single(m => m.Name == "dayUpdate" && m.Parameters.Count == 0);

                Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(npcDraw), Is.Empty, "NPC.draw depth verification");
                Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(npcDraw), Is.Empty, "NPC.draw type verification");
                Assert.That(npcDraw.Body.Instructions.Any(i => i.OpCode.Code is Code.Conv_R4 or Code.Conv_R8), Is.True, "NPC.draw should contain inserted float conversions");
                Assert.That(npcDraw.Body.Instructions.Any(i => i.OpCode.Code is Code.Conv_I4 or Code.Conv_I8), Is.True, "NPC.draw should contain inserted integer conversions");
                Assert.That(npcDraw.Body.Instructions.Any(i => i.Operand is MethodReference m && m.DeclaringType.FullName == "SpaceCore.Patches.AnimatedSpriteDrawExtrasPatch3"), Is.True);

                Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(hoeDirtDayUpdate), Is.Empty, "HoeDirt.dayUpdate depth verification");
                Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(hoeDirtDayUpdate), Is.Empty, "HoeDirt.dayUpdate type verification");
                Assert.That(hoeDirtDayUpdate.Body.Instructions.Any(i =>
                    i.Operand is MethodReference m &&
                    (m.DeclaringType.FullName.Contains("HoeDirtPatcher", StringComparison.Ordinal) ||
                     m.DeclaringType.FullName.Contains("PatchForwarders", StringComparison.Ordinal))), Is.False);
                Assert.That(hoeDirtDayUpdate.Body.Instructions.Any(i =>
                    i.Operand is MethodReference m && m.Name == "destroyCrop"), Is.True);
            }

            // Forwarders written into the copied mod assembly (static helpers called by patched game
            // methods) must themselves be valid IL, including instance-method forwarders with 'this'.
            using (AssemblyDefinition mod = AssemblyDefinition.ReadAssembly(modAssemblyPath, new ReaderParameters { InMemory = true, AssemblyResolver = resolver }))
            {
                TypeDefinition? forwarders = mod.MainModule.GetType("StardewMAPI.Nx.PatchForwarders");
                if (forwarders is not null)
                {
                    foreach (MethodDefinition method in forwarders.Methods)
                    {
                        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(method), Is.Empty, $"forwarder {method.Name} depth verification");
                        Assert.That(StardewMAPI.Nx.CecilIl.IlTypeVerifier.Verify(method), Is.Empty, $"forwarder {method.Name} type verification");
                    }
                }
            }
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
    }

    private static string? FindRealGameAssembly()
    {
        string? explicitPath = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_GAME_DLL");
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
        {
            return explicitPath;
        }

        string defaultPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Steam", "steamapps", "common", "Stardew Valley", "Stardew Valley.dll");
        return File.Exists(defaultPath) ? defaultPath : null;
    }

    private static string? FindSpaceCoreAssembly()
    {
        string? explicitPath = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_SPACECORE_DLL");
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
        {
            return explicitPath;
        }

        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        string knownPath = Path.Combine(downloads, "Stardew Valley сборка 2", "Mods", "SpaceCore", "SpaceCore.dll");
        if (File.Exists(knownPath))
        {
            return knownPath;
        }

        if (!Directory.Exists(downloads))
        {
            return null;
        }

        try
        {
            foreach (string candidate in Directory.EnumerateFiles(downloads, "SpaceCore.dll", SearchOption.AllDirectories))
            {
                if (candidate.Replace('\\', '/').Contains("/Mods/SpaceCore/SpaceCore.dll", StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static string? FindSmapiProbeDirectory()
    {
        string? explicitPath = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_SMAPI_DIR");
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(Path.Combine(explicitPath, "StardewModdingAPI.dll")))
        {
            return explicitPath;
        }

        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, "external", "Switch-Smapi", "upstream", "SMAPI", "src", "SMAPI", "bin", "Release");
            if (File.Exists(Path.Combine(candidate, "StardewModdingAPI.dll")))
            {
                return candidate;
            }
        }

        return null;
    }
}
