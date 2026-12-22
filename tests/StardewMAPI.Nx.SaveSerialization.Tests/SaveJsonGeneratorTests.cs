using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace StardewMAPI.Nx.SaveSerialization.Tests;

/// <summary>
/// Generator scaling/duplicate-handling regression tests for 40-100 mod sets:
/// synthetic game + mod assemblies are built with Cecil (no game files needed).
/// </summary>
public sealed class SaveJsonGeneratorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sj-gen-tests-" + Guid.NewGuid().ToString("N"));

    public SaveJsonGeneratorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string PathOf(string name) => Path.Combine(_root, name);

    // --- synthetic assembly builder -------------------------------------------------------------

    private static TypeReference ExtRef(ModuleDefinition module, string ns, string name, string scopeAssembly)
    {
        var scope = new AssemblyNameReference(scopeAssembly, new Version(1, 0, 0, 0));
        return new TypeReference(ns, name, module, scope);
    }

    private static void AddCtor(TypeDefinition type)
    {
        var module = type.Module;
        var ctor = new MethodDefinition(".ctor", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            module.TypeSystem.Void);
        ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        type.Methods.Add(ctor);
    }

    private static TypeDefinition AddClass(ModuleDefinition module, string ns, string name, TypeReference? baseType = null, bool isAbstract = false, bool isPublic = true)
    {
        var attrs = (isPublic ? TypeAttributes.Public : TypeAttributes.NotPublic) | TypeAttributes.Class
            | (isAbstract ? TypeAttributes.Abstract : TypeAttributes.AutoLayout);
        if (!isAbstract) attrs |= TypeAttributes.BeforeFieldInit;
        var type = new TypeDefinition(ns, name, attrs, module.TypeSystem.Object);
        if (baseType is not null) type.BaseType = baseType;
        module.Types.Add(type);
        if (!isAbstract) AddCtor(type);
        return type;
    }

    private static void AddIntField(TypeDefinition type, string name, bool isPublic = true)
    {
        var field = new FieldDefinition(name, (isPublic ? FieldAttributes.Public : FieldAttributes.Private) | FieldAttributes.HasDefault, type.Module.TypeSystem.Int32);
        field.Constant = 0;
        type.Fields.Add(field);
    }

    private static void Save(AssemblyDefinition assembly, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        assembly.Write(path);
        assembly.Dispose();
    }

    /// <summary>Game.dll: Game.SaveGame { public Game.Item Item; } and Game.Item { public int Id; }.</summary>
    private string CreateGame(string fileName = "Game.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("Game", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var item = AddClass(module, "Game", "Item");
        AddIntField(item, "Id");
        var save = AddClass(module, "Game", "SaveGame");
        var field = new FieldDefinition("Item", FieldAttributes.Public, item);
        save.Fields.Add(field);
        Save(asm, path);
        return path;
    }

    /// <summary>Mod assembly derived from Game.Item (optionally with a distinct assembly name and type name).</summary>
    private string CreateMod(string fileName, string assemblyName, string ns, string typeName, string? duplicatePublicTypeOf = null, string? extraType = null)
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(assemblyName, new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "Game", "Item", "Game");
        var type = AddClass(module, ns, typeName, gameItem);
        AddIntField(type, "Extra");
        if (duplicatePublicTypeOf is not null)
        {
            // Same full name as another mod's type: AddClass would duplicate ns/name; rename after creation.
            type.Name = duplicatePublicTypeOf;
        }

        if (extraType is not null)
        {
            var other = AddClass(module, ns, extraType, gameItem);
            AddIntField(other, "Other");
        }

        Save(asm, path);
        return path;
    }

    private string CreateDeepMod(string fileName = "ModDeep.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModDeep", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "Game", "Item", "Game");
        var mid = AddClass(module, "ModDeep", "MidItem", gameItem, isAbstract: true);
        var leaf = AddClass(module, "ModDeep", "LeafItem", mid);
        AddIntField(leaf, "Depth");
        Save(asm, path);
        return path;
    }

    private string CreateCompilerAttributeAssembly(string fileName, string assemblyName, string embeddedTypeName = "EmbeddedAttribute")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(assemblyName, new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var attr = new TypeDefinition("Microsoft.CodeAnalysis", embeddedTypeName, TypeAttributes.NotPublic | TypeAttributes.Class | TypeAttributes.Sealed, module.TypeSystem.Object);
        module.Types.Add(attr);
        AddCtor(attr);
        Save(asm, path);
        return path;
    }

    // --- tests -----------------------------------------------------------------------------------

    private SaveSerializationGenerationResult Generate(params string[] modPaths)
    {
        return SaveJsonGenerator.Generate(new SaveSerializationGenerationOptions
        {
            GameAssemblyPath = CreateGame(),
            ModAssemblyPaths = modPaths,
            ReferenceDirectories = [],
            OutputDirectory = PathOf("out-" + Guid.NewGuid().ToString("N")),
            RootTypeName = "Game.SaveGame",
            TargetFramework = "net9.0",
        });
    }

    private static string ReadSource(SaveSerializationGenerationResult result) => File.ReadAllText(result.SourcePath!);

    [Fact]
    public void DerivedTypes_IncludeDirectAndDeepModTypes_ThroughAbstractIntermediate()
    {
        string modA = CreateMod("ModA.dll", "ModA", "ModA", "MyItemA");
        string modDeep = CreateDeepMod();
        SaveSerializationGenerationResult result = Generate(modA, modDeep);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        // Game.SaveGame + Game.Item + ModA.MyItemA + ModDeep.LeafItem (abstract MidItem is traversed, not emitted).
        Assert.Equal(4, result.TypeCount);
        Assert.Equal(0, result.AssembliesSkippedDuplicate);
        Assert.Equal(0, result.DuplicateTypesSkipped);
        string source = ReadSource(result);
        Assert.Contains("global::ModA.MyItemA", source);
        Assert.Contains("global::ModDeep.LeafItem", source);
        Assert.DoesNotContain("global::ModDeep.MidItem", source);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void DuplicateAssemblyIdentity_IsCountedSkippedAndWarned()
    {
        string modA = CreateMod("ModA.dll", "ModA", "ModA", "MyItemA");
        // Different file name, same assembly identity ModA, would define ModA.MyItemZ if loaded.
        string modACopy = CreateMod("ModACopy.dll", "ModA", "ModA", "MyItemZ");
        SaveSerializationGenerationResult result = Generate(modA, modACopy);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(3, result.TypeCount); // SaveGame + Item + MyItemA
        Assert.Equal(1, result.AssembliesSkippedDuplicate);
        Assert.Equal(0, result.DuplicateTypesSkipped);
        Assert.DoesNotContain("MyItemZ", ReadSource(result));
        Assert.Contains(result.Warnings, w => w.Contains("duplicate mod assembly", StringComparison.OrdinalIgnoreCase) && w.Contains("ModA", StringComparison.Ordinal));
    }

    [Fact]
    public void DuplicatePublicType_IsCountedSkippedAndWarned_CompilerGeneratedInternalTypesIgnored()
    {
        string modA = CreateMod("ModA.dll", "ModA", "ModA", "MyItemA");
        // Distinct assembly identity ModADup defines the same public full name ModA.MyItemA.
        string modDup = CreateMod("ModADup.dll", "ModADup", "ModA", "TempName", duplicatePublicTypeOf: "MyItemA");
        // Two assemblies that both define an internal Microsoft.CodeAnalysis.EmbeddedAttribute (like every C# assembly).
        string attrs1 = CreateCompilerAttributeAssembly("Attrs1.dll", "Attrs1");
        string attrs2 = CreateCompilerAttributeAssembly("Attrs2.dll", "Attrs2");
        SaveSerializationGenerationResult result = Generate(modA, modDup, attrs1, attrs2);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(3, result.TypeCount);
        Assert.Equal(0, result.AssembliesSkippedDuplicate);
        Assert.Equal(1, result.DuplicateTypesSkipped);
        Assert.Contains(result.Warnings, w => w.Contains("duplicate type", StringComparison.OrdinalIgnoreCase) && w.Contains("ModA.MyItemA", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Warnings, w => w.Contains("EmbeddedAttribute", StringComparison.Ordinal));
    }

    [Fact]
    public void SameFileName_DifferentAssemblies_BothLoaded()
    {
        // Two mods may each ship their own Helper.dll with different assembly identities; both are scanned.
        string modX = CreateMod(Path.Combine("modX", "Helper.dll"), "ModX", "ModX", "ItemX");
        string modY = CreateMod(Path.Combine("modY", "Helper.dll"), "ModY", "ModY", "ItemY");
        SaveSerializationGenerationResult result = Generate(modX, modY);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(4, result.TypeCount); // SaveGame + Item + ModX.ItemX + ModY.ItemY
        Assert.Equal(0, result.AssembliesSkippedDuplicate);
        string source = ReadSource(result);
        Assert.Contains("global::ModX.ItemX", source);
        Assert.Contains("global::ModY.ItemY", source);
    }

    [Fact]
    public void Generator_IsDeterministic_AndReportsLoadedAssemblyCount()
    {
        string modA = CreateMod("ModA.dll", "ModA", "ModA", "MyItemA");
        string modDeep = CreateDeepMod();
        SaveSerializationGenerationResult first = Generate(modA, modDeep);
        string firstSource = ReadSource(first);
        SaveSerializationGenerationResult second = Generate(modA, modDeep);
        Assert.True(first.Success && second.Success);
        Assert.Equal(firstSource, ReadSource(second));
        Assert.Equal(3, first.AssembliesLoaded); // Game + ModA + ModDeep
        Assert.Equal(first.TypeCount, second.TypeCount);
        Assert.Equal(first.MemberCount, second.MemberCount);
    }
}
