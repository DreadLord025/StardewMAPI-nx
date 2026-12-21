using System.Collections;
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
    private const string ReaderTypeName = "System.Xml.Serialization.ReflectionXmlSerializationReader";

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
        Assert.Equal(4, report.Changes.Count);
        Assert.Contains(report.Changes, change => change.Method == "System.Xml.Serialization.ReflectionXmlSerializationWriter::WriteStructMethod" && change.Detail.Contains("62 -> 60", StringComparison.Ordinal));
        Assert.Contains(report.Changes, change => change.Method == "System.Xml.Serialization.ReflectionXmlSerializationReader::AddObjectsIntoTargetCollection" && change.Edit.Contains("ResolveAddMethod", StringComparison.Ordinal));
        Assert.Contains(report.Changes, change => change.Method == "System.Xml.Serialization.ReflectionXmlSerializationReader::WriteLiteralStructMethod" && change.Edit.Contains("ResolveAddMethod(mapping.TypeDesc.Type)", StringComparison.Ordinal));
        Assert.Contains(report.Changes, change => change.Method == "System.Xml.Serialization.ReflectionXmlSerializationReader::WriteLiteralStructMethod" && change.Edit.Contains("GetExistingCollection", StringComparison.Ordinal) && change.Edit.Contains("IsReadOnlyPropertyMember", StringComparison.Ordinal));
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

            TypeDefinition reader = assembly.MainModule.GetType(ReaderTypeName);
            List<MethodDefinition> resolveHelpers = reader.Methods.Where(method => method.Name == "ResolveAddMethod").ToList();
            Assert.True(resolveHelpers.Count == 2, "expected the two ResolveAddMethod overloads");
            foreach (MethodDefinition helper in resolveHelpers)
            {
                Assert.True(helper.IsPrivate);
                Assert.True(helper.IsStatic);
                Assert.Equal("System.Reflection.MethodInfo", helper.ReturnType.FullName);
            }

            Assert.Equal(2, resolveHelpers.Single(method => method.Parameters.Count == 2).Parameters.Count());
            Assert.Single(resolveHelpers.Single(method => method.Parameters.Count == 1).Parameters);

            MethodDefinition existing = reader.Methods.Single(method => method.Name == "GetExistingCollection");
            Assert.True(existing.IsPrivate);
            Assert.True(existing.IsStatic);
            Assert.Equal("System.Object", existing.ReturnType.FullName);
            Assert.Equal(3, existing.Parameters.Count);

            MethodDefinition readOnly = reader.Methods.Single(method => method.Name == "IsReadOnlyPropertyMember");
            Assert.True(readOnly.IsPrivate);
            Assert.True(readOnly.IsStatic);
            Assert.Equal("System.Boolean", readOnly.ReturnType.FullName);
            Assert.Single(readOnly.Parameters);

            MethodDefinition addObjects = reader.Methods.Single(method => method.Name == "AddObjectsIntoTargetCollection");
            Assert.Contains(addObjects.Body.Instructions, instruction => instruction.Operand is MethodReference called && called.Name == "ResolveAddMethod" && called.Parameters.Count == 2);

            MethodDefinition writeLiteral = reader.Methods.Single(method => method.Name == "WriteLiteralStructMethod");
            Assert.Contains(writeLiteral.Body.Instructions, instruction => instruction.Operand is MethodReference called && called.Name == "ResolveAddMethod" && called.Parameters.Count == 1);
            Assert.Contains(writeLiteral.Body.Instructions, instruction => instruction.Operand is MethodReference called && called.Name == "GetExistingCollection" && called.Parameters.Count == 3);
            Assert.Contains(writeLiteral.Body.Instructions, instruction => instruction.Operand is MethodReference called && called.Name == "IsReadOnlyPropertyMember" && called.Parameters.Count == 1);
            Assert.DoesNotContain(writeLiteral.Body.Instructions, instruction =>
                instruction.OpCode.Code == Code.Ldstr && (string?)instruction.Operand == "Add");
            // The inserted sequences grow the method: no short branch may remain to overflow its sbyte offset.
            Assert.DoesNotContain(writeLiteral.Body.Instructions, instruction => instruction.OpCode.Code is Code.Br_S or Code.Brfalse_S or Code.Brtrue_S or Code.Bgt_S or Code.Blt_S or Code.Bge_S or Code.Ble_S or Code.Beq_S or Code.Bne_Un_S);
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
            Type readerType = assembly.Type(ReaderTypeName);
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
    public void WriteLiteralStructMethod_UnpatchedFailsOnGetOnlyAndNoDefaultCtorCollections_PatchedAddsIntoExistingInstance()
    {
        using var workspace = new TestWorkspace();
        string input = CopyFixture(workspace);
        string output = workspace.PathOf("out/System.Private.Xml.dll");
        BclPatchReport report = SystemPrivateXmlBclPatch.Apply(input, output);
        Assert.Empty(report.Errors);

        using PatchedAssembly unpatched = PatchedAssembly.Load(input);
        using PatchedAssembly patched = PatchedAssembly.Load(output);

        // WriteLiteralStructMethod's add-only read-only property lookup (mapping.TypeDesc.Type.GetMethod("Add"), the
        // Stardew Farm.Animals / NetDictionary shape): unpatched throws AmbiguousMatchException on overloaded Add methods;
        // patched resolves the single-parameter Add through ResolveAddMethod(Type) and adds the item to the existing collection.
        object unpatchedAddOnlyOwner = unpatched.CreateInstance("FixtureSystemPrivateXml.AddOnlyOwner");
        Type unpatchedReader = unpatched.Type(ReaderTypeName);
        TargetInvocationException addLookupFailure = Assert.Throws<TargetInvocationException>(() =>
            PatchedAssembly.InvokeMethod(unpatchedReader, "WriteLiteralStructMethod", isStatic: true, instance: null, [unpatchedAddOnlyOwner, "Items", 5, true]));
        Assert.IsType<AmbiguousMatchException>(addLookupFailure.InnerException);

        object patchedAddOnlyOwner = patched.CreateInstance("FixtureSystemPrivateXml.AddOnlyOwner");
        Type patchedReader = patched.Type(ReaderTypeName);
        PatchedAssembly.InvokeMethod(patchedReader, "WriteLiteralStructMethod", isStatic: true, instance: null, [patchedAddOnlyOwner, "Items", 5, true]);
        object patchedAddOnlyItems = GetProperty(patchedAddOnlyOwner, "Items")!;
        Assert.Equal(1, (int)patchedAddOnlyItems.GetType().GetProperty("IntAdds")!.GetValue(patchedAddOnlyItems)!);
        Assert.Equal(0, (int)patchedAddOnlyItems.GetType().GetProperty("StringAdds")!.GetValue(patchedAddOnlyItems)!);

        // Unpatched: a get-only collection property (museumPieces shape) is materialized into a fresh collection and
        // then assigned through PropertyInfo.SetValue, which throws for a property without a setter.
        object unpatchedOwner = unpatched.CreateInstance("FixtureSystemPrivateXml.ReadOnlyCollectionOwner");
        TargetInvocationException readOnlyFailure = Assert.Throws<TargetInvocationException>(() =>
            PatchedAssembly.InvokeMethod(unpatchedReader, "WriteLiteralStructMethod", isStatic: true, instance: null, [unpatchedOwner, "ReadOnlyItems", NewEntry(unpatched), false]));
        Assert.IsType<ArgumentException>(readOnlyFailure.InnerException);
        Assert.Contains("set method", readOnlyFailure.InnerException.Message, StringComparison.OrdinalIgnoreCase);

        // Unpatched: a collection type without a parameterless constructor (OverlaidDictionary shape) cannot be created.
        object unpatchedSealedOwner = unpatched.CreateInstance("FixtureSystemPrivateXml.ReadOnlyCollectionOwner");
        TargetInvocationException noCtorFailure = Assert.Throws<TargetInvocationException>(() =>
            PatchedAssembly.InvokeMethod(unpatchedReader, "WriteLiteralStructMethod", isStatic: true, instance: null, [unpatchedSealedOwner, "SealedItems", NewEntry(unpatched), false]));
        Assert.IsType<MissingMethodException>(noCtorFailure.InnerException);

        // Patched: both members add into the instance created by the owner's constructor and the setter call is skipped.
        object patchedOwner = patched.CreateInstance("FixtureSystemPrivateXml.ReadOnlyCollectionOwner");
        object patchedReadOnlyEntry = NewEntry(patched);
        PatchedAssembly.InvokeMethod(patchedReader, "WriteLiteralStructMethod", isStatic: true, instance: null, [patchedOwner, "ReadOnlyItems", patchedReadOnlyEntry, false]);
        object readOnlyItems = GetProperty(patchedOwner, "ReadOnlyItems")!;
        Assert.Single(Entries(readOnlyItems));
        Assert.Same(patchedReadOnlyEntry, Entries(readOnlyItems)[0]);

        object patchedSealedEntry = NewEntry(patched);
        PatchedAssembly.InvokeMethod(patchedReader, "WriteLiteralStructMethod", isStatic: true, instance: null, [patchedOwner, "SealedItems", patchedSealedEntry, false]);
        object sealedItems = GetProperty(patchedOwner, "SealedItems")!;
        Assert.Single(Entries(sealedItems));
        Assert.Same(patchedSealedEntry, Entries(sealedItems)[0]);
        Assert.Same(patchedOwner, GetProperty(sealedItems, "Owner"));

        // Patched: an ordinary settable collection property keeps the original create-a-fresh-collection behaviour.
        object patchedWritableEntry = NewEntry(patched);
        PatchedAssembly.InvokeMethod(patchedReader, "WriteLiteralStructMethod", isStatic: true, instance: null, [patchedOwner, "WritableItems", patchedWritableEntry, false]);
        object writableItems = GetProperty(patchedOwner, "WritableItems")!;
        Assert.Single(Entries(writableItems));
        Assert.Same(patchedWritableEntry, Entries(writableItems)[0]);
        Assert.Single(Entries(readOnlyItems));
        Assert.Single(Entries(sealedItems));

        // Helper behaviour on the patched assembly.
        object owner = patched.CreateInstance("FixtureSystemPrivateXml.ReadOnlyCollectionOwner");
        Type ownerType = owner.GetType();
        PropertyInfo readOnlyProperty = ownerType.GetProperty("ReadOnlyItems")!;
        PropertyInfo writableProperty = ownerType.GetProperty("WritableItems")!;
        FieldInfo field = ownerType.GetField("ReadOnlyItems") ?? ownerType.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)[0];
        Assert.Equal(true, PatchedAssembly.InvokeMethod(patchedReader, "IsReadOnlyPropertyMember", isStatic: true, instance: null, [readOnlyProperty]));
        Assert.Equal(false, PatchedAssembly.InvokeMethod(patchedReader, "IsReadOnlyPropertyMember", isStatic: true, instance: null, [writableProperty]));
        Assert.Equal(false, PatchedAssembly.InvokeMethod(patchedReader, "IsReadOnlyPropertyMember", isStatic: true, instance: null, [field]));
        Assert.Same(GetProperty(owner, "ReadOnlyItems"), PatchedAssembly.InvokeMethod(patchedReader, "GetExistingCollection", isStatic: true, instance: null, [owner, readOnlyProperty, readOnlyProperty.PropertyType]));
        Assert.Same(GetProperty(owner, "SealedItems"), PatchedAssembly.InvokeMethod(patchedReader, "GetExistingCollection", isStatic: true, instance: null, [owner, ownerType.GetProperty("SealedItems")!, ownerType.GetProperty("SealedItems")!.PropertyType]));
        Assert.Null(PatchedAssembly.InvokeMethod(patchedReader, "GetExistingCollection", isStatic: true, instance: null, [owner, writableProperty, writableProperty.PropertyType]));
        Assert.NotNull(PatchedAssembly.InvokeMethod(patchedReader, "ResolveAddMethod", isStatic: true, instance: null, [patched.Type("FixtureSystemPrivateXml.MultiAddCollection")]));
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
        Assert.Contains("GetExistingCollection", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("IsReadOnlyPropertyMember", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("Output:", stdout.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(output));

        using var missingOut = new StringWriter(CultureInfo.InvariantCulture);
        using var missingErr = new StringWriter(CultureInfo.InvariantCulture);
        int usageExit = CliApplication.Execute(["patch-bcl", "--input", input], missingOut, missingErr);
        Assert.Equal(2, usageExit);
        Assert.Contains("--output", missingErr.ToString(), StringComparison.Ordinal);
    }

    private static object NewEntry(PatchedAssembly assembly)
    {
        object entry = assembly.CreateInstance("FixtureSystemPrivateXml.CollectionEntry");
        entry.GetType().GetProperty("Key")!.SetValue(entry, 7);
        entry.GetType().GetProperty("Value")!.SetValue(entry, "value");
        return entry;
    }

    private static object? GetProperty(object instance, string name) =>
        instance.GetType().GetProperty(name)!.GetValue(instance);

    private static IList Entries(object collection) => (IList)GetProperty(collection, "Entries")!;

    private static string CopyFixture(TestWorkspace workspace)
    {
        string directory = workspace.PathOf("in");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, "System.Private.Xml.dll");
        File.Copy(TestWorkspace.SystemPrivateXmlFixtureAssemblyPath, target);
        return target;
    }
}
