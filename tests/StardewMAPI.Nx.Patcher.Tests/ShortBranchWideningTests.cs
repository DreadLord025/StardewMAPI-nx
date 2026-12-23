using System.Reflection;
using System.Runtime.Loader;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>
/// Postfix injection inserts instructions before every <c>ret</c>; a short branch whose target lies
/// after such a <c>ret</c> can overflow its one-byte displacement. Cecil then writes a wrapped offset
/// and the written assembly has branch instructions with a null operand (invalid IL; ILLink later
/// crashes on e.g. <c>StardewValley.Farmer::ShowSitting</c>). The injector must widen short branches.
/// </summary>
[TestFixture]
public sealed class ShortBranchWideningTests
{
    private static string ModAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureM1Mod.dll");

    [Test]
    public void InjectingPostfix_WidensShortBranchThatWouldOverflow()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        try
        {
            string targetDirectory = Path.Combine(workspace, "target");
            Directory.CreateDirectory(targetDirectory);
            string targetPath = Path.Combine(targetDirectory, "FixtureM1Target.dll");
            WriteTargetWithShortBranchOverflow(targetPath);
            string outputDirectory = Path.Combine(workspace, "out");

            PatchApplicationReport report = new PatchApplier().Apply(new PatchApplyOptions
            {
                ModAssemblyPaths = [ModAssemblyPath],
                TargetDirectories = [targetDirectory],
                OutputDirectory = outputDirectory,
            });

            Assert.That(report.Errors, Is.Empty, string.Join("\n", report.Errors));
            string patchedPath = Path.Combine(outputDirectory, "FixtureM1Target.dll");

            using (AssemblyDefinition patched = AssemblyDefinition.ReadAssembly(patchedPath))
            {
                MethodDefinition method = patched.MainModule.GetType("FixtureM1Target.M1Targets").Methods.Single(m => m.Name == "ConventionTarget");
                foreach (Instruction instruction in method.Body.Instructions)
                {
                    if (instruction.OpCode.OperandType is OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget &&
                        instruction.Operand is null)
                    {
                        Assert.Fail($"Branch instruction has a null operand after patching: {instruction}");
                    }
                }
            }

            var loadContext = new PatchedAssemblyLoadContext();
            Assembly target = loadContext.LoadAssembly(patchedPath);
            Assembly mod = loadContext.LoadAssembly(Path.Combine(AppContext.BaseDirectory, "FixtureM1Mod.dll"));
            _ = mod;
            Type type = target.GetType("FixtureM1Target.M1Targets")!;
            object instance = Activator.CreateInstance(type)!;
            MethodInfo convention = type.GetMethod("ConventionTarget", [typeof(int)])!;

            // Branch taken (value != 0): original returns value * 2, postfix adds 5.
            Assert.That(convention.Invoke(instance, [3]), Is.EqualTo(11));
            // Early return path (value == 0): returns 1, postfix adds 5.
            Assert.That(convention.Invoke(instance, [0]), Is.EqualTo(6));
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
    }

    /// <summary>
    /// Builds <c>M1Targets.ConventionTarget(int value)</c> whose <c>brtrue.s</c> jumps over the early
    /// <c>ret</c> and 122 bytes of padding: the original displacement is 124 bytes (valid short form),
    /// but a 5-byte postfix call inserted before the ret pushes the target to 129 bytes.
    /// </summary>
    private static void WriteTargetWithShortBranchOverflow(string path)
    {
        using AssemblyDefinition assembly = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("FixtureM1Target", new Version(1, 0, 0, 0)),
            "FixtureM1Target",
            ModuleKind.Dll);
        ModuleDefinition module = assembly.MainModule;
        var type = new TypeDefinition("FixtureM1Target", "M1Targets", Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
        var ctor = new MethodDefinition(".ctor", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.HideBySig | Mono.Cecil.MethodAttributes.SpecialName | Mono.Cecil.MethodAttributes.RTSpecialName, module.TypeSystem.Void);
        ILProcessor ctorIl = ctor.Body.GetILProcessor();
        ctorIl.Append(Instruction.Create(OpCodes.Ldarg_0));
        var objCtor = new MethodReference(".ctor", module.TypeSystem.Void, module.TypeSystem.Object) { HasThis = true };
        ctorIl.Append(Instruction.Create(OpCodes.Call, objCtor));
        ctorIl.Append(Instruction.Create(OpCodes.Ret));
        type.Methods.Add(ctor);
        var method = new MethodDefinition("ConventionTarget", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.HideBySig, module.TypeSystem.Int32);
        method.Parameters.Add(new ParameterDefinition("value", Mono.Cecil.ParameterAttributes.None, module.TypeSystem.Int32));

        Instruction target = Instruction.Create(OpCodes.Ldarg_1);
        ILProcessor il = method.Body.GetILProcessor();
        il.Append(Instruction.Create(OpCodes.Ldarg_1));
        il.Append(Instruction.Create(OpCodes.Brtrue_S, target));
        il.Append(Instruction.Create(OpCodes.Ldc_I4_1));
        il.Append(Instruction.Create(OpCodes.Ret));
        for (int i = 0; i < 61; i++)
        {
            il.Append(Instruction.Create(OpCodes.Ldc_I4_0));
            il.Append(Instruction.Create(OpCodes.Pop));
        }

        il.Append(target);
        il.Append(Instruction.Create(OpCodes.Ldc_I4_2));
        il.Append(Instruction.Create(OpCodes.Mul));
        il.Append(Instruction.Create(OpCodes.Ret));

        type.Methods.Add(method);
        module.Types.Add(type);
        assembly.Write(path);
    }

    private sealed class PatchedAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly Dictionary<string, Assembly> _assemblies = new(StringComparer.OrdinalIgnoreCase);

        public PatchedAssemblyLoadContext()
            : base(isCollectible: true)
        {
        }

        public Assembly LoadAssembly(string path)
        {
            var name = AssemblyName.GetAssemblyName(path).Name ?? throw new InvalidOperationException($"Assembly has no name: {path}");
            Assembly assembly = LoadFromStream(new MemoryStream(File.ReadAllBytes(path)));
            _assemblies[name] = assembly;
            return assembly;
        }

        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name is not null && _assemblies.TryGetValue(assemblyName.Name, out Assembly? assembly)
                ? assembly
                : null;
    }
}
