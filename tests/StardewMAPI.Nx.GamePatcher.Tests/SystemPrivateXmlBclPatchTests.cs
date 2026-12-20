using System.Globalization;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.GamePatcher.Bcl;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class SystemPrivateXmlBclPatchTests
{
    [Fact]
    public void Apply_PatchesWriterAndReader_AndVerifyReReadsOutput()
    {
        using var workspace = new TestWorkspace();
        string input = CopyFixture(workspace);
        string inputHash = TestWorkspace.Sha256OfFile(input);
        string output = workspace.PathOf("out/System.Private.Xml.dll");

        BclPatchReport report = SystemPrivateXmlBclPatch.Apply(input, output);

        Assert.Empty(report.Errors);
        Assert.Equal(BclPatchStatus.Applied, report.Status);
        Assert.True(report.Verified);
        Assert.True(report.Succeeded);
        Assert.Equal(2, report.Changes.Count);
        Assert.Contains(report.Changes, change => change.Method == "System.Xml.Serialization.ReflectionXmlSerializationWriter::WriteStructMethod" && change.Detail.Contains("62 -> 60", StringComparison.Ordinal));
        Assert.Contains(report.Changes, change => change.Method == "System.Xml.Serialization.ReflectionXmlSerializationReader::AddObjectsIntoTargetCollection" && change.Edit.Contains("ResolveAddMethod", StringComparison.Ordinal));
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        Assert.True(File.Exists(output));
        Assert.Equal(report.OutputSha256, TestWorkspace.Sha256OfFile(output));
        Assert.True(report.OutputSizeBytes > 0);
        Assert.Empty(SystemPrivateXmlBclPatch.Verify(output));

        using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(output))
        {
            TypeDefinition writer = assembly.MainModule.GetType("System.Xml.Serialization.ReflectionXmlSerializationWriter");
            MethodDefinition writeStruct = writer.Methods.Single(method => method.Name == "WriteStructMethod");
            List<Instruction> flagLoads = writeStruct.Body.Instructions
                .Where(instruction => instruction.OpCode.Code == Code.Ldc_I4_S && (sbyte)instruction.Operand == 60)
                .ToList();
            Assert.NotEmpty(flagLoads);

            TypeDefinition reader = assembly.MainModule.GetType("System.Xml.Serialization.ReflectionXmlSerializationReader");
            MethodDefinition helper = reader.Methods.Single(method => method.Name == "ResolveAddMethod");
            Assert.True(helper.IsPrivate);
            Assert.True(helper.IsStatic);
            Assert.Equal(2, helper.Parameters.Count);
            Assert.Equal("System.Reflection.MethodInfo", helper.ReturnType.FullName);
            MethodDefinition addObjects = reader.Methods.Single(method => method.Name == "AddObjectsIntoTargetCollection");
            Assert.Contains(addObjects.Body.Instructions, instruction => instruction.Operand is MethodReference called && called.Name == "ResolveAddMethod");
        }
    }

    [Fact]
    public void UnpatchedFixture_ReproducesWriterNreAndReaderAmbiguousMatch_PatchedFixtureWorks()
    {
        using var workspace = new TestWorkspace();
        string input = CopyFixture(workspace);
        string output = workspace.PathOf("out/System.Private.Xml.dll");
        BclPatchReport report = SystemPrivateXmlBclPatch.Apply(input, output);
        Assert.Empty(report.Errors);

        using PatchedAssembly unpatched = PatchedAssembly.Load(input);
        using PatchedAssembly patched = PatchedAssembly.Load(output);

        foreach ((PatchedAssembly assembly, bool expectFixed) in new[] { (unpatched, false), (patched, true) })
        {
            // Writer: inherited public virtual ShouldSerializeValue on SerializeBase, runtime type SerializeDerived.
            object derived = assembly.CreateInstance("FixtureSystemPrivateXml.SerializeDerived");
            object mapping = assembly.CreateInstance("System.Xml.Serialization.MemberMapping");
            mapping.GetType().GetProperty("Name")!.SetValue(mapping, "Value");
            mapping.GetType().GetProperty("CheckShouldPersist")!.SetValue(mapping, true);
            Type writerType = assembly.Type("System.Xml.Serialization.ReflectionXmlSerializationWriter");
            if (expectFixed)
            {
                Assert.Equal(true, PatchedAssembly.InvokeMethod(writerType, "WriteStructMethod", isStatic: true, instance: null, [derived, mapping]));
            }
            else
            {
                TargetInvocationException exception = Assert.Throws<TargetInvocationException>(() =>
                    PatchedAssembly.InvokeMethod(writerType, "WriteStructMethod", isStatic: true, instance: null, [derived, mapping]));
                Assert.IsType<NullReferenceException>(exception.InnerException);
            }

            // Reader: MultiAddCollection exposes Add(int) and Add(string); reflection reader must pick Add(int) for an int item.
            object collection = assembly.CreateInstance("FixtureSystemPrivateXml.MultiAddCollection");
            Type collectionType = assembly.Type("FixtureSystemPrivateXml.MultiAddCollection");
            Type readerType = assembly.Type("System.Xml.Serialization.ReflectionXmlSerializationReader");
            var source = new List<object?> { 7 };
            if (expectFixed)
            {
                PatchedAssembly.InvokeMethod(readerType, "AddObjectsIntoTargetCollection", isStatic: true, instance: null, [collection, source, collectionType]);
                Assert.Equal(1, (int)collectionType.GetProperty("IntAdds")!.GetValue(collection)!);
                Assert.Equal(0, (int)collectionType.GetProperty("StringAdds")!.GetValue(collection)!);

                // Empty source: resolves a fallback single-parameter Add but never invokes it.
                PatchedAssembly.InvokeMethod(readerType, "AddObjectsIntoTargetCollection", isStatic: true, instance: null, [collection, new List<object?>(), collectionType]);
                Assert.Equal(1, (int)collectionType.GetProperty("IntAdds")!.GetValue(collection)!);
            }
            else
            {
                TargetInvocationException exception = Assert.Throws<TargetInvocationException>(() =>
                    PatchedAssembly.InvokeMethod(readerType, "AddObjectsIntoTargetCollection", isStatic: true, instance: null, [collection, source, collectionType]));
                Assert.IsType<AmbiguousMatchException>(exception.InnerException);
            }
        }
    }

    [Fact]
    public void Apply_Twice_SecondRunReportsAlreadyPatchedWithIdenticalBytes()
    {
        using var workspace = new TestWorkspace();
        string input = CopyFixture(workspace);
        string first = workspace.PathOf("out1/System.Private.Xml.dll");
        string second = workspace.PathOf("out2/System.Private.Xml.dll");

        BclPatchReport firstReport = SystemPrivateXmlBclPatch.Apply(input, first);
        Assert.Equal(BclPatchStatus.Applied, firstReport.Status);
        BclPatchReport secondReport = SystemPrivateXmlBclPatch.Apply(first, second);
        Assert.True(secondReport.Succeeded);
        Assert.Equal(BclPatchStatus.AlreadyPatched, secondReport.Status);
        Assert.True(secondReport.Verified);
        Assert.Empty(secondReport.Changes);
        Assert.Equal(firstReport.OutputSha256, secondReport.OutputSha256);
        Assert.Equal(firstReport.OutputSha256, TestWorkspace.Sha256OfFile(second));
    }

    [Fact]
    public void Apply_InvalidInputs_ReturnsFailedWithoutWritingOutput()
    {
        using var workspace = new TestWorkspace();
        string missing = workspace.PathOf("missing/System.Private.Xml.dll");
        BclPatchReport missingReport = SystemPrivateXmlBclPatch.Apply(missing, workspace.PathOf("out/missing.dll"));
        Assert.Equal(BclPatchStatus.Failed, missingReport.Status);
        Assert.False(missingReport.Succeeded);
        Assert.Contains(missingReport.Errors, error => error.Contains("not found", StringComparison.Ordinal));
        Assert.False(File.Exists(workspace.PathOf("out/missing.dll")));

        string fixture = CopyFixture(workspace);
        BclPatchReport samePath = SystemPrivateXmlBclPatch.Apply(fixture, fixture);
        Assert.Equal(BclPatchStatus.Failed, samePath.Status);
        Assert.Contains(samePath.Errors, error => error.Contains("must differ", StringComparison.Ordinal));

        string output = workspace.PathOf("out/wrong.dll");
        BclPatchReport wrongAssembly = SystemPrivateXmlBclPatch.Apply(TestWorkspace.FixtureAssemblyPath, output);
        Assert.Equal(BclPatchStatus.Failed, wrongAssembly.Status);
        Assert.Contains(wrongAssembly.Errors, error => error.Contains("ReflectionXmlSerializationWriter", StringComparison.Ordinal));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Cli_PatchBcl_PatchesFixtureAndPrintsSummary()
    {
        using var workspace = new TestWorkspace();
        string input = CopyFixture(workspace);
        string output = workspace.PathOf("out/System.Private.Xml.dll");
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);

        int exitCode = CliApplication.Execute(["patch-bcl", "--input", input, "--output", output], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.Contains("Status: Applied, verified=True", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("WriteStructMethod", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("ResolveAddMethod", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("Output:", stdout.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(output));

        using var missingOut = new StringWriter(CultureInfo.InvariantCulture);
        using var missingErr = new StringWriter(CultureInfo.InvariantCulture);
        int usageExit = CliApplication.Execute(["patch-bcl", "--input", input], missingOut, missingErr);
        Assert.Equal(2, usageExit);
        Assert.Contains("--output", missingErr.ToString(), StringComparison.Ordinal);
    }

    private static string CopyFixture(TestWorkspace workspace)
    {
        string directory = workspace.PathOf("in");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, "System.Private.Xml.dll");
        File.Copy(TestWorkspace.SystemPrivateXmlFixtureAssemblyPath, target);
        return target;
    }
}
