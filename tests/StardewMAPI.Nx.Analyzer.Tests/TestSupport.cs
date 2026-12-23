using System.Text;
using Mono.Cecil;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Tests;

internal static class TestSupport
{
    public static string RichFixturePath => typeof(global::TestModFixture.ModEntry).Assembly.Location;
    public static string CleanFixturePath => typeof(global::CleanModFixture.CleanModEntry).Assembly.Location;
    public static string WarnFixturePath => typeof(global::GateWarnFixture.ModEntry).Assembly.Location;
    public static string FailFixturePath => typeof(global::GateFailFixture.ModEntry).Assembly.Location;
    public static string PngFixturePath => typeof(global::PngModFixture.ModEntry).Assembly.Location;
    public static string EmitMetadataFixturePath => typeof(global::EmitMetadataFixture.ModEntry).Assembly.Location;
    public static string GenericApiFixturePath => typeof(global::GenericApiFixture.ModEntry).Assembly.Location;
    public static string DynamicHarmonyFixturePath => typeof(global::DynamicHarmonyFixture.ModEntry).Assembly.Location;
    public static string ContractsAssemblyPath => typeof(global::GateContracts.IExternalGateApi).Assembly.Location;

    public static string CopyDllToDirectory(string destinationDirectory, string sourceDllPath)
    {
        Directory.CreateDirectory(destinationDirectory);
        var fileName = Path.GetFileName(sourceDllPath);
        var destination = Path.Combine(destinationDirectory, fileName);
        File.Copy(sourceDllPath, destination, overwrite: true);
        return destination;
    }

    public static string CopyContractsToDirectory(string destinationDirectory) =>
        CopyDllToDirectory(destinationDirectory, ContractsAssemblyPath);

    public static string MutateCopy(
        TemporaryDirectory temp,
        string sourceDllPath,
        string directoryName,
        Action<AssemblyDefinition> mutate)
    {
        var directory = Path.Combine(temp.Path, directoryName);
        Directory.CreateDirectory(directory);
        var targetPath = Path.Combine(directory, Path.GetFileName(sourceDllPath));
        using var assembly = AssemblyDefinition.ReadAssembly(
            sourceDllPath,
            new ReaderParameters { InMemory = true, ReadSymbols = false });
        mutate(assembly);
        assembly.Write(targetPath);
        return targetPath;
    }

    public static string WriteManifest(string directory, string json)
    {
        Directory.CreateDirectory(directory);
        var manifestPath = Path.Combine(directory, "manifest.json");
        File.WriteAllText(manifestPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return manifestPath;
    }

    public static void SetTargetFramework(AssemblyDefinition assembly, string frameworkName)
    {
        var attribute = assembly.CustomAttributes
            .Concat(assembly.MainModule.CustomAttributes)
            .First(candidate => candidate.AttributeType.FullName == "System.Runtime.Versioning.TargetFrameworkAttribute");
        attribute.ConstructorArguments[0] = new CustomAttributeArgument(attribute.ConstructorArguments[0].Type, frameworkName);
    }

    public static void AddTargetPlatform(AssemblyDefinition assembly, string platformName)
    {
        var module = assembly.MainModule;
        var stringType = module.TypeSystem.String;
        var attributeType = new TypeReference(
            "System.Runtime.Versioning",
            "TargetPlatformAttribute",
            module,
            module.TypeSystem.CoreLibrary);
        var constructor = new MethodReference(".ctor", module.TypeSystem.Void, attributeType) { HasThis = true };
        constructor.Parameters.Add(new ParameterDefinition(stringType));
        var attribute = new CustomAttribute(constructor);
        attribute.ConstructorArguments.Add(new CustomAttributeArgument(stringType, platformName));
        assembly.CustomAttributes.Add(attribute);
    }

    public static void SetAssemblyReferenceVersion(AssemblyDefinition assembly, string assemblyName, Version version)
    {
        var reference = assembly.MainModule.AssemblyReferences
            .First(candidate => candidate.Name.Equals(assemblyName, StringComparison.OrdinalIgnoreCase));
        reference.Version = version;
    }

    public static void AddAssemblyReference(AssemblyDefinition assembly, string assemblyName)
    {
        assembly.MainModule.AssemblyReferences.Add(new AssemblyNameReference(assemblyName, new Version(1, 0, 0, 0)));
    }
}
