using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

/// <summary>
/// Real-assembly proof for the nsp-content-root pass on the desktop Stardew Valley 1.6.15 assembly.
/// The test is a no-op when the desktop game is not installed; set STARDEWMAPI_NX_GAME_DLL to override the path.
/// The game assembly is only ever read from its original location and patched as a temporary copy.
/// </summary>
public sealed class NspContentRootRealDllTests
{
    private const string PassId = GamePatchCatalog.NspContentRootId;
    private const string EnvVar = GamePatchCatalog.NspContentRootEnvVar;

    [Fact]
    public void Apply_RealGameAssembly_PatchesBothTargets_AndIsIdempotent()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        using var workspace = new TestWorkspace();
        string input = workspace.PathOf("game/Stardew Valley.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(input)!);
        File.Copy(realPath, input);
        CopyReferencedGameDlls(realPath, Path.GetDirectoryName(input)!);
        string inputHash = TestWorkspace.Sha256OfFile(input);

        GamePatchReport report = GamePatcher.Apply(input, workspace.PathOf("out"), new GamePatcherApplyOptions { PassIds = [PassId], ContentRoot = "romfs:/Content" });

        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
        GamePatchResult pass = Assert.Single(report.Passes);
        Assert.Equal(PassId, pass.Id);
        Assert.Equal(GamePatchStatus.Applied, pass.Status);
        Assert.Equal(
            ["StardewValley.GameRunner::.ctor()", "StardewValley.LocalizedContentManager::GetContentRoot()"],
            pass.Changes.Select(change => change.Method).ToArray());
        Assert.NotNull(report.Output);
        Assert.True(report.Output!.Verified);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        Assert.NotEqual(inputHash, report.Output.Sha256);

        string outputPath = report.Output.AssemblyPath;
        string outputHash = TestWorkspace.Sha256OfFile(outputPath);
        Assert.Equal(report.Output.Sha256, outputHash);

        using (AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(outputPath, new ReaderParameters { ReadingMode = ReadingMode.Immediate, InMemory = true }))
        {
            ModuleDefinition module = patched.MainModule;
            MethodDefinition ctor = module.GetType("StardewValley.GameRunner").Methods.Single(method => method.Name == ".ctor" && method.Parameters.Count == 0);
            List<string> ctorLines = Describe(ctor);
            int envIndex = ctorLines.FindIndex(line => line == $"ldstr {EnvVar}");
            Assert.True(envIndex > 0, "GameRunner..ctor must read STARDEWMAPI_NX_CONTENT_ROOT.");
            Assert.Contains("System.String System.Environment::GetEnvironmentVariable(System.String)", ctorLines[envIndex + 1], StringComparison.Ordinal);
            Assert.Contains("System.Boolean System.String::IsNullOrEmpty(System.String)", ctorLines[envIndex + 2], StringComparison.Ordinal);
            Assert.StartsWith("brtrue ", ctorLines[envIndex + 3], StringComparison.Ordinal);
            Assert.Equal("ldstr romfs:/Content", ctorLines[envIndex + 4]);
            Assert.StartsWith("br ", ctorLines[envIndex + 5], StringComparison.Ordinal);
            Assert.Equal("ldstr Content", ctorLines[envIndex + 6]);
            Assert.Equal("callvirt System.Void Microsoft.Xna.Framework.Content.ContentManager::set_RootDirectory(System.String)", ctorLines[envIndex + 7]);
            Assert.Equal(1, ctorLines.Count(line => line == "ldstr Content"));

            MethodDefinition getContentRoot = module.GetType("StardewValley.LocalizedContentManager").Methods.Single(method => method.Name == "GetContentRoot");
            Assert.Equal([$"ldstr {GamePatchCatalog.SdContentRoot}", "ret"], Describe(getContentRoot).ToArray());

            int rootStrings = 0;
            int sdStrings = 0;
            int envStrings = 0;
            foreach (TypeDefinition type in module.GetTypes())
            {
                foreach (MethodDefinition method in type.Methods)
                {
                    if (!method.HasBody)
                    {
                        continue;
                    }

                    foreach (Instruction instruction in method.Body.Instructions)
                    {
                        if (instruction.OpCode.Code != Code.Ldstr)
                        {
                            continue;
                        }

                        string? value = instruction.Operand as string;
                        if (value == "romfs:/Content")
                        {
                            rootStrings++;
                        }
                        else if (value == GamePatchCatalog.SdContentRoot)
                        {
                            sdStrings++;
                        }
                        else if (value == EnvVar)
                        {
                            envStrings++;
                        }
                    }
                }
            }

            Assert.Equal(1, rootStrings);
            Assert.Equal(1, sdStrings);
            Assert.Equal(1, envStrings);
        }

        // Second apply on the already-patched output: pass skipped, output copied bit-identically.
        GamePatchReport second = GamePatcher.Apply(outputPath, workspace.PathOf("out2"), new GamePatcherApplyOptions { PassIds = [PassId], ContentRoot = "romfs:/Content" });
        Assert.Empty(second.Errors);
        GamePatchResult secondPass = Assert.Single(second.Passes);
        Assert.Equal(GamePatchStatus.Skipped, secondPass.Status);
        Assert.Contains("already patched", secondPass.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(secondPass.Changes);
        Assert.Equal(outputHash, second.Output!.Sha256);
        Assert.Equal(outputHash, TestWorkspace.Sha256OfFile(second.Output.AssemblyPath));

        // A different root on the already-patched assembly is refused and the input is copied bit-identically.
        GamePatchReport third = GamePatcher.Apply(outputPath, workspace.PathOf("out3"), new GamePatcherApplyOptions { PassIds = [PassId], ContentRoot = "romfs:/Other" });
        Assert.Empty(third.Errors);
        GamePatchResult thirdPass = Assert.Single(third.Passes);
        Assert.Equal(GamePatchStatus.Unsupported, thirdPass.Status);
        Assert.Contains("already patched with content root 'romfs:/Content'", thirdPass.Reason, StringComparison.Ordinal);
        Assert.Equal(outputHash, third.Output!.Sha256);
        Assert.Equal(outputHash, TestWorkspace.Sha256OfFile(third.Output.AssemblyPath));
    }

    [Fact]
    public void Scan_RealGameAssembly_DoesNotEvaluateGatedPassByDefault()
    {
        string? realPath = FindRealGameAssembly();
        if (realPath is null)
        {
            return;
        }

        GamePatchReport scan = GamePatcher.Scan(realPath);

        Assert.DoesNotContain(scan.Passes, pass => pass.Id == PassId);
    }

    private static List<string> Describe(MethodDefinition method)
    {
        var lines = new List<string>();
        foreach (Instruction instruction in method.Body.Instructions)
        {
            lines.Add(instruction.Operand is null
                ? instruction.OpCode.Name
                : $"{instruction.OpCode.Name} {instruction.Operand}");
        }

        return lines;
    }

    private static void CopyReferencedGameDlls(string gameAssemblyPath, string destinationDirectory)
    {
        string gameDirectory = Path.GetDirectoryName(gameAssemblyPath)!;
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(gameAssemblyPath, new ReaderParameters
        {
            ReadingMode = ReadingMode.Deferred,
            ReadSymbols = false,
            InMemory = true,
        });
        foreach (AssemblyNameReference reference in assembly.MainModule.AssemblyReferences)
        {
            string dependency = Path.Combine(gameDirectory, reference.Name + ".dll");
            string destination = Path.Combine(destinationDirectory, reference.Name + ".dll");
            if (File.Exists(dependency) && !File.Exists(destination))
            {
                File.Copy(dependency, destination);
            }
        }
    }

    private static string? FindRealGameAssembly()
    {
        string? overridePath = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_GAME_DLL");
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            return overridePath;
        }

        const string steamPath = @"C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley\Stardew Valley.dll";
        return File.Exists(steamPath) ? steamPath : null;
    }
}
