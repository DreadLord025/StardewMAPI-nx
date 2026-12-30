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

    /// <summary>Mod assembly with a Game.Item subclass that can only be built via a parameterised ctor (DresserFakeChest shape).</summary>
    private string CreateNonConstructibleMod(string fileName = "ModBad.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModBad", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "Game", "Item", "Game");
        var type = new TypeDefinition("ModBad", "NeedsArg", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, module.TypeSystem.Object) { BaseType = gameItem };
        var ctor = new MethodDefinition(".ctor", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void);
        ctor.Parameters.Add(new ParameterDefinition("arg", ParameterAttributes.None, module.TypeSystem.Int32));
        ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        type.Methods.Add(ctor);
        module.Types.Add(type);
        AddIntField(type, "Extra");
        Save(asm, path);
        return path;
    }

    /// <summary>Mod assembly with a Game.Item subclass exposing a member typed from an assembly outside the scan set (SMAPI shape).</summary>
    private string CreateModWithUnresolvedMember(string fileName = "ModExt.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModExt", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "Game", "Item", "Game");
        var type = AddClass(module, "ModExt", "ExtItem", gameItem);
        type.Fields.Add(new FieldDefinition("Mode", FieldAttributes.Public, ExtRef(module, "StardewModdingAPI", "PatchMapMode", "StardewModdingAPI")));
        AddIntField(type, "Keep");
        Save(asm, path);
        return path;
    }

    /// <summary>Mod assembly with a Game.Item subclass exposing a List of a non-constructible class (Parrot shape), and the class itself out of the save graph.</summary>
    private string CreateModWithListOfNonConstructibleMember(string fileName = "ModList.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModList", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "Game", "Item", "Game");
        var type = AddClass(module, "ModList", "ListHolder", gameItem);
        var bad = new TypeDefinition("ModList", "Hidden", TypeAttributes.NotPublic | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, module.TypeSystem.Object) { BaseType = module.TypeSystem.Object };
        var ctor = new MethodDefinition(".ctor", MethodAttributes.Private | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void);
        ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        bad.Methods.Add(ctor);
        module.Types.Add(bad);
        var listOfBad = new GenericInstanceType(ExtRef(module, "System.Collections.Generic", "List`1", "System.Collections"));
        listOfBad.GenericArguments.Add(bad);
        type.Fields.Add(new FieldDefinition("Items", FieldAttributes.Public, listOfBad));
        AddIntField(type, "Keep");
        Save(asm, path);
        return path;
    }

    /// <summary>Mod assembly with an internal Game.Item subclass and an internal field type (CS0122 shape: generated code cannot name them).</summary>
    private string CreateNonPublicMod(string fileName = "ModInternal.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModInternal", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "Game", "Item", "Game");
        var hidden = AddClass(module, "ModInternal", "HiddenItem", gameItem, isPublic: false);
        AddIntField(hidden, "Secret");
        Save(asm, path);
        return path;
    }

    private string CreateModWithNonPublicMemberType(string fileName = "ModPrivateField.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModPrivateField", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "Game", "Item", "Game");
        var hidden = AddClass(module, "ModPrivateField", "Hidden", isPublic: false);
        AddIntField(hidden, "Secret");
        var type = AddClass(module, "ModPrivateField", "Holder", gameItem);
        type.Fields.Add(new FieldDefinition("Hidden", FieldAttributes.Public, hidden));
        AddIntField(type, "Keep");
        Save(asm, path);
        return path;
    }

    /// <summary>Mod assembly with a Game.Item subclass exposing a framework generic struct member (KeyValuePair shape, CodeSmell: was emitted as an enum).</summary>
    private string CreateModWithKeyValuePairMember(string fileName = "ModKvp.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModKvp", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "Game", "Item", "Game");
        var type = AddClass(module, "ModKvp", "KvpHolder", gameItem);
        var kvp = new GenericInstanceType(ExtRef(module, "System.Collections.Generic", "KeyValuePair`2", "System.Collections"));
        kvp.GenericArguments.Add(module.TypeSystem.String);
        kvp.GenericArguments.Add(module.TypeSystem.Int32);
        type.Fields.Add(new FieldDefinition("Next", FieldAttributes.Public, kvp));
        AddIntField(type, "Keep");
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
        // SaveGame + Item + ModA.MyItemA + ModDeep.LeafItem + abstract root ModDeep.MidItem (polymorphic root).
        Assert.Equal(5, result.TypeCount);
        Assert.Equal(0, result.AssembliesSkippedDuplicate);
        Assert.Equal(0, result.DuplicateTypesSkipped);
        string source = ReadSource(result);
        Assert.Contains("global::ModA.MyItemA", source);
        Assert.Contains("global::ModDeep.LeafItem", source);
        Assert.Contains("global::ModDeep.MidItem", source);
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

    /// <summary>Mod assembly with an unreachable public class marked [XmlType("Mods_*")] (SpaceCore serializer root shape).</summary>
    private string CreateModWithXmlSerializerRoot(string fileName = "ModXmlRoot.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModXmlRoot", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var type = AddClass(module, "ModXmlRoot", "RegisteredThing");
        AddIntField(type, "Value");
        var xmlTypeCtor = new MethodReference(".ctor", module.TypeSystem.Void, ExtRef(module, "System.Xml.Serialization", "XmlTypeAttribute", "System.Xml.XmlSerializer"))
        {
            HasThis = true,
        };
        xmlTypeCtor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        var attr = new CustomAttribute(xmlTypeCtor);
        attr.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, "Mods_ModXmlRoot.RegisteredThing"));
        type.CustomAttributes.Add(attr);
        // Also an unreachable class passed to RegisterSerializerType(typeof(...)) through IL.
        var registered = AddClass(module, "ModXmlRoot", "RegisteredByCall");
        AddIntField(registered, "Count");
        var register = new MethodDefinition("Register", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
        var typeRef = ExtRef(module, "System", "Type", "System.Runtime");
        var handleRef = ExtRef(module, "System", "RuntimeTypeHandle", "System.Runtime");
        var getTypeFromHandle = new MethodReference("GetTypeFromHandle", typeRef, typeRef) { HasThis = false };
        getTypeFromHandle.Parameters.Add(new ParameterDefinition(handleRef));
        var registerSerializer = new MethodReference("RegisterSerializerType", module.TypeSystem.Void, ExtRef(module, "SpaceCore", "SpaceCoreAPI", "SpaceCore")) { HasThis = false };
        registerSerializer.Parameters.Add(new ParameterDefinition(typeRef));
        register.Body.Instructions.Add(Instruction.Create(OpCodes.Ldtoken, registered));
        register.Body.Instructions.Add(Instruction.Create(OpCodes.Call, getTypeFromHandle));
        register.Body.Instructions.Add(Instruction.Create(OpCodes.Call, registerSerializer));
        register.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        type.Methods.Add(register);
        Save(asm, path);
        return path;
    }

    [Fact]
    public void RegisteredSerializerTypes_AreEmittedEvenWithoutDeclaredMemberReference()
    {
        string mod = CreateModWithXmlSerializerRoot();
        SaveSerializationGenerationResult result = Generate(mod);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        string source = ReadSource(result);
        Assert.Contains("global::ModXmlRoot.RegisteredThing", source);
        Assert.Contains("global::ModXmlRoot.RegisteredByCall", source);
    }

    [Fact]
    public void NonConstructibleDerivedModType_IsEmittedWithGetUninitializedObject()
    {
        string modA = CreateMod("ModA.dll", "ModA", "ModA", "MyItemA");
        string modBad = CreateNonConstructibleMod();
        SaveSerializationGenerationResult result = Generate(modA, modBad);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        // SaveGame + Item + ModA.MyItemA + ModBad.NeedsArg (constructed without a public parameterless ctor).
        Assert.Equal(4, result.TypeCount);
        Assert.Empty(result.Warnings);
        string source = ReadSource(result);
        Assert.Contains("global::ModBad.NeedsArg", source);
        Assert.Contains("RuntimeHelpers.GetUninitializedObject(typeof(global::ModBad.NeedsArg))", source);
    }

    /// <summary>Mod assembly with a non-public Game.Item subclass that has only a private ctor (reflective plan shape).</summary>
    private string CreateNonPublicPrivateCtorMod(string fileName = "ModHidden.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModHidden", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "Game", "Item", "Game");
        var type = new TypeDefinition("ModHidden", "HiddenItem", TypeAttributes.NotPublic | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, gameItem);
        var ctor = new MethodDefinition(".ctor", MethodAttributes.Private | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void);
        ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        type.Methods.Add(ctor);
        module.Types.Add(type);
        AddIntField(type, "Secret");
        Save(asm, path);
        return path;
    }

    [Fact]
    public void NonPublicDerivedTypeWithoutPublicCtor_IsEmittedAsReflectivePlan()
    {
        string modHidden = CreateNonPublicPrivateCtorMod();
        SaveSerializationGenerationResult result = Generate(modHidden);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Empty(result.Warnings);
        // SaveGame + Item + reflective plan ModHidden.HiddenItem.
        Assert.Equal(3, result.TypeCount);
        string source = ReadSource(result);
        // The generated code never names the non-public type with C# typeof/new, but registers its plan by full name.
        Assert.DoesNotContain("typeof(global::ModHidden.HiddenItem)", source);
        Assert.Contains("new global::StardewMAPI.Nx.SaveSerialization.SaveJsonTypePlan(", source);
        Assert.Contains("\"ModHidden.HiddenItem\"", source);
        Assert.Contains("\"Secret\"", source);
        // Base writer/reader dispatch through the runtime type map by runtime type / $type wire name.
        Assert.Contains("SaveJsonDynamic.WritePlannedValue(w, o)", source);
        Assert.Contains("r.TypeIs(\"ModHidden.HiddenItem\"u8)", source);
        Assert.Contains("SaveJsonDynamic.ReadPlannedBody(r, \"ModHidden.HiddenItem\")", source);
    }

    private string CreateOpenGenericDerivedMod(string fileName = "ModGeneric.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModGeneric", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "Game", "Item", "Game");
        var type = new TypeDefinition("ModGeneric", "GenItem`1", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, gameItem);
        type.GenericParameters.Add(new GenericParameter("T", type));
        module.Types.Add(type);
        AddCtor(type);
        AddIntField(type, "Extra");
        Save(asm, path);
        return path;
    }

    [Fact]
    public void OpenGenericDerivedType_IsWarned_NotSilentlySkipped()
    {
        string modGeneric = CreateOpenGenericDerivedMod();
        SaveSerializationGenerationResult result = Generate(modGeneric);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Contains(result.Warnings, w => w.Contains("Skipping open generic derived definition 'ModGeneric.GenItem`1'", StringComparison.Ordinal));
        Assert.DoesNotContain("global::ModGeneric.GenItem", ReadSource(result));
    }

    [Fact]
    public void UnresolvedMemberType_IsSerializedThroughReflection_MemberOfKnownTypeStillEmitted()
    {
        string modExt = CreateModWithUnresolvedMember();
        SaveSerializationGenerationResult result = Generate(modExt);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        // SaveGame + Item + ModExt.ExtItem; the SMAPI-typed member goes through the runtime reflection codec.
        Assert.Equal(3, result.TypeCount);
        Assert.Contains(result.Warnings, w => w.Contains("Serializing member 'ModExt.ExtItem.Mode' (type 'StardewModdingAPI.PatchMapMode') through the runtime reflection codec:", StringComparison.Ordinal));
        string source = ReadSource(result);
        Assert.Contains("global::ModExt.ExtItem", source);
        Assert.Contains("\"Keep\"", source);
        Assert.Contains("\"Mode\"", source);
        Assert.Contains("SaveJsonDynamic.WriteReflectiveMember", source);
        Assert.Contains("SaveJsonDynamic.ReadReflectiveMember", source);
    }

    [Fact]
    public void CollectionOfNonConstructibleType_IsEmittedAsReflectiveMember()
    {
        string modList = CreateModWithListOfNonConstructibleMember();
        SaveSerializationGenerationResult result = Generate(modList);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(3, result.TypeCount); // SaveGame + Item + ModList.ListHolder (List<Hidden> goes through the reflection codec)
        Assert.Empty(result.Warnings);
        string source = ReadSource(result);
        Assert.DoesNotContain("global::ModList.Hidden", source);
        Assert.Contains("SaveJsonDynamic.WriteReflectiveMember", source);
        Assert.Contains("SaveJsonDynamic.ReadReflectiveMember", source);
        Assert.Contains("\"ModList.Hidden\"", source);
        Assert.Contains("\"Keep\"", source);
    }

    [Fact]
    public void NonPublicDerivedAndMemberTypes_AreEmittedAsReflectivePlans_NotFatal()
    {
        string internalMod = CreateNonPublicMod();
        string privateFieldMod = CreateModWithNonPublicMemberType();
        SaveSerializationGenerationResult result = Generate(internalMod, privateFieldMod);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Empty(result.Warnings);
        // SaveGame + Item + reflective plan ModInternal.HiddenItem + ModPrivateField.Holder.
        Assert.Equal(4, result.TypeCount);
        string source = ReadSource(result);
        Assert.DoesNotContain("global::ModInternal.HiddenItem", source);
        Assert.DoesNotContain("global::ModPrivateField.Hidden", source);
        Assert.Contains("\"ModInternal.HiddenItem\"", source);
        Assert.Contains("\"ModPrivateField.Hidden\"", source);
        Assert.Contains("SaveJsonDynamic.WriteReflectiveMember", source);
        Assert.Contains("SaveJsonDynamic.ReadReflectiveMember", source);
        Assert.Contains("\"Keep\"", source);
    }

    /// <summary>Game.SaveGame { public List&lt;object&gt; Values; } (DescriptionElement.substitutions shape).</summary>
    private string CreateDynamicGame(string fileName = "GameDyn.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("GameDyn", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var save = AddClass(module, "GameDyn", "SaveGame");
        var list = new GenericInstanceType(ExtRef(module, "System.Collections.Generic", "List`1", "System.Collections"));
        list.GenericArguments.Add(module.TypeSystem.Object);
        save.Fields.Add(new FieldDefinition("Values", FieldAttributes.Public, list));
        Save(asm, path);
        return path;
    }

    [Fact]
    public void DynamicObjectList_UsesGenericRuntimeCodec()
    {
        string game = CreateDynamicGame();
        SaveSerializationGenerationResult result = SaveJsonGenerator.Generate(new SaveSerializationGenerationOptions
        {
            GameAssemblyPath = game,
            ModAssemblyPaths = [],
            ReferenceDirectories = [],
            OutputDirectory = PathOf("out-dyn"),
            RootTypeName = "GameDyn.SaveGame",
            TargetFramework = "net9.0",
        });
        Assert.True(result.Success, string.Join("; ", result.Errors));
        string source = ReadSource(result);
        Assert.Contains("SaveJsonDynamic.WriteDynamicValue(w, o)", source);
        Assert.Contains("SaveJsonDynamic.ReadDynamicValue(r)", source);
        // The old hard-coded short primitive list is gone.
        Assert.DoesNotContain("if (o is string __s)", source);
        Assert.DoesNotContain("__k == 't' || __k == 'f'", source);
    }

    [Fact]
    public void FrameworkGenericValueTypeMember_IsSerializedThroughReflection_NotEmittedAsEnum()
    {
        string modKvp = CreateModWithKeyValuePairMember();
        SaveSerializationGenerationResult result = Generate(modKvp);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(3, result.TypeCount);
        Assert.Contains(result.Warnings, w => w.Contains("Serializing member 'ModKvp.KvpHolder.Next' (type 'System.Collections.Generic.KeyValuePair`2<System.String,System.Int32>') through the runtime reflection codec:", StringComparison.Ordinal));
        string source = ReadSource(result);
        Assert.DoesNotContain("ReadEnum_System_Collections_Generic_KeyValuePair", source);
        Assert.Contains("\"Next\"", source);
        Assert.Contains("SaveJsonDynamic.WriteReflectiveMember", source);
        Assert.Contains("SaveJsonDynamic.ReadReflectiveMember", source);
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
