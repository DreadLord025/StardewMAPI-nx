using System.Globalization;
using System.Reflection;
using StardewMAPI.Nx.GamePatcher.Bcl;
using StardewMAPI.Nx.GamePatcher.Cli;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class SystemDiagnosticsProcessBclPatchTests
{
    private const string ProcessTypeName = "System.Diagnostics.Process";
    private const string StartInfoTypeName = "System.Diagnostics.ProcessStartInfo";

    [Fact]
    public void Apply_PatchesProcessPlaceholder_AndVerifyReReadsOutput()
    {
        using var workspace = new TestWorkspace();
        string input = CopyFixture(workspace);
        string inputHash = TestWorkspace.Sha256OfFile(input);
        string output = workspace.PathOf("out/System.Diagnostics.Process.dll");

        BclPatchReport report = SystemDiagnosticsProcessBclPatch.Apply(input, output);

        Assert.Empty(report.Errors);
        Assert.Equal(BclPatchStatus.Applied, report.Status);
        Assert.True(report.Verified);
        Assert.True(report.Succeeded);
        Assert.Equal(inputHash, TestWorkspace.Sha256OfFile(input));
        Assert.True(File.Exists(output));
        Assert.Equal(report.OutputSha256, TestWorkspace.Sha256OfFile(output));
        Assert.True(report.OutputSizeBytes > 0);
        Assert.Empty(SystemDiagnosticsProcessBclPatch.Verify(output));

        Assert.Contains(report.Changes, change => change.Method == "System.Diagnostics.Process::GetCurrentProcess" && change.Edit.Contains("s_currentProcess", StringComparison.Ordinal));
        Assert.Contains(report.Changes, change => change.Method == "System.Diagnostics.Process::get_WorkingSet64" && change.Edit.Contains("GC.GetTotalMemory(false)", StringComparison.Ordinal));
        Assert.Contains(report.Changes, change => change.Method == "System.Diagnostics.Process::get_PrivateMemorySize64" && change.Edit.Contains("GC.GetTotalMemory(false)", StringComparison.Ordinal));
        Assert.Contains(report.Changes, change => change.Method == "System.Diagnostics.Process::get_PriorityClass" && change.Edit.Contains("Normal (32)", StringComparison.Ordinal));
        Assert.Contains(report.Changes, change => change.Method == "System.Diagnostics.Process::Start" && change.Edit.Contains("Return false", StringComparison.Ordinal));
        Assert.Contains(report.Changes, change => change.Method == "System.Diagnostics.Process::Kill" && change.Edit.Contains("no-op", StringComparison.Ordinal));
        Assert.Contains(report.Changes, change => change.Method == "System.Diagnostics.ProcessStartInfo::.ctor()" && change.Edit.Contains("base Object constructor", StringComparison.Ordinal));
        Assert.Contains(report.Changes, change => change.Method == "System.Diagnostics.ProcessStartInfo::set_FileName" && change.Edit.Contains("no-op", StringComparison.Ordinal));

        // Type identity: assembly name, public type, base type and member signatures stay untouched.
        using (Mono.Cecil.AssemblyDefinition assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(output))
        {
            Mono.Cecil.TypeDefinition process = assembly.MainModule.GetType(ProcessTypeName);
            Assert.NotNull(process);
            Assert.True(process.IsPublic);
            Assert.Equal("System.ComponentModel.Component", process.BaseType.FullName);
            Assert.Equal("FixtureSystemDiagnosticsProcess", assembly.Name.Name);
            Mono.Cecil.MethodDefinition getCurrentProcess = process.Methods.Single(method => method.Name == "GetCurrentProcess");
            Assert.True(getCurrentProcess.IsStatic);
            Assert.Empty(getCurrentProcess.Parameters);
            Assert.Equal(ProcessTypeName, getCurrentProcess.ReturnType.FullName);
            Assert.NotNull(process.Fields.Single(field => field.Name == "s_currentProcess"));
            Assert.DoesNotContain(process.Methods, method => method.HasBody && method.Body.Instructions.Any(instruction =>
                instruction.OpCode.Code == Mono.Cecil.Cil.Code.Newobj
                && instruction.Operand is Mono.Cecil.MethodReference called
                && called.DeclaringType.FullName == "System.PlatformNotSupportedException"));
        }
    }

    [Fact]
    public void UnpatchedFixture_ThrowsPlatformNotSupported_PatchedFixtureWorksLikeInProcessShim()
    {
        using var workspace = new TestWorkspace();
        string input = CopyFixture(workspace);
        string output = workspace.PathOf("out/System.Diagnostics.Process.dll");
        BclPatchReport report = SystemDiagnosticsProcessBclPatch.Apply(input, output);
        Assert.Empty(report.Errors);

        using PatchedAssembly unpatched = PatchedAssembly.Load(input);
        TargetInvocationException unpatchedError = Assert.Throws<TargetInvocationException>(() =>
            PatchedAssembly.InvokeMethod(unpatched.Type(ProcessTypeName), "GetCurrentProcess", isStatic: true, instance: null, []));
        Assert.IsType<PlatformNotSupportedException>(unpatchedError.InnerException);
        TargetInvocationException unpatchedStartInfoError = Assert.Throws<TargetInvocationException>(() =>
            Activator.CreateInstance(unpatched.Type(StartInfoTypeName)));
        Assert.IsType<PlatformNotSupportedException>(unpatchedStartInfoError.InnerException);

        using PatchedAssembly patched = PatchedAssembly.Load(output);
        Type processType = patched.Type(ProcessTypeName);
        object first = PatchedAssembly.InvokeMethod(processType, "GetCurrentProcess", isStatic: true, instance: null, [])!;
        object second = PatchedAssembly.InvokeMethod(processType, "GetCurrentProcess", isStatic: true, instance: null, [])!;
        Assert.NotNull(first);
        Assert.Same(first, second);

        long workingSet = (long)GetProperty(first, "WorkingSet64")!;
        long privateMemory = (long)GetProperty(first, "PrivateMemorySize64")!;
        Assert.True(workingSet >= 0);
        Assert.True(privateMemory >= 0);
        Assert.Equal(IntPtr.Zero, (IntPtr)GetProperty(first, "Handle")!);
        Assert.Equal(IntPtr.Zero, (IntPtr)GetProperty(first, "ProcessorAffinity")!);
        Assert.Equal("Normal", GetProperty(first, "PriorityClass")!.ToString());
        Assert.Equal(32, Convert.ToInt32(GetProperty(first, "PriorityClass")!, CultureInfo.InvariantCulture));

        SetProperty(first, "PriorityClass", Enum.ToObject(patched.Type("System.Diagnostics.ProcessPriorityClass"), 0x80));
        SetProperty(first, "ProcessorAffinity", new IntPtr(7));
        SetProperty(first, "PriorityClass", Enum.ToObject(patched.Type("System.Diagnostics.ProcessPriorityClass"), 32));

        Assert.Equal(false, PatchedAssembly.InvokeMethod(processType, "Start", isStatic: false, instance: first, []));
        PatchedAssembly.InvokeMethod(processType, "Kill", isStatic: false, instance: first, []);
        PatchedAssembly.InvokeMethod(processType, "Kill", isStatic: false, instance: first, [true]);
        PatchedAssembly.InvokeMethod(processType, "WaitForExit", isStatic: false, instance: first, []);
        Assert.Equal(false, PatchedAssembly.InvokeMethod(processType, "WaitForExit", isStatic: false, instance: first, [10]));
        Assert.Equal(ProcessTypeName, PatchedAssembly.InvokeMethod(processType, "ToString", isStatic: false, instance: first, []));
        Assert.Null(GetProperty(first, "StandardOutput"));

        Type startInfoType = patched.Type(StartInfoTypeName);
        object startInfo = Activator.CreateInstance(startInfoType)!;
        startInfoType.GetProperty("FileName")!.SetValue(startInfo, "cmd.exe");
        startInfoType.GetProperty("UseShellExecute")!.SetValue(startInfo, false);
        Assert.Null(PatchedAssembly.InvokeMethod(processType, "Start", isStatic: true, instance: null, [startInfo]));
    }

    [Fact]
    public void Apply_Twice_SecondRunReportsAlreadyPatchedWithIdenticalBytes()
    {
        using var workspace = new TestWorkspace();
        string input = CopyFixture(workspace);
        string first = workspace.PathOf("out1/System.Diagnostics.Process.dll");
        string second = workspace.PathOf("out2/System.Diagnostics.Process.dll");

        BclPatchReport firstReport = SystemDiagnosticsProcessBclPatch.Apply(input, first);
        Assert.Equal(BclPatchStatus.Applied, firstReport.Status);
        BclPatchReport secondReport = SystemDiagnosticsProcessBclPatch.Apply(first, second);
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
        string missing = workspace.PathOf("missing/System.Diagnostics.Process.dll");
        BclPatchReport missingReport = SystemDiagnosticsProcessBclPatch.Apply(missing, workspace.PathOf("out/missing.dll"));
        Assert.Equal(BclPatchStatus.Failed, missingReport.Status);
        Assert.False(missingReport.Succeeded);
        Assert.Contains(missingReport.Errors, error => error.Contains("not found", StringComparison.Ordinal));
        Assert.False(File.Exists(workspace.PathOf("out/missing.dll")));

        string fixture = CopyFixture(workspace);
        BclPatchReport samePath = SystemDiagnosticsProcessBclPatch.Apply(fixture, fixture);
        Assert.Equal(BclPatchStatus.Failed, samePath.Status);
        Assert.Contains(samePath.Errors, error => error.Contains("must differ", StringComparison.Ordinal));

        string wrongInput = workspace.PathOf("wrong/System.Diagnostics.Process.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(wrongInput)!);
        File.Copy(TestWorkspace.FixtureAssemblyPath, wrongInput);
        string output = workspace.PathOf("out/wrong.dll");
        BclPatchReport wrongAssembly = SystemDiagnosticsProcessBclPatch.Apply(wrongInput, output);
        Assert.Equal(BclPatchStatus.Failed, wrongAssembly.Status);
        Assert.Contains(wrongAssembly.Errors, error => error.Contains(ProcessTypeName, StringComparison.Ordinal));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Cli_PatchBcl_DispatchesProcessFixtureAndPrintsSummary()
    {
        using var workspace = new TestWorkspace();
        string input = CopyFixture(workspace);
        string output = workspace.PathOf("out/System.Diagnostics.Process.dll");
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);

        int exitCode = CliApplication.Execute(["patch-bcl", "--input", input, "--output", output], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.Contains("Status: Applied, verified=True", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("GetCurrentProcess", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("WorkingSet64", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("Output:", stdout.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(output));
        Assert.Empty(SystemDiagnosticsProcessBclPatch.Verify(output));

        // The System.Private.Xml dispatch is unchanged.
        string xmlInput = workspace.PathOf("xml/System.Private.Xml.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(xmlInput)!);
        File.Copy(TestWorkspace.SystemPrivateXmlFixtureAssemblyPath, xmlInput);
        string xmlOutput = workspace.PathOf("xml-out/System.Private.Xml.dll");
        using var xmlOut = new StringWriter(CultureInfo.InvariantCulture);
        using var xmlErr = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, CliApplication.Execute(["patch-bcl", "--input", xmlInput, "--output", xmlOutput], xmlOut, xmlErr));
        Assert.Contains("WriteStructMethod", xmlOut.ToString(), StringComparison.Ordinal);
    }

    private static object? GetProperty(object instance, string name) =>
        instance.GetType().GetProperty(name)!.GetValue(instance);

    private static void SetProperty(object instance, string name, object? value) =>
        instance.GetType().GetProperty(name)!.SetValue(instance, value);

    private static string CopyFixture(TestWorkspace workspace)
    {
        string directory = workspace.PathOf("in");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, "System.Diagnostics.Process.dll");
        File.Copy(TestWorkspace.SystemDiagnosticsProcessFixtureAssemblyPath, target);
        return target;
    }
}
