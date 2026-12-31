using System.Diagnostics;
using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

[TestFixture]
public sealed class Round2PatcherTests
{
    private static string FixtureAuditTarget => Path.Combine(AppContext.BaseDirectory, "FixtureAuditTarget.dll");
    private static string FixtureAuditMod => Path.Combine(AppContext.BaseDirectory, "FixtureAuditMod.dll");
    private static string FixtureEhTarget => Path.Combine(AppContext.BaseDirectory, "FixtureEhTarget.dll");
    private static string FixtureEhMod => Path.Combine(AppContext.BaseDirectory, "FixtureEhMod.dll");

    private static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void MutateAssembly(string path, Action<AssemblyDefinition> mutate)
    {
        string temp = path + ".mut";
        using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path))
        {
            mutate(assembly);
            assembly.Write(temp, new WriterParameters { WriteSymbols = false });
        }
        File.Move(temp, path, overwrite: true);
    }

    private static void KeepOnlyTypes(string path, params string[] typeNames)
    {
        MutateAssembly(path, assembly =>
        {
            foreach (TypeDefinition type in assembly.MainModule.Types.Where(t => !typeNames.Contains(t.Name)).ToList())
            {
                assembly.MainModule.Types.Remove(type);
            }
        });
    }

    private sealed class Workspace : IDisposable
    {
        public required string Root { get; init; }

        public string Dir(string name)
        {
            string path = Path.Combine(Root, name);
            Directory.CreateDirectory(path);
            return path;
        }

        public string Copy(string source, string relative)
        {
            string destination = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: true);
            return destination;
        }

        public void Dispose() => TestPaths.TryDeleteDirectory(Root);
    }

    private static Workspace CreateWorkspace() => new() { Root = TestPaths.CreateTempWorkspace() };

    [Test]
    public void Apply_StateLocals_AreKeyedByAssemblyAndType()
    {
        using Workspace workspace = CreateWorkspace();
        string target = workspace.Copy(FixtureAuditTarget, "target/FixtureAuditTarget.dll");
        string mod1 = workspace.Copy(FixtureAuditMod, "mods1/FixtureAuditMod.dll");
        string mod2 = workspace.Copy(FixtureAuditMod, "mods2/FixtureAuditMod2.dll");
        MutateAssembly(mod2, assembly =>
        {
            assembly.Name.Name = "FixtureAuditMod2";
            TypeDefinition patch = assembly.MainModule.GetType("FixtureAuditMod.SharedStatePatch")!;
            foreach (MethodDefinition method in patch.Methods.Where(m => m.Name is "Prefix" or "Postfix"))
            {
                method.Parameters[0].ParameterType = assembly.MainModule.TypeSystem.String;
            }
        });

        PatchApplicationReport report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [mod1, mod2],
            TargetDirectories = [Path.GetDirectoryName(target)!],
            OutputDirectory = workspace.Dir("out"),
        });

        Assert.That(report.Errors, Is.Empty, string.Join("\n", report.Errors));
        var applied = report.Applied.Where(e => e.Patch.SourceType == "FixtureAuditMod.SharedStatePatch").ToList();
        Assert.That(applied, Has.Count.EqualTo(4), "both same-named patch classes (different assemblies, int vs string __state; each prefix+postfix) must apply: " + string.Join("\n", report.Unsupported.Select(e => e.Patch.SourceType + ": " + e.Reason)));
        Assert.That(applied.Select(e => e.Patch.SourceAssembly).Distinct().Count(), Is.EqualTo(2));
        Assert.That(applied.Select(e => e.ResolvedTargetMethod).Distinct().ToArray(), Is.EqualTo(new[] { "FixtureAuditTarget.Derived::Baz()" }));
        using AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(Path.Combine(workspace.Root, "out", "FixtureAuditTarget.dll"));
        MethodDefinition baz = patched.MainModule.GetType("FixtureAuditTarget.Derived")!.Methods.Single(m => m.Name == "Baz");
        Assert.That(baz.Body.Variables.Count(v => v.VariableType.FullName is "System.Int32" or "System.String"), Is.GreaterThanOrEqualTo(2));
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(baz), Is.Empty);
    }

    [Test]
    public void Apply_TwoDirtyTargetsWithSameFileName_ReportsCollisionAndWritesNothing()
    {
        using Workspace workspace = CreateWorkspace();
        workspace.Copy(FixtureAuditTarget, "d1/Same.dll");
        workspace.Copy(FixtureEhTarget, "d2/Same.dll");
        string mod1 = workspace.Copy(FixtureAuditMod, "m1/FixtureAuditMod.dll");
        string mod2 = workspace.Copy(FixtureEhMod, "m2/FixtureEhMod.dll");
        string outDir = workspace.Dir("out");

        PatchApplicationReport report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [mod1, mod2],
            TargetDirectories = [Path.Combine(workspace.Root, "d1"), Path.Combine(workspace.Root, "d2")],
            OutputDirectory = outDir,
        });

        Assert.That(report.Errors.Any(e => e.Contains("collision", StringComparison.OrdinalIgnoreCase)), Is.True, string.Join("\n", report.Errors));
        Assert.That(report.Applied, Is.Empty);
        Assert.That(report.Skipped, Is.Not.Empty);
        Assert.That(File.Exists(Path.Combine(outDir, "Same.dll")), Is.False);
        Assert.That(report.TargetAssembliesWritten, Is.Empty);
    }

    [Test]
    public void Apply_MissingSecondTargetDirectory_AbortsAndReclassifiesAppliedEntries()
    {
        using Workspace workspace = CreateWorkspace();
        string target = workspace.Copy(FixtureAuditTarget, "target/FixtureAuditTarget.dll");
        string mod = workspace.Copy(FixtureAuditMod, "mod/FixtureAuditMod.dll");
        string outDir = workspace.Dir("out");

        PatchApplicationReport report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [mod],
            TargetDirectories = [Path.GetDirectoryName(target)!, Path.Combine(workspace.Root, "missing")],
            OutputDirectory = outDir,
        });

        Assert.That(report.Errors, Is.Not.Empty);
        Assert.That(report.Applied, Is.Empty, "no Applied entries may remain when output commit was aborted");
        Assert.That(report.Skipped.Any(e => e.Reason.Contains("not written", StringComparison.OrdinalIgnoreCase)), Is.True);
        Assert.That(report.TargetAssembliesWritten, Is.Empty);
        Assert.That(Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories), Is.Empty);
        Assert.That(report.Skipped.All(e => e.OutputAssemblyPath is null), Is.True);
    }

    [Test]
    public void Apply_JunctionOutputAlias_IsRejectedWithoutTouchingInput()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using Workspace workspace = CreateWorkspace();
        string target = workspace.Copy(FixtureAuditTarget, "target/FixtureAuditTarget.dll");
        string mod = workspace.Copy(FixtureAuditMod, "mod/FixtureAuditMod.dll");
        string targetDir = Path.GetDirectoryName(target)!;
        string hash = Sha256(target);
        string alias = Path.Combine(workspace.Root, "out-alias");
        if (RunCmd($"mklink /J \"{alias}\" \"{targetDir}\"") != 0 || !Directory.Exists(alias))
        {
            return;
        }

        try
        {
            PatchApplicationReport report = new PatchApplier().Apply(new PatchApplyOptions
            {
                ModAssemblyPaths = [mod],
                TargetDirectories = [targetDir],
                OutputDirectory = alias,
            });

            Assert.That(report.Errors.Any(e => e.Contains("must differ", StringComparison.OrdinalIgnoreCase)), Is.True, string.Join("\n", report.Errors));
            Assert.That(Sha256(target), Is.EqualTo(hash));
            Assert.That(Directory.GetFiles(targetDir).Select(Path.GetFileName).ToArray(), Is.EqualTo(new[] { "FixtureAuditTarget.dll" }));
        }
        finally
        {
            try { Directory.Delete(alias); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Test]
    public void Apply_UnspecifiedConstructorAndOverloadedNormal_UsesParameterlessFallback()
    {
        using Workspace workspace = CreateWorkspace();
        string target = workspace.Copy(FixtureAuditTarget, "target/FixtureAuditTarget.dll");
        string mod = workspace.Copy(FixtureAuditMod, "mod/FixtureAuditMod.dll");

        PatchApplicationReport report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [mod],
            TargetDirectories = [Path.GetDirectoryName(target)!],
            OutputDirectory = workspace.Dir("out"),
        });

        Assert.That(report.Errors, Is.Empty, string.Join("\n", report.Errors));
        var multiCtor = report.Applied.Single(e => e.Patch.SourceType == "FixtureAuditMod.MultiCtorPrefix");
        Assert.That(multiCtor.ResolvedTargetMethod, Is.EqualTo("FixtureAuditTarget.MultiCtor::.ctor()"));
        var overloaded = report.Applied.Single(e => e.Patch.SourceType == "FixtureAuditMod.OverloadedBarPrefix");
        Assert.That(overloaded.ResolvedTargetMethod, Is.EqualTo("FixtureAuditTarget.Overloaded::Bar()"));
        var oneParam = report.Skipped.Single(e => e.Patch.SourceType == "FixtureAuditMod.OneParamCtorPrefix");
        Assert.That(oneParam.Reason, Does.Contain("parameterless constructor"));
        Assert.That(report.Applied.Any(e => e.Patch.SourceType == "FixtureAuditMod.OneParamCtorPrefix"), Is.False);
    }

    [Test]
    public void Apply_EhPrefixOnlyTargetWithNullHandlerEnd_AppliesAndVerifies()
    {
        using Workspace workspace = CreateWorkspace();
        string target = workspace.Copy(FixtureEhTarget, "target/FixtureEhTarget.dll");
        MutateAssembly(target, assembly =>
        {
            MethodDefinition method = assembly.MainModule.GetType("FixtureEhTarget.EhTargets")!.Methods.Single(m => m.Name == "LoopInTryTarget");
            ExceptionHandler handler = method.Body.ExceptionHandlers.Single(h => h.HandlerType == ExceptionHandlerType.Finally);
            handler.HandlerEnd = null;
        });
        string mod = workspace.Copy(FixtureEhMod, "mod/FixtureEhMod.dll");
        KeepOnlyTypes(mod, "LoopInTryPrefix");

        PatchApplicationReport report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [mod],
            TargetDirectories = [Path.GetDirectoryName(target)!],
            OutputDirectory = workspace.Dir("out"),
        });

        Assert.That(report.Errors, Is.Empty, string.Join("\n", report.Errors));
        Assert.That(report.Applied.Any(e => e.Patch.SourceType == "FixtureEhMod.LoopInTryPrefix"), Is.True, string.Join("\n", report.Unsupported.Concat(report.Skipped).Select(e => e.Reason)));
        using AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(Path.Combine(workspace.Root, "out", "FixtureEhTarget.dll"));
        MethodDefinition patchedMethod = patched.MainModule.GetType("FixtureEhTarget.EhTargets")!.Methods.Single(m => m.Name == "LoopInTryTarget");
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(patchedMethod), Is.Empty);
        Assert.That(patchedMethod.Body.ExceptionHandlers.All(h => h.HandlerEnd is not null && patchedMethod.Body.Instructions.Contains(h.HandlerEnd)), Is.True);
    }

    [Test]
    public void Apply_EhFinalizerTargetWithNullHandlerEnd_KeepsHandlersNestedAndValid()
    {
        using Workspace workspace = CreateWorkspace();
        string target = workspace.Copy(FixtureEhTarget, "target/FixtureEhTarget.dll");
        MutateAssembly(target, assembly =>
        {
            MethodDefinition method = assembly.MainModule.GetType("FixtureEhTarget.EhTargets")!.Methods.Single(m => m.Name == "CatchTarget");
            ExceptionHandler handler = method.Body.ExceptionHandlers.Single(h => h.HandlerType == ExceptionHandlerType.Catch);
            handler.HandlerEnd = null;
        });
        string mod = workspace.Copy(FixtureEhMod, "mod/FixtureEhMod.dll");
        MutateAssembly(mod, assembly =>
        {
            foreach (TypeDefinition type in assembly.MainModule.Types.Where(t => t.Name != "ThrowTargetFinalizer").ToList())
            {
                assembly.MainModule.Types.Remove(type);
            }

            TypeDefinition patch = assembly.MainModule.GetType("FixtureEhMod.ThrowTargetFinalizer")!;
            foreach (CustomAttribute attribute in patch.CustomAttributes.Where(a => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch"))
            {
                for (int i = 0; i < attribute.ConstructorArguments.Count; i++)
                {
                    if (attribute.ConstructorArguments[i].Value is string)
                    {
                        attribute.ConstructorArguments[i] = new CustomAttributeArgument(attribute.ConstructorArguments[i].Type, "CatchTarget");
                    }
                }
            }
        });

        PatchApplicationReport report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [mod],
            TargetDirectories = [Path.GetDirectoryName(target)!],
            OutputDirectory = workspace.Dir("out"),
        });

        Assert.That(report.Errors, Is.Empty, string.Join("\n", report.Errors));
        Assert.That(report.Applied.Any(e => e.Patch.SourceType == "FixtureEhMod.ThrowTargetFinalizer" && e.ResolvedTargetMethod == "FixtureEhTarget.EhTargets::CatchTarget(System.Int32)"), Is.True, string.Join("\n", report.Unsupported.Concat(report.Skipped).Select(e => e.Reason)));
        using AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(Path.Combine(workspace.Root, "out", "FixtureEhTarget.dll"));
        MethodDefinition patchedMethod = patched.MainModule.GetType("FixtureEhTarget.EhTargets")!.Methods.Single(m => m.Name == "CatchTarget");
        Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(patchedMethod), Is.Empty);
        var handlers = patchedMethod.Body.ExceptionHandlers;
        Assert.That(handlers, Has.Count.EqualTo(2));
        var index = new Dictionary<Instruction, int>();
        for (int i = 0; i < patchedMethod.Body.Instructions.Count; i++) index[patchedMethod.Body.Instructions[i]] = i;
        ExceptionHandler original = handlers.Single(h => h.HandlerType == ExceptionHandlerType.Catch && h.CatchType?.FullName == "System.InvalidOperationException");
        ExceptionHandler wrapper = handlers.Single(h => h.HandlerType == ExceptionHandlerType.Catch && h.CatchType?.FullName == "System.Exception");
        Assert.That(original.HandlerEnd, Is.Not.Null);
        Assert.That(index[original.HandlerEnd!], Is.LessThanOrEqualTo(index[wrapper.HandlerStart!]));
    }

    [Test]
    public void IlVerifier_RejectsPartiallyOverlappingHandlers()
    {
        using AssemblyDefinition assembly = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("OverlapFixture", new Version(1, 0, 0, 0)), "OverlapFixture", ModuleKind.Dll);
        ModuleDefinition module = assembly.MainModule;
        var type = new TypeDefinition("Overlap", "Type", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, module.TypeSystem.Object);
        module.Types.Add(type);
        var method = new MethodDefinition("M", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
        type.Methods.Add(method);
        ILProcessor il = method.Body.GetILProcessor();
        Instruction s0 = Instruction.Create(OpCodes.Ldc_I4_0);
        Instruction s1 = Instruction.Create(OpCodes.Pop);
        Instruction s2 = Instruction.Create(OpCodes.Ldc_I4_0);
        Instruction s3 = Instruction.Create(OpCodes.Pop);
        Instruction s4 = Instruction.Create(OpCodes.Ret);
        Instruction h1 = Instruction.Create(OpCodes.Pop);
        Instruction h2 = Instruction.Create(OpCodes.Pop);
        Instruction h3 = Instruction.Create(OpCodes.Ret);
        Instruction h4 = Instruction.Create(OpCodes.Ret);
        foreach (Instruction ins in new[] { s0, s1, s2, s3, s4, h1, h2, h3, h4 }) il.Append(ins);
        TypeReference exceptionType = new TypeReference("System", "Exception", module, module.TypeSystem.CoreLibrary);
        method.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch) { CatchType = exceptionType, TryStart = s0, TryEnd = s4, HandlerStart = h1, HandlerEnd = h3 });
        method.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch) { CatchType = exceptionType, TryStart = s0, TryEnd = s4, HandlerStart = h2, HandlerEnd = h4 });

        IReadOnlyList<string> errors = StardewMAPI.Nx.CecilIl.IlVerifier.Verify(method);
        Assert.That(errors.Any(e => e.Contains("partially overlap", StringComparison.OrdinalIgnoreCase)), Is.True, string.Join("; ", errors));
    }

    [Test]
    public void TranspilerIlImporter_RejectsHugeNegativeAndDuplicateLocalIndicesWithoutAllocating()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "FixtureTargetTranspiler.dll");
        var resolverHost = new HarmonyAwareAssemblyResolver();
        resolverHost.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location)!);
        resolverHost.AddSearchDirectory(AppContext.BaseDirectory);
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { InMemory = true, AssemblyResolver = resolverHost });
        ModuleDefinition module = assembly.MainModule;
        MethodDefinition method = module.GetType("FixtureTargetTranspiler.TranspilerTargets")!.Methods.Single(m => m.Name == "Scale");
        var resolver = new CecilTypeResolver(module, resolverHost, () => [module]);
        TranspilerInstruction[] body =
        [
            new TranspilerInstruction { Opcode = unchecked((ushort)OpCodes.Ldarg_1.Value), OpcodeName = "ldarg.1" },
            new TranspilerInstruction { Opcode = unchecked((ushort)OpCodes.Ret.Value), OpcodeName = "ret" },
        ];

        var cases = new[]
        {
            (Name: "huge", Locals: new List<TranspilerLocal> { new() { Index = int.MaxValue, Type = "System.Object" } }, Expect: "limit"),
            (Name: "negative", Locals: new List<TranspilerLocal> { new() { Index = -1, Type = "System.Object" } }, Expect: "negative"),
            (Name: "duplicate", Locals: new List<TranspilerLocal> { new() { Index = 0, Type = "System.Object" }, new() { Index = 0, Type = "System.Int32" } }, Expect: "more than once"),
        };
        foreach (var testCase in cases)
        {
            var result = new TranspilerResult { Success = true, Instructions = body.ToList(), Locals = testCase.Locals };
            TranspilerImportResult import = TranspilerIlImporter.Import(method, module, result, resolver);
            Assert.That(import.Success, Is.False, testCase.Name);
            Assert.That(import.Error, Does.Contain(testCase.Expect).IgnoreCase, testCase.Name + ": " + import.Error);
        }

        var operandHuge = new TranspilerResult
        {
            Success = true,
            Instructions =
            [
                new TranspilerInstruction
                {
                    Opcode = unchecked((ushort)OpCodes.Ldloc.Value),
                    OpcodeName = "ldloc",
                    Operand = new TranspilerOperand { Kind = "local", Int = int.MaxValue, Type = "System.Object" },
                },
                new TranspilerInstruction { Opcode = unchecked((ushort)OpCodes.Pop.Value), OpcodeName = "pop" },
                new TranspilerInstruction { Opcode = unchecked((ushort)OpCodes.Ldarg_1.Value), OpcodeName = "ldarg.1" },
                new TranspilerInstruction { Opcode = unchecked((ushort)OpCodes.Ret.Value), OpcodeName = "ret" },
            ],
        };
        TranspilerImportResult operandImport = TranspilerIlImporter.Import(method, module, operandHuge, resolver);
        Assert.That(operandImport.Success, Is.False);
        Assert.That(operandImport.Error, Does.Contain("limit").IgnoreCase);
    }

    private static int RunCmd(string arguments)
    {
        var info = new ProcessStartInfo("cmd.exe", "/c " + arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using Process process = Process.Start(info)!;
        process.WaitForExit();
        return process.ExitCode;
    }
}
