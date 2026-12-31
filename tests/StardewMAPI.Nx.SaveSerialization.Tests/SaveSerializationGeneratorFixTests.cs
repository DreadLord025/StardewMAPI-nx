using System.Diagnostics;
using System.Runtime.Loader;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace StardewMAPI.Nx.SaveSerialization.Tests;

/// <summary>Generator/runtime wiring regression tests for the SaveSerialization audit fixes.</summary>
public sealed class SaveSerializationGeneratorFixTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sj-fix-tests-" + Guid.NewGuid().ToString("N"));

    public SaveSerializationGeneratorFixTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string PathOf(string name) => Path.Combine(_root, name);

    private static TypeReference ExtRef(ModuleDefinition module, string ns, string name, string scopeAssembly, bool valueType = false)
    {
        // BCL types must resolve through the corelib scope the C# compiler knows; custom assemblies keep their own
        // identity so the generator can resolve them.
        string asmName = scopeAssembly is "System" or "System.IO" or "System.Runtime.CompilerServices" ? "System.Runtime" : scopeAssembly;
        AssemblyNameReference anr = scopeAssembly.StartsWith("System", StringComparison.Ordinal)
            ? new AssemblyNameReference(asmName, new Version(11, 0, 0, 0))
            {
                PublicKeyToken = new byte[] { 0xb0, 0x3f, 0x5f, 0x7f, 0x11, 0xd5, 0x0a, 0x3a },
            }
            : new AssemblyNameReference(scopeAssembly, new Version(1, 0, 0, 0));
        AssemblyNameReference? existingRef = null;
        foreach (AssemblyNameReference existing in module.AssemblyReferences)
        {
            if (existing.FullName == anr.FullName) { existingRef = existing; break; }
        }

        if (existingRef is null)
        {
            module.AssemblyReferences.Add(anr);
            existingRef = anr;
        }

        return new TypeReference(ns, name, module, existingRef) { IsValueType = valueType };
    }

    private static GenericInstanceType GenericOf(ModuleDefinition module, string ns, string name, string scope, params TypeReference[] args) =>
        GenericOfType(ExtRef(module, ns, name, scope), args);

    private static GenericInstanceType GenericOfType(TypeReference elementType, params TypeReference[] args)
    {
        var git = new GenericInstanceType(elementType);
        foreach (TypeReference a in args) git.GenericArguments.Add(a);
        return git;
    }

    private static void AddCtor(TypeDefinition type, params TypeReference[] parameters)
    {
        var module = type.Module;
        var ctor = new MethodDefinition(".ctor", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void)
        {
            HasThis = true,
        };
        foreach (TypeReference p in parameters) ctor.Parameters.Add(new ParameterDefinition(p));
        ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        type.Methods.Add(ctor);
    }

    private static TypeDefinition AddClass(ModuleDefinition module, string ns, string name, TypeReference? baseType = null, bool isPublic = true)
    {
        var attrs = (isPublic ? TypeAttributes.Public : TypeAttributes.NotPublic) | TypeAttributes.Class | TypeAttributes.BeforeFieldInit | TypeAttributes.AutoLayout;
        var type = new TypeDefinition(ns, name, attrs, baseType ?? module.TypeSystem.Object);
        module.Types.Add(type);
        AddCtor(type);
        return type;
    }

    private static FieldDefinition AddField(TypeDefinition type, string name, TypeReference fieldType)
    {
        var field = new FieldDefinition(name, FieldAttributes.Public, fieldType);
        type.Fields.Add(field);
        return field;
    }

    private static PropertyDefinition AddAutoProperty(TypeDefinition type, string name, TypeReference propertyType, TypeReference? setterReturnType = null)
    {
        var module = type.Module;
        var getter = new MethodDefinition("get_" + name, MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName, propertyType) { HasThis = true };
        getter.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        getter.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        var setter = new MethodDefinition("set_" + name, MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName, setterReturnType ?? module.TypeSystem.Void) { HasThis = true };
        setter.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
        setter.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        type.Methods.Add(getter);
        type.Methods.Add(setter);
        var prop = new PropertyDefinition(name, PropertyAttributes.None, propertyType) { GetMethod = getter, SetMethod = setter, HasThis = true };
        type.Properties.Add(prop);
        return prop;
    }

    private static void Save(AssemblyDefinition assembly, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        assembly.Write(path);
        assembly.Dispose();
    }

    /// <summary>Minimal StardewValley.dll stub with the API surface the embedded runtime sources compile against.</summary>
    private string CreateSyntheticGame(string fileName = "StardewValley.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("StardewValley", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var str = module.TypeSystem.String;
        var intType = module.TypeSystem.Int32;
        var voidType = module.TypeSystem.Void;
        var byteArr = new ArrayType(module.TypeSystem.Byte);

        // Ionic.Zlib stubs referenced by SaveJsonCodec.
        var compressionMode = new TypeDefinition("Ionic.Zlib", "CompressionMode", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.AnsiClass, ExtRef(module, "System", "Enum", "System.Runtime"));
        compressionMode.Fields.Add(new FieldDefinition("value__", FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName, intType));
        compressionMode.Fields.Add(new FieldDefinition("Compress", FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, compressionMode) { Constant = 0 });
        compressionMode.Fields.Add(new FieldDefinition("Decompress", FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, compressionMode) { Constant = 1 });
        module.Types.Add(compressionMode);

        var zlib = AddClass(module, "Ionic.Zlib", "ZlibStream");
        zlib.Interfaces.Add(new InterfaceImplementation(ExtRef(module, "System", "IDisposable", "System.Runtime")));
        var ctor = new MethodDefinition(".ctor", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, voidType) { HasThis = true };
        ctor.Parameters.Add(new ParameterDefinition(ExtRef(module, "System.IO", "Stream", "System.Runtime")));
        ctor.Parameters.Add(new ParameterDefinition(compressionMode));
        ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        zlib.Methods.Add(ctor);
        var read = new MethodDefinition("Read", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.Virtual, intType) { HasThis = true };
        read.Parameters.Add(new ParameterDefinition(byteArr));
        read.Parameters.Add(new ParameterDefinition(intType));
        read.Parameters.Add(new ParameterDefinition(intType));
        read.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
        read.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        zlib.Methods.Add(read);
        var dispose = new MethodDefinition("Dispose", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.Virtual, voidType) { HasThis = true };
        dispose.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        zlib.Methods.Add(dispose);
        foreach (string staticName in new[] { "CompressBuffer", "UncompressBuffer" })
        {
            var sm = new MethodDefinition(staticName, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, byteArr);
            sm.Parameters.Add(new ParameterDefinition(byteArr));
            sm.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
            sm.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            zlib.Methods.Add(sm);
        }

        // StardewValley.SaveSerialization.SaveSerializer.Deserialize<T>(Stream).
        var serializer = AddClass(module, "StardewValley.SaveSerialization", "SaveSerializer");
        var deser = new MethodDefinition("Deserialize", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Object);
        var gp = new GenericParameter("T", deser);
        deser.GenericParameters.Add(gp);
        deser.ReturnType = gp;
        deser.Parameters.Add(new ParameterDefinition(ExtRef(module, "System.IO", "Stream", "System.Runtime")));
        deser.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        deser.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        serializer.Methods.Add(deser);

        // Game model types referenced by the runtime and by generated root models.
        var character = AddClass(module, "StardewValley", "Character");
        AddField(character, "displayName", str);

        var farmer = AddClass(module, "StardewValley", "Farmer", character);
        var npc = AddClass(module, "StardewValley", "NPC", character);
        var item = AddClass(module, "StardewValley", "Item");
        AddField(item, "Id", intType);

        var point = new TypeDefinition(
            "StardewValley",
            "Point",
            TypeAttributes.Public | TypeAttributes.SequentialLayout | TypeAttributes.Sealed | TypeAttributes.AnsiClass,
            ExtRef(module, "System", "ValueType", "System.Runtime"));
        point.Fields.Add(new FieldDefinition("X", FieldAttributes.Public, intType));
        point.Fields.Add(new FieldDefinition("Y", FieldAttributes.Public, intType));
        module.Types.Add(point);

        var npcList = GenericOf(module, "System.Collections.Generic", "List`1", "System.Collections", npc);
        var npcDict = GenericOf(module, "System.Collections.Generic", "Dictionary`2", "System.Collections", str, npc);
        var batchList = GenericOf(module, "System.Collections.Generic", "List`1", "System.Collections", npcDict);
        var location = AddClass(module, "StardewValley", "GameLocation");
        AddField(location, "Name", str);
        AddField(location, "characters", npcList);
        AddField(location, "animals", batchList);

        var farmerList = GenericOf(module, "System.Collections.Generic", "List`1", "System.Collections", farmer);
        var locationList = GenericOf(module, "System.Collections.Generic", "List`1", "System.Collections", location);
        var itemList = GenericOf(module, "System.Collections.Generic", "List`1", "System.Collections", item);
        var strItemDict = GenericOf(module, "System.Collections.Generic", "Dictionary`2", "System.Collections", str, item);
        var intList = GenericOf(module, "System.Collections.Generic", "List`1", "System.Collections", intType);
        var listOfIntList = GenericOf(module, "System.Collections.Generic", "List`1", "System.Collections", intList);
        var save = AddClass(module, "StardewValley", "SaveGame");
        AddField(save, "player", farmer);
        AddField(save, "farmhands", farmerList);
        AddField(save, "locations", locationList);
        AddField(save, "items", itemList);
        AddField(save, "Pos", point);
        AddField(save, "Year", intType);
        AddField(save, "namedItems", strItemDict);
        AddField(save, "nestedInts", listOfIntList);

        Save(asm, path);
        return path;
    }

    /// <summary>Netcode wrapper stubs: NetFieldBase&lt;T,TSelf&gt;, NetString, NetRefBase&lt;T,TSelf&gt;, NetRef&lt;T&gt;.</summary>
    private string CreateNetcodeStub(string fileName = "Netcode.dll")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("Netcode", new Version(1, 0, 0, 0)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;

        TypeDefinition MakeWrapperBase(string name)
        {
            var t = new TypeDefinition("Netcode", name, TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit | TypeAttributes.AutoLayout, module.TypeSystem.Object);
            var gt = new GenericParameter("T", t);
            var gs = new GenericParameter("TSelf", t);
            t.GenericParameters.Add(gt);
            t.GenericParameters.Add(gs);
            module.Types.Add(t);
            AddCtor(t);
            var backing = new FieldDefinition("<Value>k__BackingField", FieldAttributes.Private, gt);
            t.Fields.Add(backing);
            var prop = new PropertyDefinition("Value", PropertyAttributes.None, gt) { HasThis = true };
            var getter = new MethodDefinition("get_Value", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName, gt) { HasThis = true };
            getter.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
            getter.Body.Instructions.Add(Instruction.Create(OpCodes.Ldfld, backing));
            getter.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            var setter = new MethodDefinition("set_Value", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName, module.TypeSystem.Void) { HasThis = true };
            setter.Parameters.Add(new ParameterDefinition(gt));
            setter.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
            setter.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_1));
            setter.Body.Instructions.Add(Instruction.Create(OpCodes.Stfld, backing));
            setter.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            t.Methods.Add(getter);
            t.Methods.Add(setter);
            prop.GetMethod = getter;
            prop.SetMethod = setter;
            t.Properties.Add(prop);
            return t;
        }

        var netFieldBase = MakeWrapperBase("NetFieldBase`2");
        var netRefBase = MakeWrapperBase("NetRefBase`2");

        var netString = AddClass(module, "Netcode", "NetString");
        netString.BaseType = GenericOfType(netFieldBase, module.TypeSystem.String, netString);

        var netRef = new TypeDefinition("Netcode", "NetRef`1", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit | TypeAttributes.AutoLayout, module.TypeSystem.Object);
        var rt = new GenericParameter("T", netRef);
        netRef.GenericParameters.Add(rt);
        netRef.BaseType = GenericOfType(netRefBase, rt, GenericOfType(netRef, rt));
        module.Types.Add(netRef);
        AddCtor(netRef);

        Save(asm, path);
        return path;
    }

    private string CreateAuditMod(string fileName, string assemblyName, string gameAssemblyPath, string netcodePath, bool includeAdvanced, string ns = "ModAudit", string version = "1.0.0.0")
    {
        string path = PathOf(fileName);
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(assemblyName, new Version(version)), fileName, ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "StardewValley", "Item", "StardewValley");
        var str = module.TypeSystem.String;
        var intType = module.TypeSystem.Int32;

        // init-only property and required members.
        var initItem = AddClass(module, ns, "InitItem", gameItem);
        AddField(initItem, "Normal", intType);
        var isExternalInit = ExtRef(module, "System.Runtime.CompilerServices", "IsExternalInit", "System.Runtime");
        var initProp = AddAutoProperty(initItem, "Init", intType, new RequiredModifierType(isExternalInit, module.TypeSystem.Void));
        initProp.SetMethod!.Parameters[0].ParameterType = intType;

        var requiredItem = AddClass(module, ns, "RequiredItem", gameItem);
        AddField(requiredItem, "Bar", intType);
        var reqAttrCtor = new MethodReference(".ctor", module.TypeSystem.Void, ExtRef(module, "System.Runtime.CompilerServices", "RequiredMemberAttribute", "System.Runtime")) { HasThis = true };
        requiredItem.CustomAttributes.Add(new CustomAttribute(reqAttrCtor));
        requiredItem.Fields[0].CustomAttributes.Add(new CustomAttribute(reqAttrCtor));

        // Verbatim keyword field.
        var keywordItem = AddClass(module, ns, "KeywordItem", gameItem);
        AddField(keywordItem, "event", intType);
        AddField(keywordItem, "class", str);

        // Collection / queue / stack / framework struct / unsupported generic member shapes.
        var collectionItem = AddClass(module, ns, "CollectionItem", gameItem);
        AddField(collectionItem, "Tags", GenericOf(module, "System.Collections.Generic", "IList`1", "System", str));
        AddField(collectionItem, "Ids", GenericOf(module, "System.Collections.Generic", "ISet`1", "System", intType));
        AddField(collectionItem, "Map", GenericOf(module, "System.Collections.Concurrent", "ConcurrentDictionary`2", "System.Collections.Concurrent", str, intType));
        AddField(collectionItem, "Q", GenericOf(module, "System.Collections.Generic", "Queue`1", "System.Collections", intType));
        AddField(collectionItem, "S", GenericOf(module, "System.Collections.Generic", "Stack`1", "System.Collections", intType));
        AddField(collectionItem, "When", ExtRef(module, "System", "DateTimeOffset", "System.Runtime", valueType: true));
        AddField(collectionItem, "Days", GenericOf(module, "System.Collections.Generic", "List`1", "System.Collections", ExtRef(module, "System", "DateTimeOffset", "System.Runtime", valueType: true)));
        AddField(collectionItem, "ByDay", GenericOf(module, "System.Collections.Generic", "Dictionary`2", "System.Collections", ExtRef(module, "System", "DateTimeOffset", "System.Runtime", valueType: true), intType));
        var kvpType = GenericOf(module, "System.Collections.Generic", "KeyValuePair`2", "System", str, intType);
        kvpType.ElementType.IsValueType = true;
        kvpType.IsValueType = true;
        AddField(collectionItem, "Next", kvpType);

        // Netcode wrappers: wrapper of dictionary, wrapper in collection/dictionary, nullable wrapper.
        var netString = ExtRef(module, "Netcode", "NetString", "Netcode");
        var netRefInt = GenericOf(module, "Netcode", "NetRef`1", "Netcode", intType);
        var netRefDict = GenericOf(module, "Netcode", "NetRef`1", "Netcode", GenericOf(module, "System.Collections.Generic", "Dictionary`2", "System.Collections", str, intType));
        var wrapperItem = AddClass(module, ns, "WrapperItem", gameItem);
        AddField(wrapperItem, "Nick", netString);
        AddField(wrapperItem, "Counter", netRefInt);
        AddField(wrapperItem, "MapRef", netRefDict);
        AddField(wrapperItem, "Many", GenericOf(module, "System.Collections.Generic", "List`1", "System.Collections", netString));
        AddField(wrapperItem, "ByName", GenericOf(module, "System.Collections.Generic", "Dictionary`2", "System.Collections", str, netString));

        if (includeAdvanced)
        {
            // Non-public derived type without a public ctor: emitted as a reflective plan.
            var hidden = new TypeDefinition(ns, "HiddenItem", TypeAttributes.NotPublic | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, gameItem);
            var hiddenCtor = new MethodDefinition(".ctor", MethodAttributes.Private | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void) { HasThis = true };
            hiddenCtor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            hidden.Methods.Add(hiddenCtor);
            module.Types.Add(hidden);
            AddField(hidden, "Secret", intType);

            // Open generic derived definition (warning only; writer falls back to runtime reflection codec).
            var gen = new TypeDefinition(ns, "GenItem`1", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, gameItem);
            gen.GenericParameters.Add(new GenericParameter("T", gen));
            module.Types.Add(gen);
            AddCtor(gen);
            AddField(gen, "Extra", intType);

            // [XmlType(TypeName = "Mods_...")] named-property attribute form.
            var namedRoot = AddClass(module, ns, "NamedRoot");
            var xmlCtor = new MethodReference(".ctor", module.TypeSystem.Void, ExtRef(module, "System.Xml.Serialization", "XmlTypeAttribute", "System.Xml.XmlSerializer")) { HasThis = true };
            var xmlAttr = new CustomAttribute(xmlCtor);
            xmlAttr.Properties.Add(new CustomAttributeNamedArgument("TypeName", new CustomAttributeArgument(str, "Mods_" + "ModAudit.NamedRoot")));
            namedRoot.CustomAttributes.Add(xmlAttr);

            // RegisterSerializerType(typeof(RegisteredByLocal)) where the typeof handle is stored in a local.
            var registered = AddClass(module, ns, "RegisteredByLocal");
            AddField(registered, "Count", intType);
            var register = new MethodDefinition("Register", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
            var typeRef = ExtRef(module, "System", "Type", "System.Runtime");
            var handleRef = ExtRef(module, "System", "RuntimeTypeHandle", "System.Runtime");
            var getTypeFromHandle = new MethodReference("GetTypeFromHandle", typeRef, typeRef) { HasThis = false };
            getTypeFromHandle.Parameters.Add(new ParameterDefinition(handleRef));
            var registerSerializer = new MethodReference("RegisterSerializerType", module.TypeSystem.Void, ExtRef(module, "SpaceCore", "SpaceCoreAPI", "SpaceCore")) { HasThis = false };
            registerSerializer.Parameters.Add(new ParameterDefinition(typeRef));
            var local = new VariableDefinition(typeRef);
            register.Body.Variables.Add(local);
            register.Body.Instructions.Add(Instruction.Create(OpCodes.Ldtoken, registered));
            register.Body.Instructions.Add(Instruction.Create(OpCodes.Call, getTypeFromHandle));
            register.Body.Instructions.Add(Instruction.Create(OpCodes.Stloc, local));
            for (int i = 0; i < 16; i++) register.Body.Instructions.Add(Instruction.Create(OpCodes.Nop));
            register.Body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, local));
            register.Body.Instructions.Add(Instruction.Create(OpCodes.Call, registerSerializer));
            register.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            namedRoot.Methods.Add(register);
        }

        Save(asm, path);
        return path;
    }

    private SaveSerializationGenerationResult Generate(
        string game,
        IReadOnlyList<string> mods,
        string? outputName = null,
        string tfm = "net11.0",
        string assemblyName = "SaveSerialization",
        string ns = "StardewMAPI.Nx.SaveSerialization",
        string root = "StardewValley.SaveGame")
    {
        return SaveJsonGenerator.Generate(new SaveSerializationGenerationOptions
        {
            GameAssemblyPath = game,
            ModAssemblyPaths = mods,
            ReferenceDirectories = [],
            OutputDirectory = PathOf(outputName ?? ("out-" + Guid.NewGuid().ToString("N"))),
            RootTypeName = root,
            TargetFramework = tfm,
            AssemblyName = assemblyName,
            Namespace = ns,
        });
    }

    private static string BuildGeneratedProject(SaveSerializationGenerationResult result)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(result.ProjectPath!)!,
        };
        psi.ArgumentList.Add("build");
        psi.ArgumentList.Add(result.ProjectPath!);
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("Release");
        psi.ArgumentList.Add("--nologo");
        psi.ArgumentList.Add("-v:minimal");
        using var process = Process.Start(psi)!;
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(180_000), "dotnet build timed out");
        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0, $"dotnet build failed ({process.ExitCode}):\n{stdout}\n{stderr}\n--- generated ---\n{File.ReadAllText(result.SourcePath!)}");
        string built = Path.Combine(Path.GetDirectoryName(result.ProjectPath!)!, "bin", "Release", "net11.0", "SaveSerialization.dll");
        Assert.True(File.Exists(built), "built SaveSerialization.dll not found: " + built);
        return built;
    }

    [Fact]
    public void Generate_EmptyOrInvalidOptions_ReturnsErrorsInsteadOfThrowing()
    {
        SaveSerializationGenerationResult empty = SaveJsonGenerator.Generate(new SaveSerializationGenerationOptions());
        Assert.False(empty.Success);
        Assert.NotEmpty(empty.Errors);

        string game = CreateSyntheticGame();
        SaveSerializationGenerationResult nullOut = SaveJsonGenerator.Generate(new SaveSerializationGenerationOptions
        {
            GameAssemblyPath = game,
            OutputDirectory = null!,
        });
        Assert.False(nullOut.Success);
        Assert.NotEmpty(nullOut.Errors);

        SaveSerializationGenerationResult nullMods = SaveJsonGenerator.Generate(new SaveSerializationGenerationOptions
        {
            GameAssemblyPath = game,
            OutputDirectory = PathOf("out-null-mods"),
            ModAssemblyPaths = null!,
            ReferenceDirectories = null!,
            TargetFramework = "net11.0",
        });
        Assert.True(nullMods.Success, string.Join("; ", nullMods.Errors));

        Assert.False(Generate(game, [], assemblyName: "A&B").Success);
        Assert.False(Generate(game, [], assemblyName: "../../escape").Success);
        Assert.False(Generate(game, [], tfm: "net11.0</TargetFramework>").Success);
        Assert.False(Generate(game, [], ns: "Bad Namespace").Success);
    }

    [Fact]
    public void GeneratedProject_Compiles_WithAuditFixShapes()
    {
        string game = CreateSyntheticGame();
        string netcode = CreateNetcodeStub();
        string mod = CreateAuditMod("ModAudit.dll", "ModAudit", game, netcode, includeAdvanced: true);
        SaveSerializationGenerationResult result = Generate(game, new[] { netcode, mod }, tfm: "net11.0");
        Assert.True(result.Success, string.Join("; ", result.Errors));
        string source = File.ReadAllText(result.SourcePath!);

        // A6-F12: init-only property uses reflection; required type uses GetUninitializedObject.
        Assert.Contains("ModAudit.InitItem", source);
        Assert.Contains("RuntimeHelpers.GetUninitializedObject(typeof(global::ModAudit.RequiredItem))", source);
        // A6-F17: keyword members are escaped in C# but keep their metadata name as JSON key.
        Assert.Contains("o.@event", source);
        Assert.Contains("\"event\"", source);
        Assert.Contains("o.@class", source);
        // A1-F12: DateTimeOffset is not emitted as an enum helper.
        Assert.DoesNotContain("ReadEnum_System_DateTimeOffset", source);
        // A1-F11 / A1-F17 / A6-F11: interface collections get concrete containers; Queue/Stack use Enqueue/Push.
        Assert.Contains("new global::System.Collections.Generic.List<string>()", source);
        Assert.Contains("new global::System.Collections.Generic.HashSet<int>()", source);
        Assert.Contains(".Enqueue(", source);
        Assert.Contains(".Push(", source);
        // A1-F18: wrapper around dictionary and wrappers as collection/dictionary elements.
        Assert.Contains("ReadWrapper_", source);
        // A6-F13: named-property XmlType root and local-stored RegisterSerializerType type.
        Assert.Contains("global::ModAudit.NamedRoot", source);
        Assert.Contains("global::ModAudit.RegisteredByLocal", source);
        // A1-F06 / A11-F15: unknown runtime derived types fall back to the runtime codec; warmup is a locked
        // completion protocol (not a flag set before warmup runs).
        Assert.Contains("WriteDynamicValue(w, o); return;", source);
        Assert.Contains("lock (__parallelWarmupLock)", source);
        Assert.Contains("SaveJsonDynamic.WarmupDynamicTypes();", source);
        // A1-F05 / A6-F07: same-named Helper.dll assemblies become two distinct references.
        string project = File.ReadAllText(result.ProjectPath!);
        Assert.Contains("<Reference Include=\"ModAudit\">", project);

        BuildGeneratedProject(result);
    }

    [Fact]
    public void SameFileNameDifferentAssemblies_ProjectReferencesBothAssemblyIdentities()
    {
        string game = CreateSyntheticGame();
        string netcode = CreateNetcodeStub();
        string modX = CreateAuditMod(Path.Combine("modX", "Helper.dll"), "ModX", game, netcode, includeAdvanced: false, ns: "ModX");
        string modY = CreateAuditMod(Path.Combine("modY", "Helper.dll"), "ModY", game, netcode, includeAdvanced: false, ns: "ModY");
        SaveSerializationGenerationResult result = Generate(game, new[] { netcode, modX, modY }, tfm: "net11.0");
        Assert.True(result.Success, string.Join("; ", result.Errors));
        string project = File.ReadAllText(result.ProjectPath!);
        Assert.Contains("<Reference Include=\"ModX\">", project);
        Assert.Contains("<Reference Include=\"ModY\">", project);
        Assert.DoesNotContain("<Reference Include=\"Helper\">", project);
        Assert.Contains("global::ModX.InitItem", File.ReadAllText(result.SourcePath!));
        Assert.Contains("global::ModY.InitItem", File.ReadAllText(result.SourcePath!));
        BuildGeneratedProject(result);
    }

    [Fact]
    public void CustomNamespace_RetemplatesRuntimeSources_AndCompiles()
    {
        string game = CreateSyntheticGame();
        SaveSerializationGenerationResult result = Generate(game, [], outputName: "out-custom-ns", tfm: "net11.0", ns: "Custom.Ns");
        Assert.True(result.Success, string.Join("; ", result.Errors));
        string runtimeDir = Path.Combine(Path.GetDirectoryName(result.SourcePath!)!, "Runtime");
        foreach (string file in Directory.GetFiles(runtimeDir, "*.cs"))
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotContain("namespace StardewMAPI.Nx.SaveSerialization", text);
            Assert.Contains("namespace Custom.Ns", text);
        }

        string source = File.ReadAllText(result.SourcePath!);
        Assert.Contains("namespace Custom.Ns.Generated", source);
        Assert.Contains("global::Custom.Ns.JsonOut", source);
        Assert.DoesNotContain("global::StardewMAPI.Nx.SaveSerialization.", source);
        BuildGeneratedProject(result);
    }

    [Fact]
    public void SameSimpleNameDifferentVersion_BothScanned_OnlyFirstReferencedAndProjectCompiles()
    {
        string game = CreateSyntheticGame();
        string netcode = CreateNetcodeStub();
        string v1 = CreateAuditMod("SharedV1.dll", "Shared", game, netcode, includeAdvanced: false, ns: "Shared1", version: "1.0.0.0");
        string v2 = CreateAuditMod("SharedV2.dll", "Shared", game, netcode, includeAdvanced: false, ns: "Shared2", version: "2.0.0.0");
        SaveSerializationGenerationResult result = Generate(game, new[] { netcode, v1, v2 }, tfm: "net11.0");
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(0, result.AssembliesSkippedDuplicate);
        string source = File.ReadAllText(result.SourcePath!);
        // Only the first same-simple-name assembly can be referenced by the generated C# project; the second is
        // routed through reflection plans instead of emitting uncompilable typed code.
        Assert.Contains("global::Shared1.InitItem", source);
        Assert.DoesNotContain("global::Shared2.InitItem", source);
        string project = File.ReadAllText(result.ProjectPath!);
        Assert.Contains("<Reference Include=\"Shared\">", project);
        Assert.Contains("SharedV1.dll", project);
        Assert.DoesNotContain("SharedV2.dll", project);
        BuildGeneratedProject(result);
    }

    private static TypeDefinition AddSubclassWithBaseCtor(ModuleDefinition module, string ns, string name, TypeReference baseType)
    {
        var type = new TypeDefinition(ns, name, TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit | TypeAttributes.AutoLayout, baseType);
        module.Types.Add(type);
        var ctor = new MethodDefinition(".ctor", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void) { HasThis = true };
        var baseCtor = new MethodReference(".ctor", module.TypeSystem.Void, baseType) { HasThis = true };
        ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
        ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Call, baseCtor));
        ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        type.Methods.Add(ctor);
        return type;
    }

    private string CreateRound2Mod()
    {
        string path = PathOf("ModRound2.dll");
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModRound2", new Version(1, 0, 0, 0)), "ModRound2.dll", ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "StardewValley", "Item", "StardewValley");
        var intType = module.TypeSystem.Int32;
        var str = module.TypeSystem.String;
        var voidType = module.TypeSystem.Void;

        // Interface + implementer (L6-F23).
        var iface = new TypeDefinition("ModRound2", "IModData", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        module.Types.Add(iface);
        var impl = AddClass(module, "ModRound2", "ModDataImpl");
        impl.Interfaces.Add(new InterfaceImplementation(iface));
        AddField(impl, "X", intType);

        // Abstract generic base + non-generic closed derived (L2-F12).
        var genBase = new TypeDefinition("ModRound2", "GenBase`1", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Abstract | TypeAttributes.BeforeFieldInit, module.TypeSystem.Object);
        genBase.GenericParameters.Add(new GenericParameter("T", genBase));
        module.Types.Add(genBase);
        AddField(genBase, "V", intType);
        var intDerived = AddClass(module, "ModRound2", "IntDerived", GenericOfType(genBase, intType));
        AddField(intDerived, "D", intType);

        // Open generic derived from Item; closed MyBox<int> referenced by HolderItem (L6-F24 / L2-F08).
        var myBox = new TypeDefinition("ModRound2", "MyBox`1", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, gameItem);
        var tp = new GenericParameter("T", myBox);
        myBox.GenericParameters.Add(tp);
        module.Types.Add(myBox);
        AddCtor(myBox);
        AddField(myBox, "Value", tp);

        // BCL collection/dictionary subclasses (L6-F22): call the BCL base parameterless ctor like real C# code.
        var savedMapBase = GenericOf(module, "System.Collections.Generic", "Dictionary`2", "System.Collections", str, intType);
        var savedMap = AddSubclassWithBaseCtor(module, "ModRound2", "SavedMap", savedMapBase);
        AddField(savedMap, "Version", intType);
        var savedListBase = GenericOf(module, "System.Collections.Generic", "List`1", "System.Collections", intType);
        var savedList = AddSubclassWithBaseCtor(module, "ModRound2", "SavedList", savedListBase);

        // BCL List subclass with a throwing static ctor (L7-F27 warmup guard).
        var throwingBag = AddSubclassWithBaseCtor(module, "ModRound2", "ThrowingBag", GenericOf(module, "System.Collections.Generic", "List`1", "System.Collections", intType));
        var cctor = new MethodDefinition(".cctor", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, voidType);
        var exCtor = new MethodReference(".ctor", voidType, ExtRef(module, "System", "InvalidOperationException", "System.Runtime")) { HasThis = true };
        cctor.Body.Instructions.Add(Instruction.Create(OpCodes.Newobj, exCtor));
        cctor.Body.Instructions.Add(Instruction.Create(OpCodes.Throw));
        throwingBag.Methods.Add(cctor);

        // Enum with an invalid C# member name (L7-F08).
        var weirdEnum = new TypeDefinition("ModRound2", "WeirdEnum", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.AnsiClass, ExtRef(module, "System", "Enum", "System.Runtime"));
        weirdEnum.Fields.Add(new FieldDefinition("value__", FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName, intType));
        weirdEnum.Fields.Add(new FieldDefinition("A-B", FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, weirdEnum) { Constant = 1 });
        weirdEnum.Fields.Add(new FieldDefinition("Ok", FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault, weirdEnum) { Constant = 2 });
        module.Types.Add(weirdEnum);

        // Type with injected/raw metadata name (L7-F08): must never reach generated source.
        var evil = new TypeDefinition("ModRound2", "Evil) { global::System.IO.File.WriteAllText(\"pwn.txt\", \"x\"); } private static void Dummy(object", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, gameItem);
        module.Types.Add(evil);
        AddCtor(evil);
        AddField(evil, "Pwn", intType);

        var holder = AddClass(module, "ModRound2", "HolderItem", gameItem);
        AddField(holder, "Data", iface);
        AddField(holder, "Box", GenericOfType(myBox, intType));
        AddField(holder, "Any", gameItem);
        AddField(holder, "Poly", GenericOfType(genBase, intType));
        AddField(holder, "Map", savedMap);
        AddField(holder, "List", savedList);
        AddField(holder, "Grid", new ArrayType(intType, 2));
        AddField(holder, "Throwing", throwingBag);
        AddField(holder, "Weird", weirdEnum);

        Save(asm, path);
        return path;
    }

    private string CreateBagMod()
    {
        string path = PathOf("ModBagOnly.dll");
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("ModBagOnly", new Version(1, 0, 0, 0)), "ModBagOnly.dll", ModuleKind.Dll);
        var module = asm.MainModule;
        var gameItem = ExtRef(module, "StardewValley", "Item", "StardewValley");
        var intType = module.TypeSystem.Int32;

        // Concrete ICollection<T> without public parameterless ctor (L1-F18 / L6-F27).
        var modBag = new TypeDefinition("ModBagOnly", "ModBag", TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit, module.TypeSystem.Object);
        modBag.Interfaces.Add(new InterfaceImplementation(GenericOf(module, "System.Collections.Generic", "ICollection`1", "System.Collections", intType)));
        module.Types.Add(modBag);
        var bagCtor = new MethodDefinition(".ctor", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void) { HasThis = true };
        bagCtor.Parameters.Add(new ParameterDefinition(intType));
        bagCtor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        modBag.Methods.Add(bagCtor);

        var holder = AddClass(module, "ModBagOnly", "BagHolder", gameItem);
        AddField(holder, "Bag", modBag);
        Save(asm, path);
        return path;
    }

    [Fact]
    public void GeneratedProject_Compiles_WithRound2Shapes()
    {
        string game = CreateSyntheticGame();
        string netcode = CreateNetcodeStub();
        string mod = CreateRound2Mod();
        string bagMod = CreateBagMod();
        SaveSerializationGenerationResult result = Generate(game, new[] { netcode, mod, bagMod }, tfm: "net11.0");
        Assert.True(result.Success, string.Join("; ", result.Errors));
        string source = File.ReadAllText(result.SourcePath!);

        // L7-F08: raw metadata names never reach generated source; invalid enum member skipped, valid one kept.
        Assert.DoesNotContain("pwn.txt", source);
        Assert.DoesNotContain("A-B", source);
        Assert.Contains("case \"Ok\":", source);

        // L6-F23: interface dispatch includes the concrete implementer.
        Assert.Contains("r.TypeIs(\"ModRound2.ModDataImpl\"u8)", source);
        // L6-F24 / L2-F08: closed generic derived model is emitted and dispatched from the base.
        Assert.Contains("global::ModRound2.MyBox<int>", source);
        Assert.Contains("r.TypeIs(\"ModRound2.MyBox`1<System.Int32>\"u8)", source);
        // L2-F12: non-generic derived of closed generic base is dispatched.
        Assert.Contains("global::ModRound2.GenBase<int>", source);
        Assert.Contains("r.TypeIs(\"ModRound2.IntDerived\"u8)", source);
        // L6-F22: BCL subclasses are typed collections/dictionaries, not plain structs.
        Assert.Contains("global::ModRound2.SavedMap", source);
        Assert.Contains("global::ModRound2.SavedList", source);
        // L6-F26 / L1-F18: reflected members store type specs instead of uncompilable assignments.
        Assert.Contains("\"Grid\"", source);
        Assert.Contains("global::ModBagOnly.BagHolder", source);
        Assert.Contains("\"Bag\"", source);
        // L7-F27: warmup is wrapped per type.
        Assert.Contains("RunClassConstructor(typeof(global::ModRound2.ThrowingBag).TypeHandle);", source);
        Assert.Contains("catch (global::System.Exception) { }", source);

        BuildGeneratedProject(result);
    }

    private static object? InvokeCodec(System.Reflection.Assembly ser, string method, Type argType, object arg)
    {
        Type codec = ser.GetType("StardewMAPI.Nx.SaveSerialization.SaveJsonCodec", throwOnError: true)!;
        System.Reflection.MethodInfo mi = codec.GetMethod(method, new[] { argType })!;
        try
        {
            return mi.Invoke(null, new object[] { arg });
        }
        catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static byte[] JsonContainer(string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        byte[] data = new byte[5 + body.Length];
        data[0] = (byte)'S';
        data[1] = (byte)'J';
        data[2] = (byte)'0';
        data[3] = (byte)'1';
        data[4] = 0;
        Buffer.BlockCopy(body, 0, data, 5, body.Length);
        return data;
    }

    private static object? DeserializeJson(System.Reflection.Assembly ser, string json)
    {
        try
        {
            return InvokeCodec(ser, "Deserialize", typeof(byte[]), JsonContainer(json));
        }
        catch (Exception ex)
        {
            throw new Xunit.Sdk.XunitException("Deserialize failed: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static Exception? TryInvokeCodec(System.Reflection.Assembly ser, string method, Type argType, object arg)
    {
        try
        {
            InvokeCodec(ser, method, argType, arg);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private static object? GetFieldValue(object target, string name) => target.GetType().GetField(name)!.GetValue(target);

    private sealed class EndlessStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => count;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void GeneratedCodec_Round2RuntimeCases()
    {
        string game = CreateSyntheticGame();
        SaveSerializationGenerationResult result = Generate(game, [], tfm: "net11.0");
        Assert.True(result.Success, string.Join("; ", result.Errors));
        string built = BuildGeneratedProject(result);
        var alc = new AssemblyLoadContext("sj-round2-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            alc.LoadFromAssemblyPath(game);
            alc.Resolving += (ctx, name) => ctx.Assemblies.FirstOrDefault(a => string.Equals(a.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase));
            System.Reflection.Assembly ser = alc.LoadFromAssemblyPath(built);
            const string root = "\"$type\":\"StardewValley.SaveGame\"";

            // L2-F02 / L10-F12: null value-type struct leaves default and does not desync following members.
            object? save = DeserializeJson(ser, "{" + root + ",\"player\":null,\"locations\":[],\"Pos\":null,\"Year\":7}");
            Assert.NotNull(save);
            Assert.Equal(7, GetFieldValue(save!, "Year"));
            object pos = GetFieldValue(save!, "Pos")!;
            Assert.Equal(0, GetFieldValue(pos, "X"));
            Assert.Equal(0, GetFieldValue(pos, "Y"));

            // L6-F25: null dictionary values and nested collection nulls survive load.
            save = DeserializeJson(ser, "{" + root + ",\"player\":null,\"locations\":[],\"namedItems\":{\"a\":null,\"b\":{\"$type\":\"StardewValley.Item\",\"Id\":5}},\"nestedInts\":[null,[1,2]]}");
            var dict = (System.Collections.IDictionary)GetFieldValue(save!, "namedItems")!;
            Assert.Equal(2, dict.Count);
            Assert.Null(dict["a"]);
            Assert.Equal(5, GetFieldValue(dict["b"]!, "Id"));
            var nested = (System.Collections.IList)GetFieldValue(save!, "nestedInts")!;
            Assert.Equal(2, nested.Count);
            Assert.Null(nested[0]);
            var inner = (System.Collections.IList)nested[1]!;
            Assert.Equal(1, inner[0]);
            Assert.Equal(2, inner[1]);

            // L1-F16: structural root container mismatches throw (so TryReadSaveFile falls back to _old).
            Exception? locErr = TryInvokeCodec(ser, "Deserialize", typeof(byte[]), JsonContainer("{" + root + ",\"locations\":{}}"));
            Assert.NotNull(locErr);
            Assert.Equal("SaveJsonFormatException", locErr!.GetType().Name);
            Exception? playerErr = TryInvokeCodec(ser, "Deserialize", typeof(byte[]), JsonContainer("{" + root + ",\"player\":123}"));
            Assert.NotNull(playerErr);
            Assert.Equal("SaveJsonFormatException", playerErr!.GetType().Name);

            // L10-F11: a malformed location element is dropped; valid locations are kept.
            save = DeserializeJson(ser, "{" + root + ",\"player\":null,\"locations\":[42,{\"$type\":\"StardewValley.GameLocation\",\"Name\":\"Keep\"}]}");
            var locs = (System.Collections.IList)GetFieldValue(save!, "locations")!;
            Assert.Single(locs);
            Assert.Equal("Keep", GetFieldValue(locs[0]!, "Name"));

            // L8-F11 / L10-F13: Deserialize(Stream) is bounded (covers game-inflated legacy zlib streams).
            Exception? streamErr = TryInvokeCodec(ser, "Deserialize", typeof(Stream), new EndlessStream());
            Assert.NotNull(streamErr);
            Assert.Equal("SaveJsonFormatException", streamErr!.GetType().Name);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Fact]
    public void GeneratedCodec_Round2DerivedInterfaceAndCollectionSubclasses_RoundTrip()
    {
        string game = CreateSyntheticGame();
        string netcode = CreateNetcodeStub();
        string mod = CreateRound2Mod();
        SaveSerializationGenerationResult result = Generate(game, new[] { netcode, mod }, tfm: "net11.0");
        Assert.True(result.Success, string.Join("; ", result.Errors));
        string built = BuildGeneratedProject(result);
        var alc = new AssemblyLoadContext("sj-round2mx-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            System.Reflection.Assembly gameAsm = alc.LoadFromAssemblyPath(game);
            alc.Resolving += (ctx, name) =>
            {
                foreach (System.Reflection.Assembly a in ctx.Assemblies)
                {
                    if (string.Equals(a.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase)) return a;
                }

                if (name.Name == "ModRound2") return ctx.LoadFromAssemblyPath(mod);
                return null;
            };
            System.Reflection.Assembly modAsm = alc.LoadFromAssemblyPath(mod);
            System.Reflection.Assembly ser = alc.LoadFromAssemblyPath(built);

            Type gameType = gameAsm.GetType("StardewValley.SaveGame", throwOnError: true)!;
            Type itemType = gameAsm.GetType("StardewValley.Item", throwOnError: true)!;
            object save = Activator.CreateInstance(gameType)!;

            Type holderType = modAsm.GetType("ModRound2.HolderItem", throwOnError: true)!;
            object holder = Activator.CreateInstance(holderType)!;
            Type implType = modAsm.GetType("ModRound2.ModDataImpl", throwOnError: true)!;
            object impl = Activator.CreateInstance(implType)!;
            implType.GetField("X")!.SetValue(impl, 7);
            holderType.GetField("Data")!.SetValue(holder, impl);

            Type myBoxInt = modAsm.GetType("ModRound2.MyBox`1", throwOnError: true)!.MakeGenericType(typeof(int));
            object box = Activator.CreateInstance(myBoxInt)!;
            myBoxInt.GetField("Value")!.SetValue(box, 5);
            holderType.GetField("Box")!.SetValue(holder, box);
            holderType.GetField("Any")!.SetValue(holder, box);

            Type genBaseInt = modAsm.GetType("ModRound2.GenBase`1", throwOnError: true)!.MakeGenericType(typeof(int));
            Type intDerivedType = modAsm.GetType("ModRound2.IntDerived", throwOnError: true)!;
            object derived = Activator.CreateInstance(intDerivedType)!;
            genBaseInt.GetField("V")!.SetValue(derived, 1);
            intDerivedType.GetField("D")!.SetValue(derived, 2);
            holderType.GetField("Poly")!.SetValue(holder, derived);

            Type savedMapType = modAsm.GetType("ModRound2.SavedMap", throwOnError: true)!;
            object map = Activator.CreateInstance(savedMapType)!;
            ((System.Collections.IDictionary)map)["k"] = 3;
            holderType.GetField("Map")!.SetValue(holder, map);
            Type savedListType = modAsm.GetType("ModRound2.SavedList", throwOnError: true)!;
            object list = Activator.CreateInstance(savedListType)!;
            ((System.Collections.IList)list).Add(4);
            holderType.GetField("List")!.SetValue(holder, list);

            var items = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(itemType))!;
            items.Add(holder);
            gameType.GetField("items")!.SetValue(save, items);

            Type codec = ser.GetType("StardewMAPI.Nx.SaveSerialization.SaveJsonCodec", throwOnError: true)!;
            byte[] bytes;
            try
            {
                bytes = (byte[])codec.GetMethod("Serialize", new[] { gameType, typeof(bool) })!.Invoke(null, new object[] { save, false })!;
            }
            catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw new Xunit.Sdk.XunitException("Serialize failed: " + ex.InnerException.GetType().Name + ": " + ex.InnerException.Message);
            }

            object? save2 = InvokeCodec(ser, "Deserialize", typeof(byte[]), bytes);
            Assert.NotNull(save2);
            var items2 = (System.Collections.IList)GetFieldValue(save2!, "items")!;
            Assert.Single(items2);
            object holder2 = items2[0]!;

            // L6-F23: interface-typed member round-trips as its concrete implementer.
            object data2 = holderType.GetField("Data")!.GetValue(holder2)!;
            Assert.Equal(implType, data2.GetType());
            Assert.Equal(7, implType.GetField("X")!.GetValue(data2));

            // L6-F24 / L2-F08: closed generic derived stored in concrete and base slots.
            object box2 = holderType.GetField("Box")!.GetValue(holder2)!;
            Assert.Equal(myBoxInt, box2.GetType());
            Assert.Equal(5, myBoxInt.GetField("Value")!.GetValue(box2));
            object any2 = holderType.GetField("Any")!.GetValue(holder2)!;
            Assert.Equal(myBoxInt, any2.GetType());
            Assert.Equal(5, myBoxInt.GetField("Value")!.GetValue(any2));

            // L2-F12: non-generic derived of a closed generic base.
            object poly2 = holderType.GetField("Poly")!.GetValue(holder2)!;
            Assert.Equal(intDerivedType, poly2.GetType());
            Assert.Equal(1, genBaseInt.GetField("V")!.GetValue(poly2));
            Assert.Equal(2, intDerivedType.GetField("D")!.GetValue(poly2));

            // L6-F22: BCL dictionary/list subclass contents round-trip.
            object map2 = holderType.GetField("Map")!.GetValue(holder2)!;
            Assert.Equal(savedMapType, map2.GetType());
            Assert.Equal(3, ((System.Collections.IDictionary)map2)["k"]);
            object list2 = holderType.GetField("List")!.GetValue(holder2)!;
            Assert.Equal(savedListType, list2.GetType());
            Assert.Equal(4, ((System.Collections.IList)list2)[0]);
        }
        finally
        {
            alc.Unload();
        }
    }
}
