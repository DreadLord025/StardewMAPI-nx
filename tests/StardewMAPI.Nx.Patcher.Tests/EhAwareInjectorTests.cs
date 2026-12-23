using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>
/// Tests for the EH-aware injector (targets that already have exception handlers: try/catch, try/finally,
/// nested handlers, filters, multiple sequential try regions): prefix/postfix/finalizer injection must
/// keep the original handler table valid, pass IlVerifier and execute correctly.
/// </summary>
[TestFixture]
public sealed class EhAwareInjectorTests
{
    private sealed class EhApplyResult : IDisposable
    {
        public required PatchApplicationReport Report { get; init; }

        public required string Workspace { get; init; }

        public required string OutputDirectory { get; init; }

        public required string OutputAssemblyPath { get; init; }

        public void Dispose() => TestPaths.TryDeleteDirectory(Workspace);
    }

    private static string FixtureModEhAssembly => Path.Combine(AppContext.BaseDirectory, "FixtureEhMod.dll");

    private static string FixtureEhTargetAssembly => Path.Combine(AppContext.BaseDirectory, "FixtureEhTarget.dll");

    private static EhApplyResult ApplyFixture()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        string targetDirectory = Path.Combine(workspace, "target");
        Directory.CreateDirectory(targetDirectory);
        File.Copy(FixtureEhTargetAssembly, Path.Combine(targetDirectory, "FixtureEhTarget.dll"));
        string outputDirectory = Path.Combine(workspace, "out");

        var report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [FixtureModEhAssembly],
            TargetDirectories = [targetDirectory],
            OutputDirectory = outputDirectory,
        });

        return new EhApplyResult
        {
            Report = report,
            Workspace = workspace,
            OutputDirectory = outputDirectory,
            OutputAssemblyPath = Path.Combine(outputDirectory, "FixtureEhTarget.dll"),
        };
    }

    [Test]
    public void Apply_EhTargets_AllPatchesApplyAndPatchedIlVerifies()
    {
        using var fixture = ApplyFixture();
        var report = fixture.Report;

        Assert.That(report.Errors, Is.Empty);
        Assert.That(report.Skipped, Is.Empty);
        Assert.That(report.Unsupported, Is.Empty);
        Assert.That(report.Applied, Has.Count.EqualTo(14));
        Assert.That(report.TargetAssembliesWritten, Is.EqualTo(new[] { Path.GetFullPath(fixture.OutputAssemblyPath) }));

        using var assembly = AssemblyDefinition.ReadAssembly(fixture.OutputAssemblyPath);
        var targets = assembly.MainModule.GetType("FixtureEhTarget.EhTargets")!;
        foreach (MethodDefinition method in targets.Methods.Where(m => m.HasBody))
        {
            Assert.That(StardewMAPI.Nx.CecilIl.IlVerifier.Verify(method), Is.Empty, $"IL verification failed for {method.Name}");
        }

        // NestedTarget: existing inner Finally + existing Catch(ArgumentException), then the appended outer
        // finalizer Catch(System.Exception) whose try starts at a fresh nop at index 0.
        var nested = GetMethod(assembly.MainModule, "NestedTarget");
        var nestedHandlers = nested.Body.ExceptionHandlers;
        Assert.That(nestedHandlers, Has.Count.EqualTo(3));
        Assert.That(nestedHandlers[0].HandlerType, Is.EqualTo(ExceptionHandlerType.Finally));
        Assert.That(nestedHandlers[1].HandlerType, Is.EqualTo(ExceptionHandlerType.Catch));
        Assert.That(nestedHandlers[1].CatchType?.FullName, Is.EqualTo("System.ArgumentException"));
        Assert.That(nestedHandlers[2].HandlerType, Is.EqualTo(ExceptionHandlerType.Catch));
        Assert.That(nestedHandlers[2].CatchType?.FullName, Is.EqualTo("System.Exception"));
        Assert.That(nestedHandlers[2].TryStart, Is.SameAs(nested.Body.Instructions[0]));
        Assert.That(nested.Body.Instructions[0].OpCode.Code, Is.EqualTo(Code.Nop));

        var index = IndexOf(nested);
        Assert.That(index[nestedHandlers[2].TryEnd!], Is.EqualTo(index[nestedHandlers[2].HandlerStart]));
        Assert.That(index[nestedHandlers[2].HandlerEnd!], Is.EqualTo(index[nestedHandlers[2].TryEnd!] + 2)); // stloc; leave

        // FilterTarget: the filter clause survives unchanged (FilterStart/HandlerStart) and the postfix is
        // injected once at the shared epilogue.
        var filter = GetMethod(assembly.MainModule, "FilterTarget");
        var filterHandler = filter.Body.ExceptionHandlers.Single(h => h.HandlerType == ExceptionHandlerType.Filter);
        Assert.That(filterHandler.FilterStart, Is.Not.Null);
        Assert.That(filterHandler.HandlerStart, Is.Not.Null);
        Assert.That(CountCalls(filter, "FixtureEhMod.FilterTargetPostfix", "Postfix"), Is.EqualTo(1));

        // PlainTwoTryTarget: two sequential finally clauses keep their order.
        var twoTry = GetMethod(assembly.MainModule, "PlainTwoTryTarget");
        Assert.That(twoTry.Body.ExceptionHandlers, Has.Count.EqualTo(2));
        Assert.That(twoTry.Body.ExceptionHandlers.All(h => h.HandlerType == ExceptionHandlerType.Finally), Is.True);
        var twoTryIndex = IndexOf(twoTry);
        Assert.That(twoTryIndex[twoTry.Body.ExceptionHandlers[0].TryStart!], Is.LessThan(twoTryIndex[twoTry.Body.ExceptionHandlers[1].TryStart!]));
    }

    [Test]
    public void Apply_EhTargets_PatchedAssemblyExecutesViaReflection()
    {
        using var fixture = ApplyFixture();
        Assert.That(fixture.Report.Errors, Is.Empty);

        string modCopy = Path.Combine(fixture.OutputDirectory, "FixtureEhMod.dll");
        File.Copy(FixtureModEhAssembly, modCopy, overwrite: true);

        var loadContext = new TestLoadContext();
        try
        {
            var targetAssembly = loadContext.LoadAssembly(fixture.OutputAssemblyPath);
            var modAssembly = loadContext.LoadAssembly(modCopy);
            var targetsType = targetAssembly.GetType("FixtureEhTarget.EhTargets", throwOnError: true)!;
            var instance = Activator.CreateInstance(targetsType)!;

            int Invoke(string name, params object[] args)
            {
                object? result = targetsType.GetMethod(name, args.Select(a => a.GetType()).ToArray())!.Invoke(instance, args);
                return (int)result!;
            }

            // try/catch with return paths from try and catch.
            Assert.That(Invoke("CatchTarget", 5), Is.EqualTo(11)); // 5*2 + postfix(1)
            Assert.That(Invoke("CatchTarget", 0), Is.EqualTo(0)); // catch(-1) + postfix(1)

            // try/finally from a loop.
            Assert.That(Invoke("FinallyTarget", 4), Is.EqualTo(107)); // 0+1+2+3 + bias(1) + postfix(100)

            // nested try/finally inside try/catch with postfix + void finalizer.
            Assert.That(Invoke("NestedTarget", 5), Is.EqualTo(16)); // 15 + 1
            Assert.That(Invoke("NestedTarget", -1), Is.EqualTo(-4)); // -5 + 1

            // bool prefix skip path + postfix on an EH target: postfix runs on the skip path too.
            Assert.That(Invoke("BranchInTryTarget", 10), Is.EqualTo(31)); // 30 + 1
            Assert.That(Invoke("BranchInTryTarget", -5), Is.EqualTo(0)); // -1 + 1
            Assert.That(Invoke("BranchInTryTarget", 100), Is.EqualTo(1000)); // prefix skip: 999 + 1

            // loop inside try with void prefix + postfix.
            Assert.That(Invoke("LoopInTryTarget", 4), Is.EqualTo(1006)); // 6 + 1000
            Assert.That(Invoke("LoopInTryTarget", 0), Is.EqualTo(1000));
            var prefixType = modAssembly.GetType("FixtureEhMod.LoopInTryPrefix", throwOnError: true)!;
            Assert.That(prefixType.GetProperty("PrefixCalls")!.GetValue(null), Is.EqualTo(2));

            // two sequential try/finally clauses.
            Assert.That(Invoke("PlainTwoTryTarget", 5), Is.EqualTo(116)); // (6 + 10) + 100

            // finalizer returning a replacement exception; normal path returns the original result.
            var wrapped = Assert.Throws<TargetInvocationException>(() => Invoke("ThrowTarget", 1));
            Assert.That(wrapped!.InnerException, Is.InstanceOf<InvalidOperationException>());
            Assert.That(wrapped.InnerException!.Message, Is.EqualTo("wrapped:x:1"));
            Assert.That(Invoke("ThrowTarget", 0), Is.EqualTo(1));

            // filter clause survives: matching filter path returns -9, postfix adds 1.
            Assert.That(Invoke("FilterTarget", 0), Is.EqualTo(-8));
            Assert.That(Invoke("FilterTarget", 3), Is.EqualTo(4));

            // bool prefix + postfix + void finalizer on one try/finally target. A plain void finalizer
            // runs cleanup but does not swallow the original exception (Harmony semantics).
            var comboFinalizerType = modAssembly.GetType("FixtureEhMod.ComboFinalizer", throwOnError: true)!;
            Assert.That(Invoke("ComboTarget", 5), Is.EqualTo(11)); // 10 + 1
            Assert.That(Invoke("ComboTarget", 100), Is.EqualTo(8)); // prefix skip: 7 + postfix 1 (inside the wrapper try)
            var unswallowed = Assert.Throws<TargetInvocationException>(() => Invoke("ComboTarget", -1));
            Assert.That(unswallowed!.InnerException, Is.InstanceOf<InvalidOperationException>());
            Assert.That(comboFinalizerType.GetProperty("FinalizerCalls")!.GetValue(null), Is.EqualTo(3));
        }
        finally
        {
            loadContext.Unload();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    [Test]
    public void Apply_EhTargets_ReportSerializesAndRoundTrips()
    {
        using var fixture = ApplyFixture();
        string json = PatcherJson.Serialize(fixture.Report);
        var roundTripped = PatcherJson.Deserialize<PatchApplicationReport>(json);
        Assert.That(roundTripped, Is.Not.Null);
        Assert.That(roundTripped!.AppliedCount, Is.EqualTo(14));
        Assert.That(roundTripped.UnsupportedCount, Is.EqualTo(0));
    }

    private static MethodDefinition GetMethod(ModuleDefinition module, string methodName)
    {
        var type = module.GetType("FixtureEhTarget.EhTargets")!;
        return type.Methods.Single(m => m.Name == methodName);
    }

    private static Dictionary<Instruction, int> IndexOf(MethodDefinition method)
    {
        var index = new Dictionary<Instruction, int>();
        for (int i = 0; i < method.Body.Instructions.Count; i++)
        {
            index[method.Body.Instructions[i]] = i;
        }

        return index;
    }

    private static int CountCalls(MethodDefinition method, string declaringTypeName, string methodName) =>
        method.Body.Instructions.Count(i =>
            i.OpCode.Code == Code.Call &&
            i.Operand is MethodReference mr &&
            mr.DeclaringType.FullName == declaringTypeName &&
            mr.Name == methodName);
}
