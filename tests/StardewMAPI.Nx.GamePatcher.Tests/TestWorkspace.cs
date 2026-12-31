using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.GamePatcher.Tests;

/// <summary>Per-test temporary workspace with helper paths for a synthetic game directory and outputs.</summary>
internal sealed class TestWorkspace : IDisposable
{
    public TestWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.GamePatcher.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public static string FixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureGame.dll");

    public static string NewtonsoftFixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "Newtonsoft.Json.dll");

    public static string ContentReadersFixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "ContentReaders.dll");

    public static string SystemPrivateXmlFixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureSystemPrivateXml.dll");

    public static string StardewModdingApiFixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "StardewModdingAPI.dll");

    public static string ModContentImagesFixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "StardewMAPI.Nx.ModContent.dll");

    public static string JitEmitFixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureJitEmit.dll");

    public static string GlyphDirectReadFixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureGlyphDirectRead.dll");
    public static string SystemDiagnosticsProcessFixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureSystemDiagnosticsProcess.dll");
    public static string XtileFixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, "xTile.dll");

    public static string LibraryAssemblyPath => typeof(GamePatcher).Assembly.Location;

    public string PathOf(string relativePath) => Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Creates <c>game/FixtureGame.dll</c> as a copy of the built fixture assembly and returns its path.</summary>
    public string CopyFixtureToGameDirectory(string fileName = "FixtureGame.dll", byte[]? bytes = null)
    {
        string directory = PathOf("game");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, fileName);
        File.WriteAllBytes(target, bytes ?? File.ReadAllBytes(FixtureAssemblyPath));
        return target;
    }

    /// <summary>Creates <c>game/FixtureJitEmit.dll</c> as a copy of the built fixture assembly and returns its path.</summary>
    public string CopyJitEmitFixtureToGameDirectory(string fileName = "FixtureJitEmit.dll", byte[]? bytes = null)
    {
        string directory = PathOf("game");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, fileName);
        File.WriteAllBytes(target, bytes ?? File.ReadAllBytes(JitEmitFixtureAssemblyPath));
        return target;
    }

    /// <summary>Creates <c>game/Newtonsoft.Json.dll</c> as a copy of the built Newtonsoft fixture assembly and returns its path.</summary>
    public string CopyNewtonsoftFixtureToGameDirectory(string fileName = "Newtonsoft.Json.dll", byte[]? bytes = null)
    {
        string directory = PathOf("game");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, fileName);
        File.WriteAllBytes(target, bytes ?? File.ReadAllBytes(NewtonsoftFixtureAssemblyPath));
        return target;
    }

    /// <summary>Creates <c>game/xTile.dll</c> as a copy of the built xTile fixture assembly and returns its path.</summary>
    public string CopyXtileFixtureToGameDirectory(string fileName = "xTile.dll", byte[]? bytes = null)
    {
        string directory = PathOf("game");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, fileName);
        File.WriteAllBytes(target, bytes ?? File.ReadAllBytes(XtileFixtureAssemblyPath));
        return target;
    }

    /// <summary>Creates <c>game/StardewModdingAPI.dll</c> as a copy of the built SMAPI fixture assembly and returns its path.</summary>
    public string CopyStardewModdingApiFixtureToGameDirectory(string fileName = "StardewModdingAPI.dll", byte[]? bytes = null)
    {
        string directory = PathOf("game");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, fileName);
        File.WriteAllBytes(target, bytes ?? File.ReadAllBytes(StardewModdingApiFixtureAssemblyPath));
        return target;
    }

    /// <summary>Copies the fixture <c>StardewMAPI.Nx.ModContent.dll</c> to a workspace path and returns it.</summary>
    public string CopyModContentImagesFixtureTo(string relativePath, byte[]? bytes = null)
    {
        string path = PathOf(relativePath);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(path, bytes ?? File.ReadAllBytes(ModContentImagesFixtureAssemblyPath));
        return path;
    }

    /// <summary>Creates the output directory and returns its path.</summary>
    public string CreateOutputDirectory(string relativePath = "out")
    {
        string directory = PathOf(relativePath);
        Directory.CreateDirectory(directory);
        return directory;
    }

    public string CreateDirectory(string relativePath)
    {
        string directory = PathOf(relativePath);
        Directory.CreateDirectory(directory);
        return directory;
    }

    public string CreateFile(string relativePath, string content)
    {
        string path = PathOf(relativePath);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content);
        return path;
    }

    public static string Sha256OfFile(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>Writes a synthetic SaveSerialization helper DLL with the codec type/signatures inspected by json-saves.</summary>
    public static string CreateSaveSerializationHelper(
        string path,
        Version? version = null,
        string assemblyName = GamePatchCatalog.SaveSerializationAssemblyName,
        bool validSignatures = true)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using AssemblyDefinition assembly = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition(assemblyName, version ?? new Version(0, 1, 0, 0)),
            Path.GetFileNameWithoutExtension(path),
            ModuleKind.Dll);
        ModuleDefinition module = assembly.MainModule;
        var saveGame = new TypeReference("StardewValley", "SaveGame", module, module.TypeSystem.CoreLibrary);
        var stream = new TypeReference("System.IO", "Stream", module, module.TypeSystem.CoreLibrary);
        var codec = new TypeDefinition(
            "StardewMAPI.Nx.SaveSerialization",
            "SaveJsonCodec",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
            module.TypeSystem.Object);
        module.Types.Add(codec);

        if (validSignatures)
        {
            var write = new MethodDefinition("Write", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Void);
            write.Parameters.Add(new ParameterDefinition("stream", ParameterAttributes.None, stream));
            write.Parameters.Add(new ParameterDefinition("save", ParameterAttributes.None, saveGame));
            CreateIl(write).Emit(OpCodes.Ret);
            codec.Methods.Add(write);

            var deserialize = new MethodDefinition("Deserialize", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, saveGame);
            deserialize.Parameters.Add(new ParameterDefinition("stream", ParameterAttributes.None, stream));
            Mono.Cecil.Cil.ILProcessor il = CreateIl(deserialize);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
            codec.Methods.Add(deserialize);
        }
        else
        {
            var deserialize = new MethodDefinition("Deserialize", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, saveGame);
            deserialize.Parameters.Add(new ParameterDefinition("stream", ParameterAttributes.None, stream));
            Mono.Cecil.Cil.ILProcessor il = CreateIl(deserialize);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
            codec.Methods.Add(deserialize);
        }

        assembly.Write(path);
        return path;

        static Mono.Cecil.Cil.ILProcessor CreateIl(MethodDefinition method)
        {
            method.Body = new Mono.Cecil.Cil.MethodBody(method) { MaxStackSize = 1 };
            return method.Body.GetILProcessor();
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of temp fixture directory (a collectible AssemblyLoadContext may still map the file).
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of temp fixture directory.
        }
    }
}
