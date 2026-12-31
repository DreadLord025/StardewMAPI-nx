using System.Globalization;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StardewMAPI.Nx.SaveSerialization;

/// <summary>Options for one <see cref="SaveJsonGenerator.Generate"/> run.</summary>
public sealed record SaveSerializationGenerationOptions
{
    public string GameAssemblyPath { get; init; } = string.Empty;
    public IReadOnlyList<string> ModAssemblyPaths { get; init; } = [];
    public IReadOnlyList<string> ReferenceDirectories { get; init; } = [];
    public string OutputDirectory { get; init; } = string.Empty;
    public string RootTypeName { get; init; } = "StardewValley.SaveGame";
    public string TargetFramework { get; init; } = "net9.0";
    public string AssemblyName { get; init; } = "SaveSerialization";
    public string Namespace { get; init; } = "StardewMAPI.Nx.SaveSerialization";
}

/// <summary>Result of a generation run.</summary>
public sealed record SaveSerializationGenerationResult
{
    public bool Success { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public string? SourcePath { get; init; }
    public string? ProjectPath { get; init; }
    public int TypeCount { get; init; }
    public int MemberCount { get; init; }
    /// <summary>Assemblies loaded into the scanner (game + unique mod identities).</summary>
    public int AssembliesLoaded { get; init; }
    /// <summary>Mod DLLs skipped because their assembly identity was already loaded.</summary>
    public int AssembliesSkippedDuplicate { get; init; }
    /// <summary>Mod files skipped because they are not readable managed assemblies (native DLLs, corrupt files).</summary>
    public int AssembliesSkippedInvalid { get; init; }
    /// <summary>Types skipped because another loaded assembly already defines the same full name.</summary>
    public int DuplicateTypesSkipped { get; init; }
}

/// <summary>
/// Reads the game assembly (and optional baked-mod assemblies) with Cecil and emits a reflection-free typed JSON
/// serializer (<c>GeneratedSaveJson.g.cs</c>) plus a compilable project. The generated code uses the small runtime
/// codec in <c>Runtime/</c> (no System.Text.Json, no Newtonsoft, no runtime reflection).
/// </summary>
public static class SaveJsonGenerator
{
    public const string SourceFileName = "GeneratedSaveJson.g.cs";
    public const string ProjectFileName = "SaveSerialization.csproj";
    public const string RuntimeFolderName = "Runtime";

    private const string DefaultNamespace = "StardewMAPI.Nx.SaveSerialization";
    internal static readonly HashSet<string> ReservedKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long",
        "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public",
        "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch",
        "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void",
        "volatile", "while",
    };

    public static SaveSerializationGenerationResult Generate(SaveSerializationGenerationOptions options)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        if (options is null)
        {
            errors.Add("Generation options are required.");
            return new SaveSerializationGenerationResult { Errors = errors };
        }

        if (string.IsNullOrWhiteSpace(options.GameAssemblyPath)) errors.Add("Game assembly path is required.");
        if (string.IsNullOrWhiteSpace(options.OutputDirectory)) errors.Add("Output directory is required.");
        if (string.IsNullOrWhiteSpace(options.RootTypeName)) errors.Add("Root type name is required.");
        ValidateOptionNames(options, errors);
        if (errors.Count > 0) return new SaveSerializationGenerationResult { Errors = errors };
        try
        {
            string gamePath;
            string outputDir;
            try
            {
                gamePath = Path.GetFullPath(options.GameAssemblyPath);
                outputDir = Path.GetFullPath(options.OutputDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                errors.Add(ex.Message);
                return new SaveSerializationGenerationResult { Errors = errors };
            }

            if (!File.Exists(gamePath)) errors.Add($"Game assembly not found: {gamePath}");
            if (errors.Count > 0) return new SaveSerializationGenerationResult { Errors = errors };

            IReadOnlyList<string> modPaths = options.ModAssemblyPaths ?? [];
            IReadOnlyList<string> referenceDirs = options.ReferenceDirectories ?? [];
            var warningSet = new HashSet<string>(StringComparer.Ordinal);
            var loadPaths = new List<string>();
            foreach (string rdir in referenceDirs)
            {
                if (string.IsNullOrWhiteSpace(rdir) || !Directory.Exists(rdir)) continue;
                foreach (string dll in Directory.GetFiles(rdir, "*.dll"))
                {
                    if (string.Equals(Path.GetFullPath(dll), gamePath, StringComparison.OrdinalIgnoreCase)) continue;
                    string stem = Path.GetFileNameWithoutExtension(dll);
                    if (stem.StartsWith("System.", StringComparison.Ordinal) || stem is "Mono.Cecil" or "SkiaSharp" or "netstandard" or "mscorlib") continue;
                    // The game managed folder holds ~60 native/api-set DLLs; skip them before the scanner so they
                    // are neither loaded nor counted as skipped mod assemblies.
                    if (!ProjectBuilder.IsManagedAssembly(dll)) continue;
                    loadPaths.Add(dll);
                }
            }
            // Real reference assemblies load before mod-bundled copies so a mod cannot shadow them by identity.
            loadPaths.AddRange(modPaths);
            var scanner = new Scanner(gamePath, loadPaths, warningSet);
            foreach (string rdir in referenceDirs) if (!string.IsNullOrWhiteSpace(rdir)) scanner.ExtraDirs.Add(rdir);
            TypeReference root = scanner.FindType(options.RootTypeName) ?? throw new InvalidOperationException($"Root type '{options.RootTypeName}' was not found.");
            var emitter = new Emitter(scanner, options, warningSet);
            string source = emitter.Emit(root);
            // Collected after Emit: member/derived-type warnings are produced while scanning models.
            warnings = warningSet.OrderBy(w => w, StringComparer.Ordinal).ToList();
            if (scanner.Errors.Count > 0)
            {
                errors.AddRange(scanner.Errors);
                return new SaveSerializationGenerationResult { Errors = errors, Warnings = warnings };
            }

            Directory.CreateDirectory(outputDir);
            string runtimeDir = Path.Combine(outputDir, RuntimeFolderName);
            Directory.CreateDirectory(runtimeDir);
            foreach (string name in new[] { "JsonOut.cs", "JsonIn.cs", "SaveJsonCodec.cs", "SaveJsonParallel.cs", "SaveJsonDynamic.cs" })
            {
                using Stream? stream = typeof(SaveJsonGenerator).Assembly.GetManifestResourceStream("Runtime." + name);
                if (stream is null) throw new InvalidOperationException($"Embedded runtime source 'Runtime.{name}' was not found.");
                using var reader = new StreamReader(stream);
                string runtimeSource = reader.ReadToEnd();
                if (!string.Equals(options.Namespace, DefaultNamespace, StringComparison.Ordinal))
                {
                    // The embedded runtime sources declare the default namespace: re-template them so a custom
                    // generated namespace still compiles into a self-consistent assembly.
                    runtimeSource = runtimeSource.Replace(DefaultNamespace, options.Namespace);
                }

                File.WriteAllText(Path.Combine(runtimeDir, name), runtimeSource);
            }

            string sourcePath = Path.Combine(outputDir, SourceFileName);
            File.WriteAllText(sourcePath, source);
            string projectPath = Path.Combine(outputDir, ProjectFileName);
            File.WriteAllText(projectPath, ProjectBuilder.WriteProject(options, outputDir, runtimeDir));
            return new SaveSerializationGenerationResult
            {
                Success = true,
                Errors = errors,
                Warnings = warnings,
                SourcePath = sourcePath,
                ProjectPath = projectPath,
                TypeCount = emitter.StructCount,
                MemberCount = emitter.MemberCount,
                AssembliesLoaded = scanner.LoadedAssemblyCount,
                AssembliesSkippedDuplicate = scanner.SkippedDuplicateAssemblyCount,
                AssembliesSkippedInvalid = scanner.SkippedInvalidAssemblyCount,
                DuplicateTypesSkipped = scanner.SkippedDuplicateTypeCount,
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException or BadImageFormatException or ArgumentException or PathTooLongException or System.Security.SecurityException)
        {
            errors.Add(ex.Message);
            return new SaveSerializationGenerationResult { Errors = errors, Warnings = warnings };
        }
    }

    private static void ValidateOptionNames(SaveSerializationGenerationOptions options, List<string> errors)
    {
        string? tfm = options.TargetFramework;
        if (string.IsNullOrWhiteSpace(tfm) || tfm.Length > 64 || !char.IsLetterOrDigit(tfm[0])
            || tfm.Any(static c => !(char.IsLetterOrDigit(c) || c is '.' or '-')))
        {
            errors.Add($"Invalid target framework '{tfm}'.");
        }

        string? assemblyName = options.AssemblyName;
        if (string.IsNullOrWhiteSpace(assemblyName) || assemblyName.Length > 128
            || !(char.IsLetter(assemblyName[0]) || assemblyName[0] == '_')
            || assemblyName.Any(static c => !(char.IsLetterOrDigit(c) || c is '_' or '.' or '-'))
            || assemblyName.Contains("..", StringComparison.Ordinal)
            || !string.Equals(Path.GetFileName(assemblyName), assemblyName, StringComparison.Ordinal))
        {
            errors.Add($"Invalid assembly name '{assemblyName}'.");
        }

        string? ns = options.Namespace;
        if (!IsValidNamespace(ns))
        {
            errors.Add($"Invalid namespace '{ns}'.");
        }
    }

    private static bool IsValidNamespace(string? ns)
    {
        if (string.IsNullOrWhiteSpace(ns) || ns.Length > 256) return false;
        foreach (string part in ns.Split('.'))
        {
            if (part.Length == 0) return false;
            if (!(char.IsLetter(part[0]) || part[0] == '_')) return false;
            for (int i = 1; i < part.Length; i++)
            {
                if (!(char.IsLetterOrDigit(part[i]) || part[i] == '_')) return false;
            }

            if (ReservedKeywords.Contains(part)) return false;
        }

        return true;
    }
}

internal enum JsonKind
{
    String, Bool, Int64, UInt64, Single, Double, Decimal, Char, Guid, TimeSpan, DateTime,
    Enum, Nullable, Struct, ScalarWrapper, Collection, Dictionary, Dynamic, Reflection,
}

internal sealed class KindInfo
{
    public JsonKind Kind;
    public string CsType = string.Empty;
    public TypeReference Type = null!;
    public KindInfo? Inner;
    public KindInfo? Elem;
    public KindInfo? Key;
    public KindInfo? Val;
    public bool IsValueType;
    public bool ArrayTarget;
    public bool CanAssignCollection;
    public bool HasDefaultCtor;
    public string? NewCs; // concrete container type for settable interface / non-default-constructible collection members
    public string? FillMethod; // "Indexer", "Add", "Batch", "Enqueue" or "Push"
    public string? BatchCs;
    public bool DictKvEnum;
    public bool DirectAdd;
    public string? TypeKey;
}

internal sealed class MemberModel
{
    public string Name = string.Empty;
    public TypeReference Type = null!;
    public KindInfo Kind = null!;
    public string DeclaringCsType = string.Empty;
    public TypeReference DeclaringType = null!;
    public string DeclaringFullName = string.Empty;
    public string DeclaringAssembly = string.Empty;
    public bool CanSet;
    public bool IsField;
    public bool ReflectiveAccess; // init-only property: read/written through reflection (no CS8852)
    public string? ShouldSerialize;
}

internal sealed class ReflectiveDerivedEntry
{
    public string WireFullName = string.Empty;
    public string ClrFullName = string.Empty;
    public string AssemblyName = string.Empty;
}

internal sealed class TypeModel
{
    public string Key = string.Empty;
    public string CsType = string.Empty;
    public TypeReference Type = null!;
    public string FullName = string.Empty;
    public string ClrFullName = string.Empty;
    public string AssemblyName = string.Empty;
    public string Origin = string.Empty;
    public bool IsValueType;
    public bool IsAbstract;
    public bool Reflective;
    public bool UseUninitialized;
    public List<MemberModel> Members = new();
    public List<string> DerivedFullNames = new();
    public List<ReflectiveDerivedEntry> ReflectiveDerived = new();
}

internal sealed class Scanner
{
    private readonly Dictionary<string, AssemblyDefinition> _assemblies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TypeDefinition> _typesByFullName = new(StringComparer.Ordinal);
    private readonly List<TypeDefinition> _allTypes = new();
    private readonly Dictionary<TypeDefinition, int> _typeOrder = new();
    private readonly HashSet<string> _warnings;
    private readonly Dictionary<string, int> _duplicateAssemblies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _duplicateTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AssemblyDefinition> _simpleNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<AssemblyDefinition> _shadowedAssemblies = new();
    private Dictionary<TypeDefinition, List<TypeDefinition>>? _directDerived;
    public readonly Dictionary<string, KindInfo> KindCache = new(StringComparer.Ordinal);
    public readonly Dictionary<string, TypeModel> StructModels = new(StringComparer.Ordinal);
    public readonly Queue<TypeReference> StructQueue = new();
    public readonly List<string> Errors = new();
    public string CurrentContext = string.Empty;
    public int LoadedAssemblyCount { get; private set; }
    public int SkippedDuplicateAssemblyCount { get; private set; }
    public int SkippedInvalidAssemblyCount { get; private set; }
    public int SkippedDuplicateTypeCount { get; private set; }

    public Scanner(string gamePath, IReadOnlyList<string> modPaths, HashSet<string> warnings)
    {
        _warnings = warnings;
        Load(gamePath);
        foreach (string mod in modPaths)
        {
            if (!string.IsNullOrWhiteSpace(mod) && File.Exists(mod)) Load(mod);
        }
        if (SkippedDuplicateAssemblyCount > 0)
        {
            // One aggregated warning instead of one per copy: 40-100 mods often bundle the same helper library.
            _warnings.Add($"Skipped {SkippedDuplicateAssemblyCount} duplicate mod assembly load(s) (assembly identity already loaded; first wins): {Summarize(_duplicateAssemblies)}");
        }
        if (SkippedDuplicateTypeCount > 0)
        {
            _warnings.Add($"Skipped {SkippedDuplicateTypeCount} duplicate type(s) (full name already defined by the game or an earlier assembly; first wins): {Summarize(_duplicateTypes)}");
        }
    }

    private static string Summarize(Dictionary<string, int> counts)
    {
        var items = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(8)
            .Select(kv => kv.Value > 1 ? $"{kv.Key} x{kv.Value}" : kv.Key);
        string text = string.Join(", ", items);
        return counts.Count > 8 ? text + $", ... (+{counts.Count - 8} more)" : text;
    }

    private void Load(string path)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        foreach (string extra in ExtraDirs) resolver.AddSearchDirectory(extra);
        AssemblyDefinition asm;
        try { asm = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Deferred, InMemory = true }); }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Native DLLs bundled in mod folders (libSkiaSharp.dll, SDL2.dll, ...) and unreadable files are not assemblies.
            SkippedInvalidAssemblyCount++;
            return;
        }

        // First loaded wins: the game assembly is loaded before mods / reference-dir copies, so a mod-bundled copy
        // of a game or framework assembly cannot shadow the real one (or inject duplicate types). Deduplicate by
        // full assembly identity (name + version + culture + public key token), not by simple name: two mods may
        // legitimately ship different assemblies whose files/names collide.
        string identityKey = asm.Name.FullName;
        if (_assemblies.ContainsKey(identityKey))
        {
            SkippedDuplicateAssemblyCount++;
            string identity = asm.Name.Name;
            _duplicateAssemblies[identity] = _duplicateAssemblies.TryGetValue(identity, out int count) ? count + 1 : 1;
            asm.Dispose();
            return;
        }

        _assemblies[identityKey] = asm;
        string simpleName = asm.Name.Name;
        if (_simpleNames.TryGetValue(simpleName, out AssemblyDefinition? firstWithName))
        {
            if (!ReferenceEquals(firstWithName, asm))
            {
                // The C# compiler cannot reference two assemblies with the same simple name at once. Keep loading
                // this assembly for discovery/reflection plans, but never emit its types as typed C# code.
                _shadowedAssemblies.Add(asm);
            }
        }
        else
        {
            _simpleNames[simpleName] = asm;
        }

        LoadedAssemblyCount++;
        foreach (TypeDefinition type in asm.MainModule.GetTypes())
        {
            // Skip compiler-generated names and metadata names that are not valid C# identifiers: emitting them
            // would inject raw text into the generated source (compile errors / code injection).
            if (type.FullName.Contains('<') || !IsValidTypeFullName(type.FullName)) continue;
            if (_typesByFullName.TryAdd(type.FullName, type))
            {
                _typeOrder[type] = _allTypes.Count;
                _allTypes.Add(type);
            }
            else if (type.IsPublic || type.IsNestedPublic)
            {
                // A later mod (or bundled library) redefines an existing public full name: FindType/StructModels
                // are keyed by full name, so keep the first definition and do not index the duplicate for
                // derived-type scans. Compiler-generated internal attributes (EmbeddedAttribute, NullableAttribute,
                // ...) are expected to collide in every assembly and are not reported.
                SkippedDuplicateTypeCount++;
                _duplicateTypes[type.FullName] = _duplicateTypes.TryGetValue(type.FullName, out int tcount) ? tcount + 1 : 1;
            }
        }
    }

    public List<string> ExtraDirs { get; } = new();

    public TypeReference? FindType(string fullName)
    {
        if (_typesByFullName.TryGetValue(fullName, out TypeDefinition? def))
        {
            return def;
        }

        // "Namespace.Type+Nested" or "Namespace.Type/Nested" both map to Cecil's "/" form.
        string cecil = fullName.Replace('+', '/');
        return _typesByFullName.TryGetValue(cecil, out def) ? def : null;
    }

    public TypeDefinition? ResolveDef(TypeReference tr)
    {
        while (true)
        {
            if (tr is TypeDefinition td) return td;
            if (tr is GenericInstanceType git) { tr = git.ElementType; continue; }
            if (tr is ArrayType arr) { tr = arr.ElementType; continue; }
            if (tr is ByReferenceType br) { tr = br.ElementType; continue; }
            break;
        }

        if (_typesByFullName.TryGetValue(tr.FullName, out TypeDefinition? def)) return def;
        return null;
    }

    public static string FullNameOf(TypeReference tr)
    {
        if (tr is GenericInstanceType git)
        {
            var sb = new StringBuilder(git.ElementType.FullName);
            sb.Append('<');
            for (int i = 0; i < git.GenericArguments.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(FullNameOf(git.GenericArguments[i]));
            }

            sb.Append('>');
            return sb.ToString();
        }

        if (tr is ArrayType arr) return FullNameOf(arr.ElementType) + "[" + new string(',', arr.Rank - 1) + "]";
        return tr.FullName.Replace('/', '.');
    }

    public static string EscapeIdent(string name) => SaveJsonGenerator.ReservedKeywords.Contains(name) ? "@" + name : name;

    private static string EscapeFullName(string full)
    {
        string[] parts = full.Split('.');
        for (int i = 0; i < parts.Length; i++) parts[i] = EscapeIdent(parts[i]);
        return string.Join(".", parts);
    }

    internal static bool IsValidIdentifier(string name)
    {
        if (string.IsNullOrEmpty(name) || !(char.IsLetter(name[0]) || name[0] == '_')) return false;
        for (int i = 1; i < name.Length; i++)
        {
            if (!(char.IsLetterOrDigit(name[i]) || name[i] == '_')) return false;
        }

        return true;
    }

    internal static bool IsValidTypeFullName(string full)
    {
        if (string.IsNullOrEmpty(full)) return false;
        foreach (string rawPart in full.Split('.', '/'))
        {
            if (rawPart.Length == 0) return false;
            string part = rawPart;
            int tick = part.IndexOf('`');
            if (tick >= 0)
            {
                if (tick == 0 || tick + 1 >= part.Length) return false;
                for (int i = tick + 1; i < part.Length; i++)
                {
                    if (!char.IsDigit(part[i])) return false;
                }

                part = part[..tick];
            }

            if (!IsValidIdentifier(part)) return false;
        }

        return true;
    }

    public static string CsName(TypeReference tr)
    {
        if (tr is GenericInstanceType git)
        {
            string elem = git.ElementType.FullName.Replace('/', '.');
            int tick = elem.IndexOf('`');
            if (tick > 0) elem = elem[..tick];
            var sb = new StringBuilder("global::").Append(EscapeFullName(elem)).Append('<');
            for (int i = 0; i < git.GenericArguments.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(CsName(git.GenericArguments[i]));
            }

            return sb.Append('>').ToString();
        }

        if (tr is ArrayType arr) return CsName(arr.ElementType) + "[" + new string(',', arr.Rank - 1) + "]";
        string full = tr.FullName.Replace('/', '.');
        if (tr.IsPrimitive || full is "System.String" or "System.Object" or "System.Decimal" or "System.Guid" or "System.TimeSpan" or "System.DateTime")
        {
            return full switch
            {
                "System.String" => "string",
                "System.Object" => "object",
                "System.Boolean" => "bool",
                "System.Int32" => "int",
                "System.Int64" => "long",
                "System.UInt32" => "uint",
                "System.UInt64" => "ulong",
                "System.Int16" => "short",
                "System.UInt16" => "ushort",
                "System.Byte" => "byte",
                "System.SByte" => "sbyte",
                "System.Single" => "float",
                "System.Double" => "double",
                "System.Char" => "char",
                _ => "global::" + EscapeFullName(full),
            };
        }

        return "global::" + EscapeFullName(full);
    }

    public static string TypeKeyOf(TypeReference tr)
    {
        string full = FullNameOf(tr);
        string clean = new string(full.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        if (clean.Length > 64) clean = clean[..64];
        uint hash = 2166136261;
        foreach (char c in full) { hash ^= c; hash *= 16777619; }
        return clean + "_" + hash.ToString("x8", CultureInfo.InvariantCulture);
    }

    public static TypeReference Subst(TypeReference tr, Dictionary<int, TypeReference> map)
    {
        if (map.Count == 0) return tr;
        switch (tr)
        {
            case GenericParameter gp:
                return map.TryGetValue(gp.Position, out TypeReference? arg) ? arg : tr;
            case ArrayType arr:
                return new ArrayType(Subst(arr.ElementType, map), arr.Rank);
            case GenericInstanceType git:
                var cloned = new GenericInstanceType(Subst(git.ElementType, map));
                foreach (TypeReference a in git.GenericArguments) cloned.GenericArguments.Add(Subst(a, map));
                return cloned;
            default:
                return tr;
        }
    }

    public static Dictionary<int, TypeReference> MapFor(TypeReference closed, TypeDefinition def)
    {
        var map = new Dictionary<int, TypeReference>();
        if (closed is GenericInstanceType git && git.GenericArguments.Count == def.GenericParameters.Count)
        {
            for (int i = 0; i < git.GenericArguments.Count; i++) map[i] = git.GenericArguments[i];
        }

        return map;
    }

    /// <summary>Yields (definition, closed type, substitution map) from the given type up its base chain.</summary>
    public IEnumerable<(TypeDefinition Def, TypeReference Closed, Dictionary<int, TypeReference> Map)> Chain(TypeReference tr)
    {
        TypeReference cur = tr;
        for (int guard = 0; guard < 32 && cur is not null; guard++)
        {
            TypeDefinition? def = ResolveDef(cur);
            if (def is null) yield break;
            Dictionary<int, TypeReference> map = MapFor(cur, def);
            yield return (def, cur, map);
            cur = def.BaseType is null ? null! : Subst(def.BaseType, map);
        }
    }

    public List<TypeReference> Interfaces(TypeReference tr)
    {
        var list = new List<TypeReference>();
        foreach ((TypeDefinition def, TypeReference closed, Dictionary<int, TypeReference> map) in Chain(tr))
        {
            foreach (InterfaceImplementation impl in def.Interfaces)
            {
                list.Add(Subst(impl.InterfaceType, map));
            }
        }

        return list;
    }

    public bool HasGenericInterface(TypeReference tr, string genericDefFullName, out TypeReference? arg0, out TypeReference? arg1)
    {
        arg0 = null;
        arg1 = null;
        foreach (TypeReference iface in Interfaces(tr))
        {
            if (iface is GenericInstanceType git && git.ElementType.FullName == genericDefFullName)
            {
                arg0 = git.GenericArguments.Count > 0 ? git.GenericArguments[0] : null;
                arg1 = git.GenericArguments.Count > 1 ? git.GenericArguments[1] : null;
                return true;
            }
        }

        return false;
    }

    public static string ClrFullNameOf(TypeReference tr)
    {
        if (tr is GenericInstanceType git)
        {
            string elem = git.ElementType.FullName.Replace('/', '+');
            return elem;
        }

        if (tr is ArrayType arr) return ClrFullNameOf(arr.ElementType) + "[" + new string(',', arr.Rank - 1) + "]";
        return tr.FullName.Replace('/', '+');
    }

    public string AsmNameOf(TypeReference tr)
    {
        if (tr is GenericInstanceType git) return AsmNameOf(git.ElementType);
        if (tr is ArrayType arr) return AsmNameOf(arr.ElementType);
        if (tr is ByReferenceType br) return AsmNameOf(br.ElementType);
        TypeDefinition? def = ResolveDef(tr);
        if (def is not null) return def.Module.Assembly.Name.Name;
        if (tr.Scope is AssemblyNameReference anr) return anr.Name;
        if (tr.Scope is ModuleDefinition md) return md.Assembly.Name.Name;
        return "System.Private.CoreLib";
    }

    /// <summary>True when generated code (a separate assembly) can name the type and every component/base type.</summary>
    public bool TypeAccessibleForEmit(TypeReference tr)
    {
        switch (tr)
        {
            case GenericParameter:
            case PointerType:
            case ByReferenceType:
            case FunctionPointerType:
                return false;
            case ArrayType arr:
                return TypeAccessibleForEmit(arr.ElementType);
            case GenericInstanceType git:
                if (!TypeAccessibleForEmit(git.ElementType)) return false;
                foreach (TypeReference arg in git.GenericArguments)
                {
                    if (!TypeAccessibleForEmit(arg)) return false;
                }

                return true;
        }

        TypeDefinition? def = ResolveDef(tr);
        if (def is null) return true;
        if (def.Module.Assembly is { } asm && _shadowedAssemblies.Contains(asm)) return false;
        if (!IsValidTypeFullName(def.FullName)) return false;
        foreach ((TypeDefinition d, _, _) in Chain(def))
        {
            if (!IsAccessibleType(d)) return false;
        }

        return true;
    }

    /// <summary>
    /// Types marked with SpaceCore's <c>[XmlType("Mods_*")]</c> convention in any loaded assembly: these are
    /// registered as save-serializer types at runtime and must be part of the generated save graph even though no
    /// declared member references them.
    /// </summary>
    public List<TypeReference> FindXmlModSerializedTypes()
    {
        var result = new List<TypeReference>();
        foreach (TypeDefinition type in _allTypes)
        {
            if (!type.HasCustomAttributes) continue;
            foreach (CustomAttribute ca in type.CustomAttributes)
            {
                if (ca.AttributeType.FullName != "System.Xml.Serialization.XmlTypeAttribute") continue;
                if (IsModsXmlTypeName(ArgValue(ca, "TypeName")) || IsModsXmlTypeName(ConstructorTypeName(ca)))
                {
                    result.Add(type);
                    break;
                }
            }
        }

        return result;
    }

    private static bool IsModsXmlTypeName(object? value) => value is string s && s.StartsWith("Mods_", StringComparison.Ordinal);

    private static object? ConstructorTypeName(CustomAttribute ca) =>
        ca.ConstructorArguments.Count >= 1 ? ca.ConstructorArguments[0].Value : null;

    private static object? ArgValue(CustomAttribute ca, string name)
    {
        foreach (CustomAttributeNamedArgument arg in ca.Properties)
        {
            if (arg.Name == name) return arg.Argument.Value;
        }

        foreach (CustomAttributeNamedArgument arg in ca.Fields)
        {
            if (arg.Name == name) return arg.Argument.Value;
        }

        return null;
    }

    /// <summary>
    /// Types passed to <c>RegisterSerializerType(typeof(X))</c> in any loaded assembly (SpaceCore and similar
    /// registries): generic root discovery so mod-registered save types are emitted even when no declared member
    /// references them.
    /// </summary>
    public List<TypeReference> FindRegisteredSerializerTypes()
    {
        var result = new List<TypeReference>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (AssemblyDefinition asm in _assemblies.Values)
        {
            foreach (TypeDefinition type in asm.MainModule.GetTypes())
            {
                foreach (MethodDefinition method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    Mono.Collections.Generic.Collection<Instruction> instrs = method.Body.Instructions;
                    var localTypes = new Dictionary<int, TypeReference>();
                    TypeReference? pendingType = null;
                    for (int i = 0; i < instrs.Count; i++)
                    {
                        Instruction instr = instrs[i];
                        Code code = instr.OpCode.Code;
                        switch (code)
                        {
                            case Code.Ldtoken:
                                pendingType = instr.Operand as TypeReference;
                                continue;
                            case Code.Call:
                            case Code.Callvirt:
                                if (instr.Operand is MethodReference getHandle && getHandle.Name == "GetTypeFromHandle")
                                {
                                    // ldtoken T; call GetTypeFromHandle -> typeof(T) remains on the symbolic stack.
                                    continue;
                                }

                                break;
                            case Code.Nop:
                                continue;
                            case Code.Stloc_0: localTypes[0] = pendingType!; pendingType = null; continue;
                            case Code.Stloc_1: localTypes[1] = pendingType!; pendingType = null; continue;
                            case Code.Stloc_2: localTypes[2] = pendingType!; pendingType = null; continue;
                            case Code.Stloc_3: localTypes[3] = pendingType!; pendingType = null; continue;
                            case Code.Stloc:
                            case Code.Stloc_S:
                                if (instr.Operand is VariableDefinition sv) localTypes[sv.Index] = pendingType!;
                                pendingType = null;
                                continue;
                            case Code.Ldloc_0: pendingType = localTypes.TryGetValue(0, out TypeReference? t0) ? t0 : null; continue;
                            case Code.Ldloc_1: pendingType = localTypes.TryGetValue(1, out TypeReference? t1) ? t1 : null; continue;
                            case Code.Ldloc_2: pendingType = localTypes.TryGetValue(2, out TypeReference? t2) ? t2 : null; continue;
                            case Code.Ldloc_3: pendingType = localTypes.TryGetValue(3, out TypeReference? t3) ? t3 : null; continue;
                            case Code.Ldloc:
                            case Code.Ldloc_S:
                                pendingType = instr.Operand is VariableDefinition lv && localTypes.TryGetValue(lv.Index, out TypeReference? lt) ? lt : null;
                                continue;
                        }

                        if (instr.OpCode.Code is not (Code.Call or Code.Callvirt))
                        {
                            if (instr.OpCode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch or FlowControl.Return or FlowControl.Throw)
                            {
                                pendingType = null;
                            }

                            continue;
                        }

                        if (instr.Operand is not MethodReference mr || mr.Name != "RegisterSerializerType")
                        {
                            pendingType = null;
                            continue;
                        }

                        TypeReference? tokenType = null;
                        if (mr is GenericInstanceMethod gim && gim.GenericArguments.Count == 1)
                        {
                            tokenType = gim.GenericArguments[0];
                        }
                        else if (pendingType is not null)
                        {
                            tokenType = pendingType;
                        }
                        else
                        {
                            // Fallback: direct ldtoken within the previous 12 instructions (original heuristic).
                            for (int j = i - 1; j >= 0 && j >= i - 12; j--)
                            {
                                Instruction prev = instrs[j];
                                if (prev.OpCode.Code is Code.Ret or Code.Br or Code.Br_S or Code.Leave or Code.Leave_S or Code.Switch) break;
                                if (prev.OpCode.Code == Code.Ldtoken && prev.Operand is TypeReference tr)
                                {
                                    tokenType = tr;
                                    break;
                                }
                            }
                        }

                        pendingType = null;
                        if (tokenType is null) continue;
                        string key = FullNameOf(tokenType);
                        if (seen.Add(key)) result.Add(tokenType);
                    }
                }
            }
        }

        return result;
    }

    /// <summary>Creates (or returns) a reflection-serialized model for a type the generated typed code cannot name.</summary>
    public TypeModel EnsureReflectiveModel(TypeReference tr)
    {
        string full = FullNameOf(tr);
        if (StructModels.TryGetValue(full, out TypeModel? existing) && existing.Reflective)
        {
            return existing;
        }

        TypeDefinition? def = ResolveDef(tr);
        var model = new TypeModel
        {
            Key = TypeKeyOf(tr),
            CsType = "object",
            Type = tr,
            FullName = full,
            ClrFullName = ClrFullNameOf(tr),
            AssemblyName = AsmNameOf(tr),
            IsValueType = def?.IsValueType ?? false,
            IsAbstract = def?.IsAbstract ?? false,
            Origin = CurrentContext,
            Reflective = true,
        };
        StructModels[full] = model;
        StructQueue.Enqueue(tr);
        return model;
    }

    /// <summary>True when generated code (a separate assembly) can name the type: public, and every declaring type is public.</summary>
    public static bool IsAccessibleType(TypeDefinition def)
    {
        for (TypeDefinition? t = def; t is not null; t = t.DeclaringType)
        {
            bool ok = t.DeclaringType is null ? t.IsPublic : t.IsNestedPublic;
            if (!ok) return false;
        }

        return true;
    }

    public bool HasPublicParameterlessCtor(TypeReference tr)
    {
        TypeDefinition? def = ResolveDef(tr);
        if (def is null) return false;
        if (def.IsValueType) return true;
        if (def.IsAbstract || def.IsInterface) return false;
        return def.Methods.Any(m => m.IsConstructor && m.IsPublic && !m.IsStatic && m.Parameters.Count == 0);
    }

    /// <summary>True when the BCL type name resolves on this host to an actual enum (not a struct such as DateTimeOffset).</summary>
    private static bool IsFrameworkEnum(string fullName)
    {
        try
        {
            Type? t = Type.GetType(fullName, false) ?? Type.GetType(fullName + ", System.Private.CoreLib", false);
            return t is not null && t.IsEnum;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasRequiredMemberAttribute(ICustomAttributeProvider provider) =>
        provider.HasCustomAttributes && provider.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.RequiredMemberAttribute");

    public static bool HasRequiredMembers(TypeDefinition def) =>
        HasRequiredMemberAttribute(def) || def.Fields.Any(HasRequiredMemberAttribute) || def.Properties.Any(HasRequiredMemberAttribute);

    public KindInfo Classify(TypeReference tr, bool enqueue = true)
    {
        string key = FullNameOf(tr);
        if (KindCache.TryGetValue(key, out KindInfo? cached)) return cached;
        KindInfo info = ClassifyCore(tr, enqueue);
        if (enqueue) KindCache[key] = info;
        return info;
    }

    private KindInfo ClassifyCore(TypeReference tr, bool enqueue)
    {
        string cs = CsName(tr);
        // Types (or generic/array components) the generated assembly cannot name (non-public game/mod types,
        // non-public bases) are routed through the runtime reflection codec instead of being skipped.
        if (!TypeAccessibleForEmit(tr))
        {
            return new KindInfo { Kind = JsonKind.Reflection, CsType = "object", Type = tr };
        }

        // Arrays. Multi-dimensional arrays go through the runtime reflection codec (rank-preserving wire shape);
        // the generated typed paths are rank-1 only.
        if (tr is ArrayType arr)
        {
            if (arr.Rank > 1)
            {
                return new KindInfo { Kind = JsonKind.Reflection, CsType = "object", Type = tr };
            }

            var elem = Classify(arr.ElementType, enqueue);
            return new KindInfo { Kind = JsonKind.Collection, CsType = cs, Type = tr, Elem = elem, ArrayTarget = true, CanAssignCollection = true };
        }

        string full = FullNameOf(tr);
        if (tr is GenericInstanceType git0 && git0.ElementType.FullName == "System.Nullable`1")
        {
            return new KindInfo { Kind = JsonKind.Nullable, CsType = cs, Type = tr, Inner = Classify(git0.GenericArguments[0], enqueue), IsValueType = true };
        }

        // Well-known BCL generic collections (framework definitions are not loaded into the scanner).
        if (tr is GenericInstanceType gitB && gitB.GenericArguments.Count >= 1)
        {
            string bcl = gitB.ElementType.FullName;
            KindInfo? bclElem = null;
            switch (bcl)
            {
                case "System.Collections.Generic.List`1":
                case "System.Collections.Generic.HashSet`1":
                case "System.Collections.Generic.LinkedList`1":
                case "System.Collections.Generic.IList`1":
                case "System.Collections.Generic.ICollection`1":
                case "System.Collections.Generic.ISet`1":
                case "System.Collections.Generic.IEnumerable`1":
                case "System.Collections.ObjectModel.Collection`1":
                case "System.Collections.ObjectModel.ObservableCollection`1":
                case "System.Collections.Generic.Queue`1":
                case "System.Collections.Generic.Stack`1":
                    bclElem = Classify(gitB.GenericArguments[0], enqueue);
                    break;
            }

            if (bclElem is not null)
            {
                bool isInterface = bcl.StartsWith("System.Collections.Generic.I", StringComparison.Ordinal);
                bool isQueue = bcl == "System.Collections.Generic.Queue`1";
                bool isStack = bcl == "System.Collections.Generic.Stack`1";
                string? newCs = null;
                if (bcl is "System.Collections.Generic.IList`1" or "System.Collections.Generic.ICollection`1" or "System.Collections.Generic.IEnumerable`1")
                {
                    newCs = "global::System.Collections.Generic.List<" + bclElem.CsType + ">";
                }
                else if (bcl == "System.Collections.Generic.ISet`1")
                {
                    newCs = "global::System.Collections.Generic.HashSet<" + bclElem.CsType + ">";
                }

                return new KindInfo
                {
                    Kind = JsonKind.Collection,
                    CsType = cs,
                    Type = tr,
                    Elem = bclElem,
                    HasDefaultCtor = !isInterface,
                    NewCs = newCs,
                    FillMethod = isQueue ? "Enqueue" : isStack ? "Push" : null,
                };

                // Dictionary K/V types are handled below.
            }

            switch (bcl)
            {
                case "System.Collections.Generic.Dictionary`2":
                case "System.Collections.Generic.SortedDictionary`2":
                case "System.Collections.Generic.ConcurrentDictionary`2":
                    return new KindInfo
                    {
                        Kind = JsonKind.Dictionary,
                        CsType = cs,
                        Type = tr,
                        Key = Classify(gitB.GenericArguments[0], enqueue),
                        Val = Classify(gitB.GenericArguments[1], enqueue),
                        HasDefaultCtor = true,
                        FillMethod = "Indexer",
                        DictKvEnum = true,
                    };
            }
        }

        // Stardew SerializableDictionary / StatsDictionary (IXmlSerializable dictionaries whose Dictionary base is a
        // BCL type that is not loaded into the scanner): serialize as JSON objects (string keys) / pair arrays.
        foreach ((TypeDefinition d, TypeReference closed, Dictionary<int, TypeReference> dictMap) in Chain(tr))
        {
            if (closed is GenericInstanceType dcg && d.FullName == "StardewValley.SerializableDictionary`2" && dcg.GenericArguments.Count == 2)
            {
                return new KindInfo
                {
                    Kind = JsonKind.Dictionary,
                    CsType = cs,
                    Type = tr,
                    Key = Classify(dcg.GenericArguments[0], enqueue),
                    Val = Classify(dcg.GenericArguments[1], enqueue),
                    HasDefaultCtor = HasPublicParameterlessCtor(tr),
                    FillMethod = "Indexer",
                    DictKvEnum = true,
                };
            }

            if (closed is GenericInstanceType scg && d.FullName == "StardewValley.StatsDictionary`1" && scg.GenericArguments.Count == 1)
            {
                return new KindInfo
                {
                    Kind = JsonKind.Dictionary,
                    CsType = cs,
                    Type = tr,
                    Key = new KindInfo { Kind = JsonKind.String, CsType = "string", Type = tr },
                    Val = Classify(scg.GenericArguments[0], enqueue),
                    HasDefaultCtor = HasPublicParameterlessCtor(tr),
                    FillMethod = "Indexer",
                    DictKvEnum = true,
                };
            }
        }

        TypeDefinition? def = ResolveDef(tr);
        if (def is not null && !def.IsEnum && !def.IsValueType && TryClassifyFrameworkBase(tr, def, enqueue, out KindInfo? frameworkBaseKind))
        {
            return frameworkBaseKind!;
        }

        if (def is not null && def.IsEnum)
        {
            return new KindInfo { Kind = JsonKind.Enum, CsType = cs, Type = tr, IsValueType = true };
        }

        switch (full)
        {
            case "System.String": return new KindInfo { Kind = JsonKind.String, CsType = cs, Type = tr };
            case "System.Boolean": return new KindInfo { Kind = JsonKind.Bool, CsType = cs, Type = tr, IsValueType = true };
            case "System.Int32":
            case "System.Int64":
            case "System.Int16":
            case "System.SByte": return new KindInfo { Kind = JsonKind.Int64, CsType = cs, Type = tr, IsValueType = true };
            case "System.UInt32":
            case "System.UInt64":
            case "System.UInt16":
            case "System.Byte": return new KindInfo { Kind = JsonKind.UInt64, CsType = cs, Type = tr, IsValueType = true };
            case "System.Single": return new KindInfo { Kind = JsonKind.Single, CsType = cs, Type = tr, IsValueType = true };
            case "System.Double": return new KindInfo { Kind = JsonKind.Double, CsType = cs, Type = tr, IsValueType = true };
            case "System.Decimal": return new KindInfo { Kind = JsonKind.Decimal, CsType = cs, Type = tr, IsValueType = true };
            case "System.Char": return new KindInfo { Kind = JsonKind.Char, CsType = cs, Type = tr, IsValueType = true };
            case "System.Guid": return new KindInfo { Kind = JsonKind.Guid, CsType = cs, Type = tr, IsValueType = true };
            case "System.TimeSpan": return new KindInfo { Kind = JsonKind.TimeSpan, CsType = cs, Type = tr, IsValueType = true };
            case "System.DateTime": return new KindInfo { Kind = JsonKind.DateTime, CsType = cs, Type = tr, IsValueType = true };
        }

        // NetRef<T> / NetExtendableRef<T, TSelf>: single-value wrapper with .Value.
        foreach ((TypeDefinition d, TypeReference closed, Dictionary<int, TypeReference> map) in Chain(tr))
        {
            if (closed is GenericInstanceType cg && (d.FullName == "Netcode.NetRefBase`2" || d.FullName == "Netcode.NetRefBase`1" || d.FullName.StartsWith("Netcode.NetExtendableRef`", StringComparison.Ordinal)))
            {
                TypeReference valType = cg.GenericArguments[0];
                return new KindInfo { Kind = JsonKind.ScalarWrapper, CsType = cs, Type = tr, Inner = Classify(valType, enqueue), HasDefaultCtor = HasPublicParameterlessCtor(tr) };
            }
        }

        // Dictionaries: public indexer (settable) or Add(K,V), or IDictionary<K,V>.
        if (TryGetIndexer(tr, out TypeReference? keyType, out TypeReference? valueType, out bool canSetIndexer))
        {
            bool looksLikeDict = full.Contains("Dictionary", StringComparison.Ordinal) || HasGenericInterface(tr, "System.Collections.Generic.IDictionary`2", out _, out _);
            if (looksLikeDict && keyType is not null && valueType is not null)
            {
                KindInfo dictKey = Classify(keyType, enqueue);
                KindInfo dictVal = Classify(valueType, enqueue);
                string? newCs = null;
                if (def is null && tr is GenericInstanceType && full.Contains("IDictionary", StringComparison.Ordinal))
                {
                    // Framework dictionary interface (IDictionary<K,V>, IReadOnlyDictionary<K,V>): build a Dictionary.
                    newCs = "global::System.Collections.Generic.Dictionary<" + dictKey.CsType + ", " + dictVal.CsType + ">";
                }

                var d = new KindInfo
                {
                    Kind = JsonKind.Dictionary,
                    CsType = cs,
                    Type = tr,
                    Key = dictKey,
                    Val = dictVal,
                    IsValueType = def is not null && def.IsValueType,
                    HasDefaultCtor = def is not null && HasPublicParameterlessCtor(tr),
                    NewCs = newCs,
                    FillMethod = canSetIndexer ? "Indexer" : "Add",
                };
                TypeReference? batchParam = FindSingleParamAddParam(tr, keyType, valueType);
                if (batchParam is not null)
                {
                    // Stardew's NetDictionary family: Add(TSerialDict) copies a batch without raising the per-key
                    // addedEvent side effects (same path the vanilla XML reader uses).
                    d.FillMethod = "Batch";
                    d.BatchCs = CsName(batchParam);
                    if (batchParam is GenericInstanceType bgit && bgit.GenericArguments.Count == 2)
                    {
                        d.Key = Classify(bgit.GenericArguments[0], enqueue);
                        d.Val = Classify(bgit.GenericArguments[1], enqueue);
                    }
                }
                if (HasGenericInterface(tr, "System.Collections.Generic.IEnumerable`1", out TypeReference? enumArg, out _) && enumArg is GenericInstanceType eag && eag.ElementType.FullName == "System.Collections.Generic.KeyValuePair`2")
                {
                    d.DictKvEnum = true;
                }

                return d;
            }
        }

        // Collections: ICollection<T> (covers List<T>, HashSet<T>, NetList, NetHashSet, NetArray, Inventory, ...).
        if (HasGenericInterface(tr, "System.Collections.Generic.ICollection`1", out TypeReference? collArg, out _) && collArg is not null)
        {
            if (def is not null && !def.IsInterface && (def.IsAbstract || !HasPublicParameterlessCtor(tr)))
            {
                return new KindInfo { Kind = JsonKind.Reflection, CsType = "object", Type = tr };
            }

            return new KindInfo
            {
                Kind = JsonKind.Collection,
                CsType = cs,
                Type = tr,
                Elem = Classify(collArg, enqueue),
                HasDefaultCtor = HasPublicParameterlessCtor(tr),
                IsValueType = def is not null && def.IsValueType,
            };
        }

        // NetField<T, TSelf> scalar wrappers (NetInt, NetBool, NetString, NetFloat, NetLong, NetDouble, NetColor,
        // NetVector2, NetRectangle, NetPoint, NetEnum, NetGuid, NetIntDelta, ...).
        foreach ((TypeDefinition d, TypeReference closed, Dictionary<int, TypeReference> map) in Chain(tr))
        {
            if (closed is GenericInstanceType cg && (d.FullName == "Netcode.NetField`2" || d.FullName == "Netcode.NetFieldBase`2"))
            {
                return new KindInfo { Kind = JsonKind.ScalarWrapper, CsType = cs, Type = tr, Inner = Classify(cg.GenericArguments[0], enqueue), HasDefaultCtor = HasPublicParameterlessCtor(tr) };
            }
        }

        // Collection-like facades: IEnumerable<T> with a public Add(T) method (NetFarmerRef, DecorationFacade,
        // SerializationCollectionFacade<T>, NetDescriptionElementRef, ...).
        if (HasGenericInterface(tr, "System.Collections.Generic.IEnumerable`1", out TypeReference? seqArg, out _) && seqArg is not null)
        {
            if (HasPublicAdd(tr, seqArg))
            {
                if (def is not null && !def.IsInterface && (def.IsAbstract || !HasPublicParameterlessCtor(tr)))
                {
                    return new KindInfo { Kind = JsonKind.Reflection, CsType = "object", Type = tr };
                }

                return new KindInfo
                {
                    Kind = JsonKind.Collection,
                    CsType = cs,
                    Type = tr,
                    Elem = Classify(seqArg, enqueue),
                    HasDefaultCtor = HasPublicParameterlessCtor(tr),
                    IsValueType = def is not null && def.IsValueType,
                    DirectAdd = true,
                };
            }

            bool isNet = false;
            foreach ((TypeDefinition d, _, _) in Chain(tr))
            {
                if (d.FullName.StartsWith("Netcode.", StringComparison.Ordinal) || d.FullName.StartsWith("StardewValley.", StringComparison.Ordinal)) { isNet = true; break; }
            }

            if (isNet)
            {
                return new KindInfo { Kind = JsonKind.ScalarWrapper, CsType = cs, Type = tr, Inner = Classify(seqArg, enqueue), HasDefaultCtor = HasPublicParameterlessCtor(tr) };
            }
        }

        if (full == "System.Object")
        {
            return new KindInfo { Kind = JsonKind.Dynamic, CsType = "object", Type = tr };
        }

        if (def is null)
        {
            if (tr.IsValueType && full.StartsWith("System.", StringComparison.Ordinal) && tr is not GenericInstanceType)
            {
                // Framework value type: only real BCL enums keep the enum wire format; other framework structs
                // (DateTimeOffset, DateOnly, TimeOnly, Vector3, ...) go through the runtime codec instead of being
                // emitted as broken enum casts.
                if (IsFrameworkEnum(full))
                {
                    return new KindInfo { Kind = JsonKind.Enum, CsType = cs, Type = tr, IsValueType = true };
                }

                return new KindInfo { Kind = JsonKind.Reflection, CsType = cs, Type = tr, IsValueType = true };
            }

            if (tr is GenericInstanceType && full.StartsWith("System.", StringComparison.Ordinal))
            {
                // Framework generic value types (KeyValuePair<K,V>, ValueTuple<...>, ...) are not enums; their
                // definition is not loaded, so they cannot be emitted. Reject instead of misclassifying as Enum.
                throw new InvalidOperationException($"Framework generic value type '{full}' is not supported by the generated reader (referenced by '{CurrentContext}').");
            }

            if (full.StartsWith("System.", StringComparison.Ordinal) && full is "System.Random" or "System.Version")
            {
                // BCL class with no serialized state (XmlSerializer mapping has zero members): generate an empty struct mapping.
                var bclModel = new TypeModel { Key = TypeKeyOf(tr), CsType = cs, Type = tr, FullName = full, IsValueType = false };
                if (enqueue && !StructModels.ContainsKey(full))
                {
                    StructModels[full] = bclModel;
                    StructQueue.Enqueue(tr);
                }

                return new KindInfo { Kind = JsonKind.Struct, CsType = cs, Type = tr, TypeKey = bclModel.Key };
            }

            throw new InvalidOperationException($"Type '{full}' is not defined in the game/mod assemblies and cannot be generated (referenced by '{CurrentContext}').");
        }

        var model = new TypeModel
        {
            Key = TypeKeyOf(tr),
            CsType = cs,
            Type = tr,
            FullName = full,
            ClrFullName = ClrFullNameOf(tr),
            AssemblyName = AsmNameOf(tr),
            IsValueType = def!.IsValueType,
            IsAbstract = def.IsAbstract,
            Origin = CurrentContext,
            // Concrete classes without a public parameterless ctor are constructed with
            // RuntimeHelpers.GetUninitializedObject (the reader prologue still creates settable collections).
            UseUninitialized = !def.IsValueType && !def.IsAbstract && !def.IsInterface
                && ((!HasPublicParameterlessCtor(tr) || HasRequiredMembers(def)) && !full.StartsWith("System.", StringComparison.Ordinal)),
        };
        if (!enqueue)
        {
            model.Key = TypeKeyOf(tr);
        }
        else if (!StructModels.ContainsKey(full))
        {
            StructModels[full] = model;
            StructQueue.Enqueue(tr);
        }

        return new KindInfo { Kind = JsonKind.Struct, CsType = cs, Type = tr, IsValueType = def.IsValueType, TypeKey = model.Key };
    }

    /// <summary>
    /// Recognizes subclasses of BCL collections/dictionaries whose base definition is not loaded into the scanner
    /// (e.g. SavedMap : Dictionary&lt;string,int&gt;). Synthesizes the equivalent Dictionary/Collection kind so the
    /// inherited entries are not silently dropped; non-constructible subclasses go through the reflection codec.
    /// </summary>
    private bool TryClassifyFrameworkBase(TypeReference tr, TypeDefinition def, bool enqueue, out KindInfo? info)
    {
        info = null;
        TypeReference? unresolvedBase = null;
        foreach ((TypeDefinition d, TypeReference closed, Dictionary<int, TypeReference> map) in Chain(tr))
        {
            if (d.BaseType is null) break;
            TypeReference baseRef = Subst(d.BaseType, map);
            if (ResolveDef(baseRef) is null)
            {
                unresolvedBase = baseRef;
                break;
            }
        }

        if (unresolvedBase is not GenericInstanceType git || git.GenericArguments.Count == 0)
        {
            return false;
        }

        string bcl = git.ElementType.FullName;
        string cs = CsName(tr);
        switch (bcl)
        {
            case "System.Collections.Generic.Dictionary`2":
            case "System.Collections.Generic.SortedDictionary`2":
            case "System.Collections.Generic.ConcurrentDictionary`2":
                if (git.GenericArguments.Count < 2) return false;
                if (!HasPublicParameterlessCtor(tr))
                {
                    info = new KindInfo { Kind = JsonKind.Reflection, CsType = "object", Type = tr };
                    return true;
                }

                info = new KindInfo
                {
                    Kind = JsonKind.Dictionary,
                    CsType = cs,
                    Type = tr,
                    Key = Classify(git.GenericArguments[0], enqueue),
                    Val = Classify(git.GenericArguments[1], enqueue),
                    HasDefaultCtor = true,
                    FillMethod = "Indexer",
                    DictKvEnum = true,
                };
                return true;

            case "System.Collections.Generic.List`1":
            case "System.Collections.Generic.HashSet`1":
            case "System.Collections.Generic.LinkedList`1":
            case "System.Collections.Generic.Queue`1":
            case "System.Collections.Generic.Stack`1":
            case "System.Collections.Generic.SortedSet`1":
            case "System.Collections.ObjectModel.Collection`1":
            case "System.Collections.ObjectModel.ObservableCollection`1":
                if (!HasPublicParameterlessCtor(tr))
                {
                    info = new KindInfo { Kind = JsonKind.Reflection, CsType = "object", Type = tr };
                    return true;
                }

                info = new KindInfo
                {
                    Kind = JsonKind.Collection,
                    CsType = cs,
                    Type = tr,
                    Elem = Classify(git.GenericArguments[0], enqueue),
                    HasDefaultCtor = true,
                    FillMethod = bcl.EndsWith("Queue`1", StringComparison.Ordinal) ? "Enqueue"
                        : bcl.EndsWith("Stack`1", StringComparison.Ordinal) ? "Push" : null,
                };
                return true;
        }

        return false;
    }

    private TypeReference? FindSingleParamAddParam(TypeReference tr, TypeReference keyType, TypeReference valueType)
    {
        foreach ((TypeDefinition def, _, Dictionary<int, TypeReference> map) in Chain(tr))
        {
            foreach (MethodDefinition method in def.Methods)
            {
                if (method.Name != "Add" || !method.IsPublic || method.IsStatic || method.Parameters.Count != 1) continue;
                TypeReference p = Subst(method.Parameters[0].ParameterType, map);
                if (p is GenericInstanceType git && git.ElementType.FullName == "StardewValley.SerializableDictionary`2"
                    && FullNameOf(git.GenericArguments[0]) == FullNameOf(keyType) && FullNameOf(git.GenericArguments[1]) == FullNameOf(valueType))
                {
                    return p;
                }
            }
        }

        return null;
    }

    private bool HasPublicAdd(TypeReference tr, TypeReference elemType)
    {
        foreach ((TypeDefinition def, _, Dictionary<int, TypeReference> map) in Chain(tr))
        {
            foreach (MethodDefinition method in def.Methods)
            {
                if (method.Name == "Add" && method.IsPublic && !method.IsStatic && method.Parameters.Count == 1
                    && FullNameOf(Subst(method.Parameters[0].ParameterType, map)) == FullNameOf(elemType))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool TryGetIndexer(TypeReference tr, out TypeReference? keyType, out TypeReference? valueType, out bool canSet)
    {
        keyType = null;
        valueType = null;
        canSet = false;
        foreach ((TypeDefinition def, _, Dictionary<int, TypeReference> map) in Chain(tr))
        {
            foreach (PropertyDefinition prop in def.Properties)
            {
                if (prop.HasParameters && prop.Parameters.Count == 1 && prop.GetMethod is not null && prop.GetMethod.IsPublic)
                {
                    keyType = Subst(prop.Parameters[0].ParameterType, map);
                    valueType = Subst(prop.PropertyType, map);
                    canSet = prop.SetMethod is not null && prop.SetMethod.IsPublic;
                    return true;
                }
            }
        }

        return false;
    }

    public List<TypeDefinition> DerivedTypes(TypeDefinition baseDef)
    {
        var result = new List<TypeDefinition>();
        if (baseDef.IsInterface)
        {
            foreach (TypeDefinition candidate in _allTypes)
            {
                if (candidate == baseDef || candidate.IsAbstract || candidate.IsInterface || candidate.IsEnum) continue;
                if (candidate.FullName.Contains('<') || !IsValidTypeFullName(candidate.FullName)) continue;
                bool implements = false;
                foreach ((TypeDefinition d, TypeReference _, Dictionary<int, TypeReference> map) in Chain(candidate))
                {
                    foreach (InterfaceImplementation impl in d.Interfaces)
                    {
                        TypeDefinition? idef = ResolveDef(Subst(impl.InterfaceType, map));
                        if (idef == baseDef)
                        {
                            implements = true;
                            break;
                        }
                    }

                    if (implements) break;
                }

                if (implements) result.Add(candidate);
            }

            result.Sort((a, b) => _typeOrder[a].CompareTo(_typeOrder[b]));
            return result;
        }

        if (baseDef.HasGenericParameters) return result;
        if (_directDerived is null) BuildDirectDerivedIndex();
        if (_directDerived!.Count == 0 || !_directDerived.TryGetValue(baseDef, out List<TypeDefinition>? first)) return result;

        // Walk the direct-derived index instead of rescanning every loaded type per emitted base
        // (O(allTypes) once + O(descendants) per query instead of O(models x allTypes)).
        // Abstract intermediates are traversed but only eligible concrete types are returned.
        var visited = new HashSet<TypeDefinition> { baseDef };
        var queue = new Queue<TypeDefinition>();
        foreach (TypeDefinition direct in first)
        {
            if (!visited.Add(direct)) continue;
            queue.Enqueue(direct);
            if (IsDerivedCandidate(direct, baseDef)) result.Add(direct);
        }

        while (queue.Count > 0)
        {
            TypeDefinition current = queue.Dequeue();
            if (!_directDerived.TryGetValue(current, out List<TypeDefinition>? next)) continue;
            foreach (TypeDefinition child in next)
            {
                if (!visited.Add(child)) continue;
                queue.Enqueue(child);
                if (IsDerivedCandidate(child, baseDef)) result.Add(child);
            }
        }

        // Keep the historical _allTypes (assembly/type metadata) order so the emitted
        // source is identical to the previous linear-scan implementation.
        result.Sort((a, b) => _typeOrder[a].CompareTo(_typeOrder[b]));
        return result;
    }

    /// <summary>Derived candidates for a possibly closed generic base (e.g. GenBase&lt;int&gt; -> IntDerived) or interface.</summary>
    public List<TypeDefinition> DerivedTypesFor(TypeReference closedBase)
    {
        if (closedBase is GenericInstanceType)
        {
            string target = FullNameOf(closedBase);
            var list = new List<TypeDefinition>();
            foreach (TypeDefinition candidate in _allTypes)
            {
                if (candidate.IsAbstract || candidate.IsInterface || candidate.IsEnum) continue;
                if (candidate.FullName.Contains('<') || !IsValidTypeFullName(candidate.FullName)) continue;
                bool matches = false;
                foreach ((TypeDefinition d, TypeReference closed, Dictionary<int, TypeReference> _) in Chain(candidate))
                {
                    if (FullNameOf(closed) == target)
                    {
                        matches = true;
                        break;
                    }
                }

                if (matches) list.Add(candidate);
            }

            list.Sort((a, b) => _typeOrder[a].CompareTo(_typeOrder[b]));
            return list;
        }

        if (closedBase is ArrayType or ByReferenceType) return new List<TypeDefinition>();
        TypeDefinition? def = ResolveDef(closedBase);
        return def is null ? new List<TypeDefinition>() : DerivedTypes(def);
    }

    private static bool IsDerivedCandidate(TypeDefinition candidate, TypeDefinition baseDef)
    {
        return candidate != baseDef && !candidate.IsAbstract && !candidate.IsInterface && !candidate.IsEnum
            && !candidate.FullName.Contains('<') && IsValidTypeFullName(candidate.FullName);
    }

    private void BuildDirectDerivedIndex()
    {
        var direct = new Dictionary<TypeDefinition, List<TypeDefinition>>();
        foreach (TypeDefinition candidate in _allTypes)
        {
            if (candidate.FullName.Contains('<') || !IsValidTypeFullName(candidate.FullName)) continue;
            TypeDefinition? parent = candidate.BaseType is null ? null : ResolveDef(candidate.BaseType);
            if (parent is null || parent == candidate) continue;
            if (!direct.TryGetValue(parent, out List<TypeDefinition>? children))
            {
                children = new List<TypeDefinition>();
                direct[parent] = children;
            }

            children.Add(candidate);
        }

        _directDerived = direct;
    }
}

internal sealed class Emitter
{
    private readonly Scanner _scanner;
    private readonly SaveSerializationGenerationOptions _options;
    private readonly HashSet<string> _warnings;
    private readonly StringBuilder _sb = new(1 << 20);
    private readonly HashSet<string> _emitted = new(StringComparer.Ordinal);
    private readonly List<TypeModel> _models = new();
    private readonly Dictionary<string, List<TypeDefinition>> _derivedCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Cs, TypeReference Type)> _enumHelpers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Cs, KindInfo Wrapper)> _wrapperHelpers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _hashCache = new(StringComparer.Ordinal);
    private int _indent;
    public int StructCount { get; private set; }
    public int MemberCount { get; private set; }

    public Emitter(Scanner scanner, SaveSerializationGenerationOptions options, HashSet<string> warnings)
    {
        _scanner = scanner;
        _options = options;
        _warnings = warnings;
    }

    private void Line(string text = "")
    {
        for (int i = 0; i < _indent; i++) _sb.Append("    ");
        _sb.Append(text).Append('\n');
    }

    public string Emit(TypeReference root)
    {
        // Assign type models breadth-first (process queue after classifying the root).
        KindInfo rootKind = _scanner.Classify(root);
        if (rootKind.Kind != JsonKind.Struct) throw new InvalidOperationException("Root type must be a class/struct mapping.");

        // Root types registered for save serialization (SpaceCore [XmlType("Mods_*")] / RegisterSerializerType)
        // even when no declared member type references them (e.g. mod Character/Projectile subclasses).
        var registeredRoots = new List<TypeReference>();
        registeredRoots.AddRange(_scanner.FindXmlModSerializedTypes());
        registeredRoots.AddRange(_scanner.FindRegisteredSerializerTypes());
        foreach (TypeReference registered in registeredRoots)
        {
            _scanner.CurrentContext = "registered serializer type " + Scanner.FullNameOf(registered);
            if (!_scanner.TypeAccessibleForEmit(registered))
            {
                _scanner.EnsureReflectiveModel(registered);
                continue;
            }

            try
            {
                _scanner.Classify(registered);
            }
            catch (InvalidOperationException ex)
            {
                _scanner.Errors.Add($"Registered serializer type '{Scanner.FullNameOf(registered)}' cannot be generated: {ex.Message}");
            }
        }

        var order = new List<TypeModel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (_scanner.StructQueue.Count > 0)
        {
            TypeReference tr = _scanner.StructQueue.Dequeue();
            string full = Scanner.FullNameOf(tr);
            TypeModel model = _scanner.StructModels[full];
            if (!seen.Add(model.Key)) continue;
            ScanMembers(model);
            order.Add(model);
        }

        AddModelDerivedDispatch(order);

        _sb.Append("// <auto-generated> Generated by StardewMAPI.Nx.SaveSerialization.SaveJsonGenerator. Do not edit. </auto-generated>\n");
        _sb.Append("#nullable enable\n#pragma warning disable CS8600, CS8601, CS8602, CS8603, CS8604, CS8618, CS8625, CS0612, CS0618, CS0672\n");
        _sb.Append("namespace ").Append(_options.Namespace).Append(".Generated\n{\n");
        _indent = 1;
        Line("internal static partial class SaveJsonGenerated");
        Line("{");
        _indent++;
        string rootKey = _scanner.StructModels[Scanner.FullNameOf(root)].Key;
        Line("public static void Write(global::" + _options.Namespace + ".JsonOut w, " + rootKind.CsType + " o)");
        Line("{");
        _indent++;
        Line("W_" + rootKey + "(w, o);");
        _indent--;
        Line("}");
        Line();
        Line("public static " + rootKind.CsType + "? Read(global::" + _options.Namespace + ".JsonIn r)");
        Line("{");
        _indent++;
        Line("return R_" + rootKey + "(r);");
        _indent--;
        Line("}");
        Line();
        foreach (TypeModel singleModel in order)
        {
            if (singleModel.FullName != "StardewValley.GameLocation") continue;
            // Element entry for SaveJsonParallel.ReadLocations (each location slice is parsed by ReadLocation).
            Line("public static " + singleModel.CsType + "? ReadLocation(global::" + _options.Namespace + ".JsonIn r)");
            Line("{");
            _indent++;
            Line("return R_" + singleModel.Key + "(r);");
            _indent--;
            Line("}");
            Line();
            break;
        }

        _models.AddRange(order);
        foreach (TypeModel model in order)
        {
            if (model.Reflective) continue;
            try
            {
                EmitType(model);
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidOperationException($"Type '{model.FullName}': {ex.Message}");
            }
        }

        EmitEnumHelpers();
        EmitWrapperHelpers();
        EmitHooksAndPlans(order);
        EmitDynamicHelpers();
        Line("private static readonly object __parallelWarmupLock = new object();");
        Line("private static volatile bool __parallelWarmupDone;");
        Line("public static void WarmupForParallel()");
        Line("{");
        _indent++;
        Line("if (__parallelWarmupDone) return;");
        Line("lock (__parallelWarmupLock)");
        Line("{");
        _indent++;
        Line("if (__parallelWarmupDone) return;");
        foreach (string warmupType in _warmupTypes)
        {
            // Run static constructors (e.g. SerializableDictionary<,> -> SaveSerializer.GetSerializer, which mutates
            // an unsynchronized dictionary) on the caller thread before any helper thread parses locations.
            // Best effort per type: one throwing mod cctor must not make every save unloadable.
            Line("{");
            _indent++;
            Line("try");
            Line("{");
            _indent++;
            Line($"global::System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof({warmupType}).TypeHandle);");
            _indent--;
            Line("}");
            Line("catch (global::System.Exception) { }");
            _indent--;
            Line("}");
        }

        Line($"global::{_options.Namespace}.SaveJsonDynamic.WarmupDynamicTypes();");
        Line("__parallelWarmupDone = true;");
        _indent--;
        Line("}");
        _indent--;
        Line("}");
        Line();
        _indent--;
        Line("}");
        _indent--;
        _sb.Append("}\n");
        StructCount = order.Count;
        return _sb.ToString();
    }

    private void ScanMembers(TypeModel model)
    {
        var map = new Dictionary<string, MemberModel>(StringComparer.Ordinal);
        var ordered = new List<string>();
        var levels = _scanner.Chain(model.Type).Reverse().ToList();
        foreach ((TypeDefinition def, TypeReference closed, Dictionary<int, TypeReference> gmap) in levels)
        {
            string declCs = Scanner.CsName(closed);
            string declFull = Scanner.ClrFullNameOf(closed);
            string declAsm = _scanner.AsmNameOf(closed);
            foreach (FieldDefinition field in def.Fields)
            {
                if (!field.IsPublic || field.IsStatic || field.IsLiteral || field.IsInitOnly && false) { }
                if (!field.IsPublic || field.IsStatic || field.IsLiteral) continue;
                if (field.Name.Contains('<') || HasXmlIgnore(field)) continue;
                AddMember(new MemberModel
                {
                    Name = field.Name,
                    Type = Scanner.Subst(field.FieldType, gmap),
                    DeclaringCsType = declCs,
                    DeclaringType = closed,
                    DeclaringFullName = declFull,
                    DeclaringAssembly = declAsm,
                    CanSet = !field.IsInitOnly,
                    IsField = true,
                    ReflectiveAccess = !IsValidCSharpIdentifier(field.Name),
                    ShouldSerialize = FindShouldSerialize(def, field.Name),
                }, map, ordered);
            }

            foreach (PropertyDefinition prop in def.Properties)
            {
                if (!prop.HasThis || prop.GetMethod is null || !prop.GetMethod.IsPublic || prop.GetMethod.IsStatic) continue;
                if (prop.HasParameters || prop.Name.Contains('<') || HasXmlIgnore(prop)) continue;
                if (prop.PropertyType.FullName.StartsWith("System.Xml.Xml", StringComparison.Ordinal)) continue;
                bool canSet = prop.SetMethod is not null && prop.SetMethod.IsPublic;
                bool initOnly = canSet && IsInitOnlySetter(prop);
                AddMember(new MemberModel
                {
                    Name = prop.Name,
                    Type = Scanner.Subst(prop.PropertyType, gmap),
                    DeclaringCsType = declCs,
                    DeclaringType = closed,
                    DeclaringFullName = declFull,
                    DeclaringAssembly = declAsm,
                    CanSet = canSet,
                    ReflectiveAccess = initOnly || !IsValidCSharpIdentifier(prop.Name),
                    ShouldSerialize = FindShouldSerialize(def, prop.Name),
                }, map, ordered);
            }
        }

        foreach (string name in ordered)
        {
            MemberModel m = map[name];
            _scanner.CurrentContext = model.FullName + "." + m.Name;

            KindInfo shallow;
            try
            {
                shallow = _scanner.Classify(m.Type, enqueue: false);
            }
            catch (InvalidOperationException ex)
            {
                // Mod types may expose members that cannot be emitted as typed C# code (a type from an assembly
                // outside the scan set, e.g. SMAPI's PatchMapMode, or a framework generic value type such as
                // KeyValuePair<K,V>). Serialize them through the runtime reflection codec instead of dropping the
                // member silently (which would lose its state on every save/load).
                m.Kind = ReflectionKind(m.Type);
                _warnings.Add($"Serializing member '{model.FullName}.{m.Name}' (type '{Scanner.FullNameOf(m.Type)}') through the runtime reflection codec: {ex.Message}");
                model.Members.Add(m);
                continue;
            }

            bool fillableInPlace = IsFillableInPlace(m, shallow);
            if (!m.CanSet && !fillableInPlace)
            {
                _warnings.Add($"Skipping read-only scalar member '{model.FullName}.{m.Name}' (type '{Scanner.FullNameOf(m.Type)}').");
                continue;
            }

            try
            {
                m.Kind = _scanner.Classify(m.Type);
            }
            catch (InvalidOperationException ex)
            {
                m.Kind = ReflectionKind(m.Type);
                _warnings.Add($"Serializing member '{model.FullName}.{m.Name}' (type '{Scanner.FullNameOf(m.Type)}') through the runtime reflection codec: {ex.Message}");
                model.Members.Add(m);
                continue;
            }

            bool canFillInPlace = IsFillableInPlace(m, m.Kind);
            if (!m.CanSet && !canFillInPlace)
            {
                _warnings.Add($"Skipping read-only scalar member '{model.FullName}.{m.Name}' (no public setter).");
                continue;
            }

            model.Members.Add(m);
        }

        TypeDefinition? resolvedDef = _scanner.ResolveDef(model.Type);
        if (!model.IsValueType && !model.IsAbstract && !model.Reflective && resolvedDef is not null
            && !model.FullName.StartsWith("System.", StringComparison.Ordinal)
            && (!_scanner.HasPublicParameterlessCtor(model.Type) || Scanner.HasRequiredMembers(resolvedDef)))
        {
            // Concrete class without a public parameterless ctor (or with required members): the reader constructs
            // it through RuntimeHelpers.GetUninitializedObject (no generation failure, no silent base-type downgrade).
            model.UseUninitialized = true;
        }
        if (!model.Reflective && !model.IsValueType && resolvedDef is not null)
        {
            // Every abstract base class in a reachable save type's inheritance chain is also a polymorphic root:
            // scan its derived types even when no member is declared with that base type (e.g. StardewValley.Character
            // is never a declared member type, but mod Character subclasses can still exist in the save graph).
            foreach ((TypeDefinition baseDef, TypeReference baseClosed, Dictionary<int, TypeReference> _) in _scanner.Chain(model.Type).Skip(1))
            {
                if (!baseDef.IsAbstract || baseDef.HasGenericParameters || baseDef.FullName.Contains('<')) continue;
                if (!_scanner.TypeAccessibleForEmit(baseClosed)) continue;
                string baseFull = Scanner.FullNameOf(baseClosed);
                if (_scanner.StructModels.ContainsKey(baseFull)) continue;
                try
                {
                    _scanner.CurrentContext = model.FullName;
                    _scanner.Classify(baseClosed);
                }
                catch (InvalidOperationException)
                {
                    // The concrete model already carries the inherited members; the abstract root is not required.
                }
            }

            List<TypeDefinition> derived = _scanner.DerivedTypesFor(model.Type);
            derived.Sort((a, b) => Depth(b, resolvedDef).CompareTo(Depth(a, resolvedDef)));
            foreach (TypeDefinition d in derived)
            {
                if (d.HasGenericParameters)
                {
                    // Open generic definitions cannot be dispatched (their closed instances are emitted when
                    // referenced by a member or a registered serializer type).
                    _warnings.Add($"Skipping open generic derived definition '{d.FullName}' (derived from '{model.FullName}').");
                    continue;
                }

                var dref = (TypeReference)d;
                // Concrete struct-like derived types (skip ones classified as collections/wrappers/dictionaries).
                if (!_scanner.TypeAccessibleForEmit(dref))
                {
                    // Non-public derived type (e.g. Unlockable_Bundles.Lib.BundleDictionary : LocationWeather):
                    // serialized through the runtime reflection codec with a generated member plan, dispatched by
                    // runtime type on write and by $type wire name on read; never downgraded to the base type.
                    RegisterReflectiveDerived(model, dref, d);
                    continue;
                }

                try
                {
                    KindInfo dk = _scanner.Classify(dref);
                    if (dk.Kind == JsonKind.Struct) model.DerivedFullNames.Add(Scanner.FullNameOf(dref));
                    else if (dk.Kind == JsonKind.Reflection) RegisterReflectiveDerived(model, dref, d);
                }
                catch (InvalidOperationException ex)
                {
                    // A reachable derived type that cannot be represented is a build error: silently falling back to
                    // the base type loses mod state (and crashes on load with InvalidCastException).
                    _scanner.Errors.Add($"Derived type '{d.FullName}' (derived from '{model.FullName}') cannot be generated: {ex.Message}");
                }
            }
        }
    }

    private void RegisterReflectiveDerived(TypeModel model, TypeReference dref, TypeDefinition d)
    {
        string wire = Scanner.FullNameOf(dref);
        string clr = Scanner.ClrFullNameOf(dref);
        string asm = _scanner.AsmNameOf(dref);
        foreach (ReflectiveDerivedEntry existing in model.ReflectiveDerived)
        {
            if (existing.WireFullName == wire && existing.AssemblyName == asm) return;
        }

        model.ReflectiveDerived.Add(new ReflectiveDerivedEntry { WireFullName = wire, ClrFullName = clr, AssemblyName = asm });
        _scanner.EnsureReflectiveModel(dref);
    }

    private static KindInfo ReflectionKind(TypeReference type) =>
        new KindInfo { Kind = JsonKind.Reflection, CsType = "object", Type = type };

    private static bool IsInitOnlySetter(PropertyDefinition prop)
    {
        MethodDefinition? setter = prop.SetMethod;
        if (setter is null) return false;
        TypeReference rt = setter.ReturnType;
        while (rt is RequiredModifierType rm)
        {
            if (rm.ModifierType.FullName == "System.Runtime.CompilerServices.IsExternalInit") return true;
            rt = rm.ElementType;
        }

        return false;
    }

    private static bool IsValidCSharpIdentifier(string name)
    {
        if (string.IsNullOrEmpty(name) || !(char.IsLetter(name[0]) || name[0] == '_')) return false;
        for (int i = 1; i < name.Length; i++)
        {
            if (!(char.IsLetterOrDigit(name[i]) || name[i] == '_')) return false;
        }

        return true;
    }

    private static bool IsFillableInPlace(MemberModel m, KindInfo kind)
    {
        // A get-only array property cannot be assigned or cleared through a setter (readonly fields are replaced
        // via Unsafe.AsRef); skip it instead of emitting an invalid assignment.
        if (kind.Kind == JsonKind.Collection) return m.IsField || !kind.ArrayTarget;
        return kind.Kind is JsonKind.Dictionary or JsonKind.ScalarWrapper or JsonKind.Reflection;
    }

    private int Depth(TypeDefinition candidate, TypeDefinition baseDef)
    {
        int depth = 0;
        TypeDefinition? cur = candidate;
        while (cur is not null && depth < 64)
        {
            if (cur.FullName == baseDef.FullName) return depth;
            cur = cur.BaseType is null ? null : _scanner.ResolveDef(cur.BaseType);
            depth++;
        }

        return depth;
    }

    private static void AddMember(MemberModel m, Dictionary<string, MemberModel> map, List<string> ordered)
    {
        if (!map.ContainsKey(m.Name)) ordered.Add(m.Name);
        map[m.Name] = m;
    }

    private static bool HasXmlIgnore(ICustomAttributeProvider provider) =>
        provider.HasCustomAttributes && provider.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Xml.Serialization.XmlIgnoreAttribute");

    private string? FindShouldSerialize(TypeDefinition def, string memberName)
    {
        string wanted = "ShouldSerialize" + memberName;
        if (!IsValidCSharpIdentifier(wanted)) return null;
        foreach ((TypeDefinition d, _, _) in _scanner.Chain(def))
        {
            foreach (MethodDefinition m in d.Methods)
            {
                if (m.Name == wanted && !m.IsStatic && m.Parameters.Count == 0 && m.ReturnType.FullName == "System.Boolean" && m.IsPublic) return wanted;
            }
        }

        return null;
    }

    private string MemberCs(MemberModel m) => m.Kind.Kind switch
    {
        JsonKind.Struct => _scanner.StructModels[Scanner.FullNameOf(m.Kind.Type)].CsType,
        _ => m.Kind.CsType,
    };

    private TypeModel? FindDerivedModel(string derivedFull)
    {
        if (_scanner.StructModels.TryGetValue(derivedFull, out TypeModel? dm))
        {
            return dm;
        }

        TypeReference? dref = _scanner.FindType(derivedFull);
        if (dref is null) return null;
        return _scanner.StructModels.TryGetValue(ScanFullNameOf(dref), out dm) ? dm : null;
    }

    /// <summary>
    /// Adds already-emitted concrete models (closed-generic derived instances, interface implementers referenced
    /// elsewhere) to every assignable base model's dispatch list.
    /// </summary>
    private void AddModelDerivedDispatch(List<TypeModel> order)
    {
        foreach (TypeModel baseModel in order)
        {
            if (baseModel.Reflective || baseModel.IsValueType) continue;
            foreach (TypeModel candidate in order)
            {
                if (ReferenceEquals(baseModel, candidate) || candidate.Reflective || candidate.IsValueType || candidate.IsAbstract) continue;
                if (!ModelDerivesFrom(candidate.Type, baseModel.Type)) continue;
                if (!baseModel.DerivedFullNames.Contains(candidate.FullName)) baseModel.DerivedFullNames.Add(candidate.FullName);
            }
        }
    }

    private bool ModelDerivesFrom(TypeReference candidate, TypeReference baseType)
    {
        string baseFull = Scanner.FullNameOf(baseType);
        foreach ((TypeDefinition _, TypeReference closed, Dictionary<int, TypeReference> _) in _scanner.Chain(candidate))
        {
            if (Scanner.FullNameOf(closed) == baseFull) return true;
        }

        foreach (TypeReference iface in _scanner.Interfaces(candidate))
        {
            if (Scanner.FullNameOf(iface) == baseFull) return true;
        }

        return false;
    }

    private void EmitAbstract(TypeModel model)
    {
        string cs = model.CsType;
        Line($"private static void W_{model.Key}(global::{_options.Namespace}.JsonOut w, {cs} o)");
        Line("{");
        _indent++;
        foreach (string derivedFull in model.DerivedFullNames)
        {
            TypeModel? dm = FindDerivedModel(derivedFull);
            if (dm is null) continue;
            Line($"if (o is {dm.CsType} __d_{dm.Key}) {{ W_{dm.Key}(w, __d_{dm.Key}); return; }}");
        }

        if (model.ReflectiveDerived.Count > 0)
        {
            Line($"if (global::{_options.Namespace}.SaveJsonDynamic.WritePlannedValue(w, o)) return;");
        }

        // Unknown derived runtime type (e.g. closed generic instantiation of an open-generic mod type or a type from
        // an unscanned assembly): serialize through the runtime reflection codec with its $type instead of failing
        // the whole save.
        Line($"global::{_options.Namespace}.SaveJsonDynamic.WriteDynamicValue(w, o);");
        _indent--;
        Line("}");
        Line();
        string retCs = cs + "?";
        Line($"private static {retCs} R_{model.Key}(global::{_options.Namespace}.JsonIn r)");
        Line("{");
        _indent++;
        Line("int __t = r.BeginTypedObj();");
        Line("if (__t == -1) return default;");
        var abstractTargets = new List<TypeModel>();
        foreach (string derivedFull in model.DerivedFullNames)
        {
            TypeModel? dm = FindDerivedModel(derivedFull);
            if (dm is null) continue;
            abstractTargets.Add(dm);
        }

        EmitTypeHashSwitch(abstractTargets);
        EmitReflectiveChecks(model, cs);
        Line($"object? __dyn = global::{_options.Namespace}.SaveJsonDynamic.ReadDynamicObjectBody(r, typeof({cs}));");
        Line($"if (__dyn is {cs} __dyn_v) return __dyn_v;");
        Line("return default;");
        _indent--;
        Line("}");
        Line();
    }

    private void EmitReflectiveChecks(TypeModel model, string cs)
    {
        foreach (ReflectiveDerivedEntry entry in model.ReflectiveDerived)
        {
            string p = "__p_" + NextId();
            // ReadPlannedBody returns SaveJsonRaw when the planned type no longer resolves (removed mod): keep the
            // raw value from being cast to the base type (InvalidCastException); treat it as an unknown element.
            Line($"if (r.TypeIs({U8Literal(entry.WireFullName)}))");
            Line("{");
            _indent++;
            Line($"object? {p} = global::{_options.Namespace}.SaveJsonDynamic.ReadPlannedBody(r, {Literal(entry.WireFullName)});");
            Line($"if ({p} is {cs} {p}_v) return {p}_v;");
            Line("return default;");
            _indent--;
            Line("}");
        }
    }

    private void EmitType(TypeModel model)
    {
        if (!_emitted.Add(model.Key)) return;
        if (model.IsAbstract)
        {
            EmitAbstract(model);
            return;
        }

        string cs = model.CsType;

        // W_<Key>(JsonOut, T): runtime-type dispatch to derived types, else body.
        Line($"private static void W_{model.Key}(global::{_options.Namespace}.JsonOut w, {cs} o)");
        Line("{");
        _indent++;
        if (model.DerivedFullNames.Count > 0)
        {
            foreach (string derivedFull in model.DerivedFullNames)
            {
                TypeModel? dm = FindDerivedModel(derivedFull);
                if (dm is null) continue;
                Line($"if (o is {dm.CsType} __d_{dm.Key}) {{ W_{dm.Key}(w, __d_{dm.Key}); return; }}");
            }
        }

        if (model.ReflectiveDerived.Count > 0)
        {
            Line($"if (global::{_options.Namespace}.SaveJsonDynamic.WritePlannedValue(w, o)) return;");
        }

        if (!model.IsValueType)
        {
            // Unknown derived runtime type (open-generic closed instance, type from an unscanned assembly): write it
            // through the runtime reflection codec instead of throwing and aborting the save.
            Line($"if (o.GetType() != typeof({cs})) {{ global::{_options.Namespace}.SaveJsonDynamic.WriteDynamicValue(w, o); return; }}");
        }

        Line($"W_{model.Key}_B(w, o);");
        _indent--;
        Line("}");
        Line();

        // W_<Key>_B: body.
        Line($"private static void W_{model.Key}_B(global::{_options.Namespace}.JsonOut w, {cs} o)");
        Line("{");
        _indent++;
        Line("w.BeginObj();");
        Line($"w.Key(\"$type\"); w.Str({Literal(model.FullName)});");
        foreach (MemberModel m in model.Members)
        {
            if (m.Kind.Kind == JsonKind.Reflection || m.ReflectiveAccess)
            {
                Line($"global::{_options.Namespace}.SaveJsonDynamic.WriteReflectiveMember(w, o, {EmitTypeSpec(m.DeclaringType)}, {Literal(m.Name)}, {BoolLiteral(m.IsField)}, {StringOrNull(m.ShouldSerialize)}, {EmitTypeSpec(m.Type)});");
                continue;
            }

            string access = "o." + Scanner.EscapeIdent(m.Name);
            if (m.ShouldSerialize is not null)
            {
                Line($"if ((({m.DeclaringCsType})o).{Scanner.EscapeIdent(m.ShouldSerialize)}())");
                Line("{");
                _indent++;
            }

            Line($"w.Key({Literal(m.Name)});");
            EmitWriteValue(access, m.Kind);
            if (m.ShouldSerialize is not null)
            {
                _indent--;
                Line("}");
            }
        }

        Line("w.EndObj();");
        _indent--;
        Line("}");
        Line();

        // R_<Key>: dispatch on $type.
        string retCs = model.IsValueType ? cs : cs + "?";
        Line($"private static {retCs} R_{model.Key}(global::{_options.Namespace}.JsonIn r)");
        Line("{");
        _indent++;
        Line("int __t = r.BeginTypedObj();");
        Line("if (__t == -1) return default;");
        if (!model.IsValueType && (model.DerivedFullNames.Count > 0 || model.ReflectiveDerived.Count > 0))
        {
            var dispatchTargets = new List<TypeModel>();
            foreach (string derivedFull in model.DerivedFullNames)
            {
                TypeModel? dm = FindDerivedModel(derivedFull);
                if (dm is null) continue;
                dispatchTargets.Add(dm);
            }

            dispatchTargets.Add(model);
            EmitTypeHashSwitch(dispatchTargets);
            EmitReflectiveChecks(model, cs);
            Line($"object? __dyn = global::{_options.Namespace}.SaveJsonDynamic.ReadDynamicObjectBody(r, typeof({cs}));");
            Line($"if (__dyn is {cs} __dyn_v) return __dyn_v;");
            Line("return default;");
        }
        else
        {
            Line($"return R_{model.Key}_B(r);");
        }

        _indent--;
        Line("}");
        Line();

        // R_<Key>_B: body.
        Line($"private static {cs} R_{model.Key}_B(global::{_options.Namespace}.JsonIn r)");
        Line("{");
        _indent++;
        if (model.IsValueType) Line($"{cs} o = default;");
        else if (model.UseUninitialized) Line($"var o = ({cs})global::System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof({cs}));");
        else Line($"var o = new {cs}();");
        // Prologue: pre-create empty settable collections/dictionaries and arrays so missing JSON members behave like
        // the XML reader (which always materializes empty collections). init-only members are assigned by the
        // reflection path and must not be assigned here (CS8852).
        foreach (MemberModel m in model.Members)
        {
            if (!m.CanSet || m.ReflectiveAccess) continue;
            string escaped = "o." + Scanner.EscapeIdent(m.Name);
            if (m.Kind.Kind == JsonKind.Collection)
            {
                if (m.Kind.ArrayTarget)
                {
                    Line($"{escaped} = global::System.Array.Empty<{m.Kind.Elem!.CsType}>();");
                }
                else if (m.Kind.HasDefaultCtor)
                {
                    TrackWarmupType(m.Kind.CsType);
                    EmitPrologueNew(escaped, m.Kind.CsType);
                }
                else if (m.Kind.NewCs is not null)
                {
                    TrackWarmupType(m.Kind.NewCs);
                    EmitPrologueNew(escaped, m.Kind.NewCs);
                }
            }
            else if (m.Kind.Kind == JsonKind.Dictionary)
            {
                if (m.Kind.HasDefaultCtor)
                {
                    TrackWarmupType(m.Kind.CsType);
                    EmitPrologueNew(escaped, m.Kind.CsType);
                }
                else if (m.Kind.NewCs is not null)
                {
                    TrackWarmupType(m.Kind.NewCs);
                    EmitPrologueNew(escaped, m.Kind.NewCs);
                }
            }
        }

        var keyGroups = new Dictionary<int, List<MemberModel>>();
        foreach (MemberModel m in model.Members)
        {
            int mh = NameHash(m.Name);
            if (!keyGroups.TryGetValue(mh, out List<MemberModel>? kmembers)) keyGroups[mh] = kmembers = new List<MemberModel>();
            kmembers.Add(m);
        }

        Line("int __h;");
        Line("while ((__h = r.NextKeyHash()) != 0)");
        Line("{");
        _indent++;
        Line("switch (__h)");
        Line("{");
        _indent++;
        foreach (var pair in keyGroups.OrderBy(static p => p.Key))
        {
            Line($"case {pair.Key}:");
            _indent++;
            List<MemberModel> group = pair.Value;
            for (int gi = 0; gi < group.Count; gi++)
            {
                MemberModel m = group[gi];
                string cond = $"r.KeyIs({U8Literal(m.Name)})";
                Line(gi == 0 ? $"if ({cond})" : $"else if ({cond})");
                Line("{");
                _indent++;
                string mark = "__m_" + NextId();
                bool structuralRoot = model.FullName == _options.RootTypeName.Replace('+', '.')
                    && m.Kind.Kind is JsonKind.Struct or JsonKind.Collection or JsonKind.Dictionary;
                if (structuralRoot)
                {
                    // Structural root containers (player, locations, farmhands): a wrong-kind/corrupt container must
                    // fail deserialization so SaveGame.TryReadSaveFile falls back to _old instead of loading an
                    // empty/partial world. Read directly without the tolerant member catch.
                    if (m.Kind.Kind == JsonKind.Reflection || m.ReflectiveAccess)
                    {
                        string declSpec = EmitTypeSpec(m.DeclaringType);
                        string typeSpec = EmitTypeSpec(m.Type);
                        Line($"global::{_options.Namespace}.SaveJsonDynamic.ReadReflectiveMember(r, o, {declSpec}, {Literal(m.Name)}, {BoolLiteral(m.IsField)}, {typeSpec});");
                    }
                    else
                    {
                        ReadMemberInto(m, "o." + Scanner.EscapeIdent(m.Name), model.FullName);
                    }

                    _indent--;
                    Line("}");
                    continue;
                }

                Line($"global::{_options.Namespace}.JsonIn.Mark {mark} = r.Save();");
                Line("try");
                Line("{");
                _indent++;
                if (m.Kind.Kind == JsonKind.Reflection || m.ReflectiveAccess)
                {
                    string declSpec = EmitTypeSpec(m.DeclaringType);
                    string typeSpec = EmitTypeSpec(m.Type);
                    if (model.IsValueType)
                    {
                        string box = "__rb_" + NextId();
                        Line($"object {box} = o;");
                        Line($"global::{_options.Namespace}.SaveJsonDynamic.ReadReflectiveMember(r, {box}, {declSpec}, {Literal(m.Name)}, {BoolLiteral(m.IsField)}, {typeSpec});");
                        Line($"o = ({cs}){box};");
                    }
                    else
                    {
                        Line($"global::{_options.Namespace}.SaveJsonDynamic.ReadReflectiveMember(r, o, {declSpec}, {Literal(m.Name)}, {BoolLiteral(m.IsField)}, {typeSpec});");
                    }
                }
                else
                {
                    ReadMemberInto(m, "o." + Scanner.EscapeIdent(m.Name), model.FullName);
                }

                _indent--;
                Line("}");
                Line($"catch (global::System.Exception __ex) when (global::{_options.Namespace}.JsonIn.IsRecoverableValueError(__ex))");
                Line("{");
                _indent++;
                Line($"r.Restore({mark});");
                Line("r.SkipValue();");
                _indent--;
                Line("}");

                _indent--;
                Line("}");
            }

            Line("else");
            Line("{");
            _indent++;
            Line("r.SkipValue();");
            _indent--;
            Line("}");
            Line("break;");
            _indent--;
        }

        Line("default:");
        _indent++;
        Line("r.SkipValue();");
        Line("break;");
        _indent--;
        _indent--;
        Line("}");
        _indent--;
        Line("}");
        Line("return o;");
        _indent--;
        Line("}");
        Line();
    }

    private void EmitPrologueNew(string target, string typeName)
    {
        // A throwing static constructor on a mod collection type must not make the whole model unreadable;
        // leave the member unset (null) when its container cannot be created.
        Line("try");
        Line("{");
        _indent++;
        Line($"{target} = new {typeName}();");
        _indent--;
        Line("}");
        Line("catch (global::System.Exception) { }");
    }

    private static string ScanFullNameOf(TypeReference tr) => Scanner.FullNameOf(tr);

    private static string Literal(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20 || c == '\u2028' || c == '\u2029')
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        sb.Append('"');
        return sb.ToString();
    }

    private static string BoolLiteral(bool value) => value ? "true" : "false";

    private static string StringOrNull(string? value) => value is null ? "null" : Literal(value);

    /// <summary>Emits a <c>SaveJsonTypeSpec</c> constructor expression for a Cecil type reference.</summary>
    private string EmitTypeSpec(TypeReference tr)
    {
        if (tr is ArrayType arr)
        {
            return $"new global::{_options.Namespace}.SaveJsonTypeSpec({EmitTypeSpec(arr.ElementType)}, {arr.Rank})";
        }

        if (tr is GenericInstanceType git)
        {
            var args = new StringBuilder();
            for (int i = 0; i < git.GenericArguments.Count; i++)
            {
                if (i > 0) args.Append(", ");
                args.Append(EmitTypeSpec(git.GenericArguments[i]));
            }

            return $"new global::{_options.Namespace}.SaveJsonTypeSpec({Literal(Scanner.ClrFullNameOf(git.ElementType))}, {Literal(_scanner.AsmNameOf(git.ElementType))}, new global::{_options.Namespace}.SaveJsonTypeSpec[] {{ {args} }})";
        }

        if (tr is GenericParameter)
        {
            throw new InvalidOperationException("Open generic parameter cannot be emitted into a type spec.");
        }

        return $"new global::{_options.Namespace}.SaveJsonTypeSpec({Literal(Scanner.ClrFullNameOf(tr))}, {Literal(_scanner.AsmNameOf(tr))})";
    }

    private void EmitWriteValue(string expr, KindInfo k)
    {
        switch (k.Kind)
        {
            case JsonKind.String: Line($"w.Str({expr});"); break;
            case JsonKind.Bool: Line($"w.Bool({expr});"); break;
            case JsonKind.Int64: Line($"w.Int64((long)({expr}));"); break;
            case JsonKind.UInt64: Line($"w.UInt64((ulong)({expr}));"); break;
            case JsonKind.Single: Line($"w.Float({expr});"); break;
            case JsonKind.Double: Line($"w.Double({expr});"); break;
            case JsonKind.Decimal: Line($"w.Str(({expr}).ToString(global::System.Globalization.CultureInfo.InvariantCulture));"); break;
            case JsonKind.Char: Line($"w.Str(({expr}).ToString());"); break;
            case JsonKind.Guid: Line($"w.Guid({expr});"); break;
            case JsonKind.TimeSpan: Line($"w.Str(({expr}).ToString(null, global::System.Globalization.CultureInfo.InvariantCulture));"); break;
            case JsonKind.DateTime: Line($"w.Str(({expr}).ToString(\"O\", global::System.Globalization.CultureInfo.InvariantCulture));"); break;
            case JsonKind.Enum: Line($"w.Int64((long)({expr}));"); break;
            case JsonKind.Nullable:
                Line($"var __nv_{NextId()} = {expr};");
                {
                    string v = "__nv_" + _lastId;
                    Line($"if ({v}.HasValue)");
                    Line("{");
                    _indent++;
                    EmitWriteValue(v + ".Value", k.Inner!);
                    _indent--;
                    Line("}");
                    Line("else { w.Null(); }");
                }

                break;
            case JsonKind.Struct:
                {
                    TypeModel sm = _scanner.StructModels[ScanFullNameOf(k.Type)];
                    if (sm.IsValueType)
                    {
                        Line($"W_{sm.Key}(w, {expr});");
                    }
                    else
                    {
                        Line($"if ((object?){expr} == null) {{ w.Null(); }} else {{ W_{sm.Key}(w, {expr}); }}");
                    }
                }

                break;
            case JsonKind.ScalarWrapper:
                {
                    // Wrapper members are reference types and may legitimately be null: write JSON null instead of
                    // dereferencing .Value (NullReferenceException broke the whole save).
                    string wv = "__w_" + NextId();
                    Line($"var {wv} = {expr};");
                    Line($"if ((object?){wv} == null) {{ w.Null(); }}");
                    Line("else");
                    Line("{");
                    _indent++;
                    if (k.Inner!.Kind is JsonKind.Collection or JsonKind.Dictionary)
                    {
                        string local = "__wv_" + NextId();
                        Line($"var {local} = {wv}.Value;");
                        EmitWriteValue(local, k.Inner);
                    }
                    else
                    {
                        EmitWriteValue(wv + ".Value", k.Inner);
                    }

                    _indent--;
                    Line("}");
                }

                break;
            case JsonKind.Collection:
                {
                    string c = "__c_" + NextId();
                    string it = "__it_" + _lastId;
                    Line($"var {c} = {expr};");
                    Line($"if ({c} == null) {{ w.Null(); }}");
                    Line("else");
                    Line("{");
                    _indent++;
                    Line("w.BeginArr();");
                    if (k.FillMethod == "Push")
                    {
                        // Stack<T> enumerates top -> bottom: write bottom -> top so pushing in order rebuilds it.
                        string items = "__si_" + NextId();
                        string index = "__ix_" + _lastId;
                        Line($"var {items} = new global::System.Collections.Generic.List<{k.Elem!.CsType}>({c});");
                        Line($"for (int {index} = {items}.Count - 1; {index} >= 0; {index}--)");
                        Line("{");
                        _indent++;
                        EmitWriteValue($"{items}[{index}]", k.Elem!);
                        _indent--;
                        Line("}");
                    }
                    else
                    {
                        Line($"foreach (var {it} in {c})");
                        Line("{");
                        _indent++;
                        EmitWriteValue(it, k.Elem!);

                        _indent--;
                        Line("}");
                    }

                    Line("w.EndArr();");
                    _indent--;
                    Line("}");
                }

                break;
            case JsonKind.Dynamic:
                Line($"W_Dyn(w, {expr});");
                break;
            case JsonKind.Reflection:
                Line($"global::{_options.Namespace}.SaveJsonDynamic.WriteTypedValue(w, (object?){expr}, {EmitTypeSpec(k.Type)});");
                break;
            case JsonKind.Dictionary:
                {
                    string d = "__d_" + NextId();
                    Line($"var {d} = {expr};");
                    Line($"if ({d} == null) {{ w.Null(); }}");
                    Line("else");
                    Line("{");
                    _indent++;
                    bool stringKey = k.Key!.Kind == JsonKind.String;
                    if (stringKey) Line("w.BeginObj();"); else Line("w.BeginArr();");
                    string kvName = "__kv_" + NextId();
                    if (k.DictKvEnum)
                    {
                        Line($"foreach (var {kvName} in {d})");
                        Line("{");
                        _indent++;
                        EmitWriteDictEntry(kvName, k, stringKey);
                        _indent--;
                        Line("}");
                    }
                    else
                    {
                        string batchName = "__batch_" + NextId();
                        Line($"foreach (var {batchName} in {d})");
                        Line("{");
                        _indent++;
                        Line($"foreach (var {kvName} in {batchName})");
                        Line("{");
                        _indent++;
                        EmitWriteDictEntry(kvName, k, stringKey);
                        _indent--;
                        Line("}");
                        _indent--;
                        Line("}");
                    }

                    if (stringKey) Line("w.EndObj();"); else Line("w.EndArr();");
                    _indent--;
                    Line("}");
                }

                break;
        }
    }

    private void EmitWriteDictEntry(string kv, KindInfo k, bool stringKey)
    {
        if (stringKey)
        {
            Line($"w.Key((string){kv}.Key);");
            EmitWriteValue($"{kv}.Value", k.Val!);
        }
        else
        {
            Line("w.BeginArr();");
            EmitWriteValue($"{kv}.Key", k.Key!);
            EmitWriteValue($"{kv}.Value", k.Val!);
            Line("w.EndArr();");
        }
    }

    private string _dbg = string.Empty;
    private int _idCounter;
    private int _lastId;
    private int NextId() { _lastId = ++_idCounter; return _lastId; }

    // SerializableDictionary<TKey, TValue> static constructors call the game's
    // SaveSerializer.GetSerializer(Type), which mutates a plain Dictionary<Type, XmlSerializer> without a lock.
    // Parallel slice readers would race in that cctor (observed: ArgumentException "An item with the same key has
    // already been added. Key: Vector2"), so the generator emits WarmupForParallel(), called on the caller thread
    // before helpers start: it instantiates every SerializableDictionary<,> type the reader uses exactly once,
    // which runs those cctors serialized and fills the SaveSerializer lookup.
    private readonly SortedSet<string> _warmupTypes = new(StringComparer.Ordinal);

    private void TrackWarmupType(string csType)
    {
        // Warm every concrete non-System collection/dictionary/wrapper type the reader can instantiate on a worker
        // thread (not just the exact SerializableDictionary<,> prefix): subclasses such as StatsDictionary<T> run the
        // base SerializableDictionary<,> cctor as well.
        if (string.IsNullOrEmpty(csType) || csType.StartsWith("global::System.", StringComparison.Ordinal)) return;
        _warmupTypes.Add(csType);
    }

    private bool IsParallelLocationsMember(string owner, MemberModel m) =>
        owner == _options.RootTypeName
        && m.Name == "locations"
        && m.Kind.Kind == JsonKind.Collection
        && !m.Kind.ArrayTarget
        && m.CanSet
        && m.Kind.Elem is { Kind: JsonKind.Struct } elem
        && ScanFullNameOf(elem.Type) == "StardewValley.GameLocation";

    private void ReadMemberInto(MemberModel m, string target, string owner)
    {
        _dbg = owner + "." + m.Name + " [kind " + m.Kind.Kind + "]";
        if (IsParallelLocationsMember(owner, m))
        {
            // 98 % of the save JSON is this array (80-83 GameLocation objects, Farm alone up to ~1.4 MB); the
            // generated reader hands it to SaveJsonParallel, which slices the array, parses the slices on helper
            // threads (core 1-2 on Switch) and returns the list in declared order.
            Line($"{target} = global::{_options.Namespace}.SaveJsonParallel.ReadLocations(r, ReadLocation)!;");
            return;
        }
        switch (m.Kind.Kind)
        {
            case JsonKind.Collection:
                {
                    KindInfo k = m.Kind;
                    bool replaceReadonlyField = !m.CanSet && m.IsField;
                    if (k.ArrayTarget)
                    {
                        string c = "__c_" + NextId();
                        string list = "__l_" + _lastId;
                        if (replaceReadonlyField)
                        {
                            Line($"if (r.TryNull()) {{ global::System.Runtime.CompilerServices.Unsafe.AsRef(in {target}) = null!; }}");
                        }
                        else
                        {
                            Line($"if (r.TryNull()) {{ {target} = null; }}");
                        }

                        Line("else");
                        Line("{");
                        _indent++;
                        Line($"var {list} = new global::System.Collections.Generic.List<{k.Elem!.CsType}>();");
                        Line("if (r.BeginArr()) { do {");
                        _indent++;
                        EmitReadCollectionItem(k.Elem!, list, null, k);
                        _indent--;
                        Line("} while (r.NextItem()); }");
                        if (replaceReadonlyField)
                        {
                            Line($"global::System.Runtime.CompilerServices.Unsafe.AsRef(in {target}) = {list}.ToArray();");
                        }
                        else
                        {
                            Line($"{target} = {list}.ToArray();");
                        }

                        _indent--;
                        Line("}");
                    }
                    else if (replaceReadonlyField && k.HasDefaultCtor)
                    {
                        // Read-only field of a collection type with a default constructor: the XML reader replaces
                        // the field with a fresh instance (the fresh NetDictionary has no owner addedEvent listeners,
                        // matching the XML path); generated code writes the initonly field through Unsafe.AsRef.
                        string c = "__c_" + NextId();
                        TrackWarmupType(k.CsType);
                        Line($"var {c} = new {k.CsType}();");
                        Line("if (!r.TryNull() && r.BeginArr()) { do {");
                        _indent++;
                        EmitReadCollectionItem(k.Elem!, c, null, k);
                        _indent--;
                        Line("} while (r.NextItem()); }");
                        Line($"global::System.Runtime.CompilerServices.Unsafe.AsRef(in {target}) = {c};");
                    }
                    else if (m.CanSet && !k.HasDefaultCtor && k.NewCs is not null)
                    {
                        // Settable interface collection member: build a compatible concrete container (List<T> /
                        // HashSet<T>) and assign it. Concrete non-constructible collection types are classified as
                        // Reflection members instead (assigning List<T> to them would not compile).
                        string c = "__c_" + NextId();
                        string newCs = k.NewCs;
                        TrackWarmupType(newCs);
                        Line($"if (r.TryNull()) {{ {target} = null!; }}");
                        Line("else");
                        Line("{");
                        _indent++;
                        Line($"var {c} = new {newCs}();");
                        Line("if (r.BeginArr()) { do {");
                        _indent++;
                        EmitReadCollectionItem(k.Elem!, c, null, k);
                        _indent--;
                        Line("} while (r.NextItem()); }");
                        Line($"{target} = {c};");
                        _indent--;
                        Line("}");
                    }
                    else
                    {
                        string c = "__c_" + NextId();
                        Line($"var {c} = {target};");
                        Line($"if ({c} == null) {{ r.SkipValue(); }}");
                        if (m.CanSet) Line($"else if (r.TryNull()) {{ {target} = null!; }}");
                        else Line("else if (r.TryNull()) { }");
                        Line("else");
                        Line("{");
                        _indent++;
                        if (!k.DirectAdd && k.FillMethod is null or "Add")
                        {
                            Line($"((global::System.Collections.Generic.ICollection<{k.Elem!.CsType}>){c}).Clear();");
                        }
                        else if (k.FillMethod is "Enqueue" or "Push")
                        {
                            Line($"{c}.Clear();");
                        }

                        Line("if (r.BeginArr()) { do {");
                        _indent++;
                        EmitReadCollectionItem(k.Elem!, c, null, k);
                        _indent--;
                        Line("} while (r.NextItem()); }");
                        _indent--;
                        Line("}");
                    }
                }

                break;
            case JsonKind.Dictionary:
                {
                    KindInfo k = m.Kind;
                    string d = "__d_" + NextId();
                    bool stringKey = k.Key!.Kind == JsonKind.String;
                    bool replaceField = !m.CanSet && m.IsField && k.HasDefaultCtor;
                    if (replaceField)
                    {
                        TrackWarmupType(k.CsType);
                        Line($"var {d} = new {k.CsType}();");
                    }
                    else
                    {
                        Line($"var {d} = {target};");
                        if (!m.CanSet)
                        {
                            Line($"if ({d} == null) throw new global::{_options.Namespace}.SaveJsonFormatException(\"Dictionary member '{m.Name}' is null.\");");
                        }
                    }

                    bool settableMember = !replaceField && m.CanSet;
                    if (settableMember)
                    {
                        Line($"if (r.TryNull()) {{ {target} = null!; }}");
                        Line("else");
                        Line("{");
                        _indent++;
                        // Null / uninitialized settable dictionary member (e.g. ConcurrentDictionary or an interface
                        // member): create a compatible container instead of throwing.
                        Line($"if ({d} == null)");
                        Line("{");
                        _indent++;
                        if (k.HasDefaultCtor || k.NewCs is not null)
                        {
                            string newCs = k.NewCs ?? k.CsType;
                            TrackWarmupType(newCs);
                            Line($"{d} = new {newCs}();");
                            Line($"{target} = {d};");
                        }
                        else
                        {
                            Line($"throw new global::{_options.Namespace}.SaveJsonFormatException(\"Dictionary member '{m.Name}' is null.\");");
                        }

                        _indent--;
                        Line("}");
                        EmitReadDictionaryBody(k, d, stringKey, owner);
                        _indent--;
                        Line("}");
                    }
                    else
                    {
                        Line("if (!r.TryNull())");
                        Line("{");
                        _indent++;
                        EmitReadDictionaryBody(k, d, stringKey, owner);
                        _indent--;
                        Line("}");
                    }

                    if (replaceField)
                    {
                        Line($"global::System.Runtime.CompilerServices.Unsafe.AsRef(in {target}) = {d};");
                    }
                }

                break;
            case JsonKind.Nullable:
                Line($"if (r.TryNull()) {{ {target} = null; }} else {{ {target} = ({m.Kind.CsType}){ReadExpr(m.Kind.Inner!)}; }}");
                break;
            case JsonKind.ScalarWrapper:
                {
                    KindInfo wrapper = m.Kind;
                    bool assignable = m.CanSet || m.IsField;
                    if (assignable)
                    {
                        if (m.CanSet) Line($"if (r.TryNull()) {{ {target} = null!; }}");
                        else Line($"if (r.TryNull()) {{ global::System.Runtime.CompilerServices.Unsafe.AsRef(in {target}) = null!; }}");
                        Line("else");
                        Line("{");
                        _indent++;
                        if (wrapper.HasDefaultCtor)
                        {
                            // Mirror the XML reader: build a fresh wrapper instance (no owner cleanSet/addedEvent
                            // listeners attached) and store it into the member (initonly fields through Unsafe.AsRef).
                            string wv = "__wv_" + NextId();
                            Line($"{wrapper.CsType} {wv} = new {wrapper.CsType}();");
                            EmitFillWrapperValue(wv, wrapper, m.Name);
                            EmitAssign(target, m, wv);
                        }
                        else
                        {
                            string wv = "__wv_" + NextId();
                            Line($"var {wv} = {target};");
                            Line($"if ({wv} == null) {{ r.SkipValue(); }}");
                            Line("else");
                            Line("{");
                            _indent++;
                            EmitFillWrapperValue(wv, wrapper, m.Name);
                            _indent--;
                            Line("}");
                        }

                        _indent--;
                        Line("}");
                    }
                    else
                    {
                        // Get-only wrapper property (no replacement possible): fill the existing wrapper's value.
                        EmitFillWrapperValue(target, wrapper, m.Name);
                    }
                }

                break;
            default:
                if (m.Kind.IsValueType)
                {
                    Line($"{target} = {ReadExpr(m.Kind)};");
                }
                else
                {
                    Line($"if (r.TryNull()) {{ {target} = null; }} else {{ {target} = {ReadExpr(m.Kind)}; }}");
                }

                break;
        }
    }

    private void EmitFillWrapperValue(string wrapperExpr, KindInfo wrapper, string memberName)
    {
        KindInfo inner = wrapper.Inner!;
        if (inner.Kind is JsonKind.Collection or JsonKind.Dictionary)
        {
            ReadIntoExisting(wrapperExpr + ".Value", inner, memberName);
        }
        else if (inner.IsValueType || inner.Kind == JsonKind.Enum)
        {
            Line($"{wrapperExpr}.Value = {ReadExpr(inner)};");
        }
        else if (inner.Kind == JsonKind.String)
        {
            Line($"if (r.TryNull()) {{ {wrapperExpr}.Value = null!; }} else {{ {wrapperExpr}.Value = r.ReadString(); }}");
        }
        else
        {
            Line($"if (r.TryNull()) {{ {wrapperExpr}.Value = null!; }} else {{ {wrapperExpr}.Value = {ReadExpr(inner)}; }}");
        }
    }

    private void EmitReadDictionaryBody(KindInfo k, string d, bool stringKey, string? owner)
    {
        if (k.FillMethod == "Batch")
        {
            string b = "__b_" + NextId();
            string bs = k.BatchCs!;
            TrackWarmupType(bs);
            Line($"{bs}? {b} = null;");
            void EmitBatchEntry(string? staticKey)
            {
                KindInfo val = k.Val!;
                string keyE = staticKey ?? "__dk";
                if (val.IsValueType || val.Kind == JsonKind.Enum || val.Kind == JsonKind.String)
                {
                    Line($"var __dv_{NextId()} = {ReadExpr(val)};");
                    Line($"{b} ??= new {bs}(); {b}[{keyE}] = __dv_{_lastId};");
                }
                else if (val.Kind is JsonKind.Collection or JsonKind.Dictionary)
                {
                    string dv = "__dv_" + NextId();
                    EmitReadValueIntoLocal(val, dv, owner);
                    Line($"{b} ??= new {bs}(); {b}[{keyE}] = {dv};");
                }
                else
                {
                    Line($"if (r.TryNull()) {{ {b} ??= new {bs}(); {b}[{keyE}] = null!; }}");
                    Line("else");
                    Line("{");
                    _indent++;
                    Line($"var __dv_{NextId()} = {ReadExpr(val)};");
                    Line($"if (__dv_{_lastId} != null) {{ {b} ??= new {bs}(); {b}[{keyE}] = __dv_{_lastId}; }}");
                    _indent--;
                    Line("}");
                }
            }

            if (stringKey)
            {
                Line("if (r.TryBeginObj())");
                Line("{");
                _indent++;
                string bek = "__ek_" + NextId();
                Line($"string? {bek};");
                Line($"while (({bek} = r.NextKey()) != null)");
                Line("{");
                _indent++;
                EmitBatchEntry(bek + "!");
                _indent--;
                Line("}");
                _indent--;
                Line("}");
            }
            else
            {
                Line("if (r.BeginArr()) { do {");
                _indent++;
                Line("r.BeginArr();");
                Line($"var __dk = {ReadExpr(k.Key!)};");
                Line("r.NextItem();");
                EmitBatchEntry(null);
                Line("r.EndArr();");
                _indent--;
                Line("} while (r.NextItem()); }");
            }

            Line($"if ({b} != null) {{ {d}.Add({b}); }}");
        }
        else if (stringKey)
        {
            Line("if (r.TryBeginObj())");
            Line("{");
            _indent++;
            string ek = "__ek_" + NextId();
            Line($"string? {ek};");
            Line($"while (({ek} = r.NextKey()) != null)");
            Line("{");
            _indent++;
            EmitReadDictValueInto(k, d, keyExpr: ek + "!", owner);
            _indent--;
            Line("}");
            _indent--;
            Line("}");
        }
        else
        {
            Line("if (r.BeginArr())");
            Line("{");
            _indent++;
            Line("do");
            Line("{");
            _indent++;
            Line("r.BeginArr();");
            string dk = "__dk_" + NextId();
            Line($"var {dk} = {ReadExpr(k.Key!)};");
            Line("r.NextItem();");
            EmitReadDictValueInto(k, d, keyExpr: dk, owner);
            Line("r.EndArr();");
            _indent--;
            Line("} while (r.NextItem());");
            _indent--;
            Line("}");
        }
    }

    private void ReadIntoExisting(string target, KindInfo k, string memberName)
    {
        if (k.Kind == JsonKind.Collection)
        {
            string c = "__wc_" + NextId();
            if (k.ArrayTarget)
            {
                Line($"if (r.TryNull()) {{ {target} = null; }}");
                Line("else");
                Line("{");
                _indent++;
                Line($"var {c} = new global::System.Collections.Generic.List<{k.Elem!.CsType}>();");
                Line("if (r.BeginArr()) { do {");
                _indent++;
                EmitReadCollectionItem(k.Elem!, c, null, k);
                _indent--;
                Line("} while (r.NextItem()); }");
                Line($"{target} = {c}.ToArray();");
                _indent--;
                Line("}");
            }
            else if (k.HasDefaultCtor || k.NewCs is not null)
            {
                string newCs = k.NewCs ?? k.CsType;
                TrackWarmupType(newCs);
                Line($"if (r.TryNull()) {{ {target} = null!; }}");
                Line("else");
                Line("{");
                _indent++;
                Line($"var {c} = new {newCs}();");
                Line("if (r.BeginArr()) { do {");
                _indent++;
                EmitReadCollectionItem(k.Elem!, c, null, k);
                _indent--;
                Line("} while (r.NextItem()); }");
                Line($"{target} = {c};");
                _indent--;
                Line("}");
            }
            else
            {
                Line($"var {c} = {target};");
                Line($"if ({c} == null) {{ r.SkipValue(); }}");
                Line("else if (!r.TryNull())");
                Line("{");
                _indent++;
                if (!k.DirectAdd && k.FillMethod is null or "Add")
                {
                    Line($"((global::System.Collections.Generic.ICollection<{k.Elem!.CsType}>){c}).Clear();");
                }
                else if (k.FillMethod is "Enqueue" or "Push")
                {
                    Line($"{c}.Clear();");
                }

                Line("if (r.BeginArr()) { do {");
                _indent++;
                EmitReadCollectionItem(k.Elem!, c, null, k);
                _indent--;
                Line("} while (r.NextItem()); }");
                _indent--;
                Line("}");
            }
        }
        else if (k.Kind == JsonKind.Dictionary)
        {
            string d = "__wd_" + NextId();
            bool stringKey = k.Key!.Kind == JsonKind.String;
            if (k.HasDefaultCtor || k.NewCs is not null)
            {
                string newCs = k.NewCs ?? k.CsType;
                TrackWarmupType(newCs);
                Line($"if (r.TryNull()) {{ {target} = null!; }}");
                Line("else");
                Line("{");
                _indent++;
                Line($"var {d} = new {newCs}();");
                EmitReadDictionaryBody(k, d, stringKey, null);
                Line($"{target} = {d};");
                _indent--;
                Line("}");
            }
            else
            {
                Line($"var {d} = {target};");
                Line($"if ({d} == null) {{ r.SkipValue(); }}");
                Line("else if (!r.TryNull())");
                Line("{");
                _indent++;
                EmitReadDictionaryBody(k, d, stringKey, null);
                _indent--;
                Line("}");
            }
        }
        else
        {
            throw new InvalidOperationException($"Member '{memberName}': wrapper value kind {k.Kind} is not supported.");
        }
    }

    private void EmitReadCollectionItem(KindInfo elem, string targetCollection, string? owner = null, KindInfo? collKind = null)
    {
        bool complex = elem.Kind is JsonKind.Collection or JsonKind.Dictionary;
        if (complex)
        {
            string name = "__ci_" + NextId();
            EmitReadValueIntoLocal(elem, name, owner);
            Line($"{CastAdd(elem, targetCollection, name, collKind)};");
            return;
        }

        if (elem.IsValueType || elem.Kind == JsonKind.Enum)
        {
            Line($"var __ci_{NextId()} = {ReadExpr(elem)};");
            Line($"{CastAdd(elem, targetCollection, "__ci_" + _lastId, collKind)};");
        }
        else if (elem.Kind == JsonKind.String)
        {
            // JSON null stays null (mirrors <x xsi:nil="true" /> placeholders in lists such as Item.attachments).
            Line($"var __ci_{NextId()} = {ReadExpr(elem)};");
            Line($"{CastAdd(elem, targetCollection, "__ci_" + _lastId, collKind)};");
        }
        else
        {
            // Explicit JSON null stays null; a non-null value that reads as null was an unknown/removed $type (or a
            // failed reflective plan): drop the element instead of leaving a null hole in a typed collection.
            string v = "__ci_" + NextId();
            Line($"if (r.TryNull()) {{ {CastAdd(elem, targetCollection, "null!", collKind)}; }}");
            Line("else");
            Line("{");
            _indent++;
            Line($"var {v} = {ReadExpr(elem)};");
            Line($"if ({v} != null) {{ {CastAdd(elem, targetCollection, v, collKind)}; }}");
            _indent--;
            Line("}");
        }
    }

    private static int Fnv1a(string text)
    {
        uint h = 2166136261u;
        foreach (byte b in Encoding.UTF8.GetBytes(text)) h = unchecked((h ^ b) * 16777619u);
        int r = unchecked((int)h);
        return r == 0 ? 1 : r;
    }

    private int NameHash(string text)
    {
        if (!_hashCache.TryGetValue(text, out int h))
        {
            h = Fnv1a(text);
            _hashCache[text] = h;
        }

        return h;
    }

    private static string U8Literal(string value) => Literal(value) + "u8";

    private string EnumHelper(KindInfo k)
    {
        string cs = k.CsType;
        string sanitized = cs.Replace("global::", string.Empty);
        var sb = new StringBuilder(sanitized.Length);
        foreach (char ch in sanitized) sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        string name = "ReadEnum_" + sb;
        if (!_enumHelpers.ContainsKey(name)) _enumHelpers[name] = (cs, k.Type);
        return name + "(r)";
    }

    private static string EscapeIdent(string name) => name switch
    {
        "abstract" or "as" or "base" or "bool" or "break" or "byte" or "case" or "catch" or "char" or "checked" or "class" or "const" or "continue" or "decimal" or "default" or "delegate" or "do" or "double" or "else" or "enum" or "event" or "explicit" or "extern" or "false" or "finally" or "fixed" or "float" or "for" or "foreach" or "goto" or "if" or "implicit" or "in" or "int" or "interface" or "internal" or "is" or "lock" or "long" or "namespace" or "new" or "null" or "object" or "operator" or "out" or "override" or "params" or "private" or "protected" or "public" or "readonly" or "ref" or "return" or "sbyte" or "sealed" or "short" or "sizeof" or "stackalloc" or "static" or "string" or "struct" or "switch" or "this" or "throw" or "true" or "try" or "typeof" or "uint" or "ulong" or "unchecked" or "unsafe" or "ushort" or "using" or "virtual" or "void" or "volatile" or "while" => "@" + name,
        _ => name,
    };

    private void EmitEnumHelpers()
    {
        foreach (var pair in _enumHelpers.OrderBy(static p => p.Key, StringComparer.Ordinal))
        {
            string name = pair.Key;
            string cs = pair.Value.Cs;
            TypeDefinition? def = _scanner.ResolveDef(pair.Value.Type);
            Line($"private static {cs} {name}(global::{_options.Namespace}.JsonIn r)");
            Line("{");
            _indent++;
            Line("if (r.PeekKind() == '\"')");
            Line("{");
            _indent++;
            Line("string? __n = r.ReadString();");
            if (def is not null && def.IsEnum)
            {
                Line("switch (__n)");
                Line("{");
                _indent++;
                var seenNames = new HashSet<string>(StringComparer.Ordinal);
                foreach (FieldDefinition f in def.Fields)
                {
                    // Invalid C# enum member names are skipped (numeric values still round-trip).
                    if (!f.IsStatic || !f.HasConstant || !IsValidCSharpIdentifier(f.Name) || !seenNames.Add(f.Name)) continue;
                    Line($"case {Literal(f.Name)}: return {cs}.{EscapeIdent(f.Name)};");
                }

                _indent--;
                Line("}");
            }

            Line($"return global::System.Enum.TryParse<{cs}>(__n, true, out {cs} __ev) ? __ev : default;");
            _indent--;
            Line("}");
            Line($"return ({cs})r.ReadInt64();");
            _indent--;
            Line("}");
            Line();
        }
    }

    private string WrapperHelper(KindInfo k)
    {
        string cs = k.CsType;
        string sanitized = cs.Replace("global::", string.Empty);
        var sb = new StringBuilder(sanitized.Length);
        foreach (char ch in sanitized) sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        string name = "ReadWrapper_" + sb;
        if (!_wrapperHelpers.ContainsKey(name)) _wrapperHelpers[name] = (cs, k);
        return name + "(r)";
    }

    private void EmitWrapperHelpers()
    {
        foreach (var pair in _wrapperHelpers.OrderBy(static p => p.Key, StringComparer.Ordinal))
        {
            string name = pair.Key;
            string cs = pair.Value.Cs;
            KindInfo wrapper = pair.Value.Wrapper;
            Line($"private static {cs} {name}(global::{_options.Namespace}.JsonIn r)");
            Line("{");
            _indent++;
            Line($"var __w = new {cs}();");
            EmitFillWrapperValue("__w", wrapper, name);
            Line("return __w;");
            _indent--;
            Line("}");
            Line();
        }
    }

    private void EmitTypeHashSwitch(IEnumerable<TypeModel> targets)
    {
        var groups = new Dictionary<int, List<TypeModel>>();
        foreach (TypeModel dm in targets)
        {
            int h = NameHash(dm.FullName);
            if (!groups.TryGetValue(h, out List<TypeModel>? list)) groups[h] = list = new List<TypeModel>();
            list.Add(dm);
        }

        Line("switch (__t)");
        Line("{");
        _indent++;
        foreach (var pair in groups.OrderBy(static p => p.Key))
        {
            Line($"case {pair.Key}:");
            _indent++;
            foreach (TypeModel dm in pair.Value)
            {
                Line($"if (r.TypeIs({U8Literal(dm.FullName)})) return R_{dm.Key}_B(r);");
            }

            Line("break;");
            _indent--;
        }

        Line("default:");
        _indent++;
        Line("break;");
        _indent--;
        _indent--;
        Line("}");
    }

    private void EmitHooksAndPlans(IEnumerable<TypeModel> order)
    {
        var models = order.ToList();
        Line("static SaveJsonGenerated()");
        Line("{");
        _indent++;
        Line($"global::{_options.Namespace}.SaveJsonDynamic.SetHooks(TryWriteTypedHook, TryReadTypedHook);");
        Line($"global::{_options.Namespace}.SaveJsonDynamic.SetWireTypeResolver(ResolveGeneratedWireType);");
        Line("RegisterReflectivePlans();");
        _indent--;
        Line("}");
        Line();
        Line("private static global::System.Type? ResolveGeneratedWireType(string wire)");
        Line("{");
        _indent++;
        foreach (TypeModel model in models)
        {
            if (model.Reflective || model.IsAbstract) continue;
            Line($"if (wire == {Literal(model.FullName)}) return typeof({model.CsType});");
        }

        Line("return null;");
        _indent--;
        Line("}");
        Line();
        Line("private static bool TryWriteTypedHook(global::" + _options.Namespace + ".JsonOut w, object o)");
        Line("{");
        _indent++;
        Line("global::System.Type __t = o.GetType();");
        foreach (TypeModel model in models)
        {
            if (model.Reflective || model.IsAbstract) continue;
            Line($"if (__t == typeof({model.CsType})) {{ W_{model.Key}_B(w, ({model.CsType})o); return true; }}");
        }

        Line("return false;");
        _indent--;
        Line("}");
        Line();
        Line("private static bool TryReadTypedHook(global::" + _options.Namespace + ".JsonIn r, global::System.Type t, out object? value)");
        Line("{");
        _indent++;
        foreach (TypeModel model in models)
        {
            if (model.Reflective || model.IsAbstract) continue;
            Line($"if (t == typeof({model.CsType})) {{ value = R_{model.Key}_B(r); return true; }}");
        }

        Line("value = null; return false;");
        _indent--;
        Line("}");
        Line();
        Line("private static void RegisterReflectivePlans()");
        Line("{");
        _indent++;
        foreach (TypeModel model in models)
        {
            if (!model.Reflective) continue;
            Line($"global::{_options.Namespace}.SaveJsonDynamic.RegisterPlan(new global::{_options.Namespace}.SaveJsonTypePlan(");
            _indent++;
            Line($"{Literal(model.FullName)}, {Literal(model.ClrFullName)}, {Literal(model.AssemblyName)}, {BoolLiteral(model.IsValueType)},");
            Line("new global::" + _options.Namespace + ".SaveJsonMemberSpec[]");
            Line("{");
            _indent++;
            foreach (MemberModel m in model.Members)
            {
                Line($"new global::{_options.Namespace}.SaveJsonMemberSpec({Literal(m.Name)}, {BoolLiteral(m.IsField)}, {EmitTypeSpec(m.DeclaringType)}, {EmitTypeSpec(m.Type)}, {BoolLiteral(m.CanSet)}, {StringOrNull(m.ShouldSerialize)}),");
            }

            _indent--;
            Line("})");
            _indent--;
            Line(");");
        }

        _indent--;
        Line("}");
        Line();
    }

    private void EmitDynamicHelpers()
    {
        Line("private static void W_Dyn(global::" + _options.Namespace + ".JsonOut w, object? o)");
        Line("{");
        _indent++;
        Line($"global::{_options.Namespace}.SaveJsonDynamic.WriteDynamicValue(w, o);");
        _indent--;
        Line("}");
        Line();
        Line("private static object? R_Dyn(global::" + _options.Namespace + ".JsonIn r)");
        Line("{");
        _indent++;
        Line($"return global::{_options.Namespace}.SaveJsonDynamic.ReadDynamicValue(r);");
        _indent--;
        Line("}");
        Line();
    }

    private void EmitReadValueIntoLocal(KindInfo k, string name, string? owner)
    {
        switch (k.Kind)
        {
            case JsonKind.Collection:
                {
                    if (k.ArrayTarget)
                    {
                        Line($"{k.CsType} {name};");
                        Line($"if (r.TryNull()) {{ {name} = null; }}");
                        Line("else");
                        Line("{");
                        _indent++;
                        string list = "__nl_" + NextId();
                        Line($"var {list} = new global::System.Collections.Generic.List<{k.Elem!.CsType}>();");
                        Line("if (r.BeginArr()) { do {");
                        _indent++;
                        EmitReadCollectionItem(k.Elem!, list, owner, k);
                        _indent--;
                        Line("} while (r.NextItem()); }");
                        Line($"{name} = {list}.ToArray();");
                        _indent--;
                        Line("}");
                    }
                    else if (k.IsValueType)
                    {
                        Line($"{k.CsType} {name};");
                        if (k.HasDefaultCtor) { TrackWarmupType(k.CsType); Line($"{name} = new {k.CsType}();"); }
                        else if (k.NewCs is not null) { TrackWarmupType(k.NewCs); Line($"{name} = new {k.NewCs}();"); }
                        else Line($"{name} = default!;");
                        Line("if (!r.TryNull() && r.BeginArr()) { do {");
                        _indent++;
                        EmitReadCollectionItem(k.Elem!, name, owner, k);
                        _indent--;
                        Line("} while (r.NextItem()); }");
                    }
                    else
                    {
                        // Explicit JSON null stays null (must not materialize an empty container).
                        Line($"{k.CsType} {name};");
                        Line($"if (r.TryNull()) {{ {name} = null!; }}");
                        Line("else");
                        Line("{");
                        _indent++;
                        if (k.HasDefaultCtor) { TrackWarmupType(k.CsType); Line($"{name} = new {k.CsType}();"); }
                        else if (k.NewCs is not null) { TrackWarmupType(k.NewCs); Line($"{name} = new {k.NewCs}();"); }
                        else Line($"{name} = default!;");
                        Line("if (r.BeginArr()) { do {");
                        _indent++;
                        EmitReadCollectionItem(k.Elem!, name, owner, k);
                        _indent--;
                        Line("} while (r.NextItem()); }");
                        _indent--;
                        Line("}");
                    }
                }

                break;
            case JsonKind.Dictionary:
                {
                    bool valueType = k.IsValueType;
                    if (valueType)
                    {
                        if (k.HasDefaultCtor) TrackWarmupType(k.CsType);
                        string dictNew0 = k.HasDefaultCtor ? "new " + k.CsType + "()" : k.NewCs is not null ? "new " + k.NewCs + "()" : "default!";
                        if (k.NewCs is not null) TrackWarmupType(k.NewCs);
                        Line($"{k.CsType} {name} = {dictNew0};");
                        Line("if (!r.TryNull())");
                        Line("{");
                        _indent++;
                    }
                    else
                    {
                        Line($"{k.CsType} {name};");
                        Line($"if (r.TryNull()) {{ {name} = null!; }}");
                        Line("else");
                        Line("{");
                        _indent++;
                        if (k.HasDefaultCtor) TrackWarmupType(k.CsType);
                        string dictNew = k.HasDefaultCtor ? "new " + k.CsType + "()" : k.NewCs is not null ? "new " + k.NewCs + "()" : "default!";
                        if (k.NewCs is not null) TrackWarmupType(k.NewCs);
                        Line($"{name} = {dictNew};");
                    }

                    bool stringKey = k.Key!.Kind == JsonKind.String;
                    if (stringKey)
                    {
                        Line("if (r.TryBeginObj())");
                        Line("{");
                        _indent++;
                        string ek = "__ek_" + NextId();
                        Line($"string? {ek};");
                        Line($"while (({ek} = r.NextKey()) != null)");
                        Line("{");
                        _indent++;
                        EmitReadDictValueInto(k, name, ek, owner);
                        _indent--;
                        Line("}");
                        _indent--;
                        Line("}");
                    }
                    else
                    {
                        Line("if (r.BeginArr())");
                        Line("{");
                        _indent++;
                        Line("do");
                        Line("{");
                        _indent++;
                        Line("r.BeginArr();");
                        string dk = "__dk_" + NextId();
                        EmitReadValueIntoLocal(k.Key!, dk, owner);
                        Line("r.NextItem();");
                        EmitReadDictValueInto(k, name, dk, owner);
                        Line("r.EndArr();");
                        _indent--;
                        Line("} while (r.NextItem());");
                        _indent--;
                        Line("}");
                    }

                    _indent--;
                    Line("}");
                }

                break;
            default:
                Line($"var {name} = {ReadExpr(k)};");
                break;
        }
    }

    private void EmitAssign(string target, MemberModel m, string valueExpr)
    {
        if (m.CanSet)
        {
            Line($"{target} = {valueExpr};");
        }
        else if (m.IsField)
        {
            Line($"global::System.Runtime.CompilerServices.Unsafe.AsRef(in {target}) = {valueExpr};");
        }
        else
        {
            Line($"global::System.Runtime.CompilerServices.Unsafe.AsRef(in {target}) = {valueExpr};");
        }
    }

    private static string CastAdd(KindInfo elem, string collection, string item, KindInfo? collKind = null)
    {
        if (collKind is not null)
        {
            if (collKind.DirectAdd) return collection + ".Add(" + item + ")";
            if (collKind.FillMethod == "Enqueue") return collection + ".Enqueue(" + item + ")";
            if (collKind.FillMethod == "Push") return collection + ".Push(" + item + ")";
        }

        return $"((global::System.Collections.Generic.ICollection<{elem.CsType}>){collection}).Add({item})";
    }

    private void EmitReadDictValueInto(KindInfo k, string dict, string keyExpr, string? owner = null)
    {
        KindInfo val = k.Val!;
        bool complex = val.Kind is JsonKind.Collection or JsonKind.Dictionary;
        if (complex)
        {
            string name = "__dv_" + NextId();
            EmitReadValueIntoLocal(val, name, owner);
            // Explicit JSON null is stored as a null value; non-null nested containers are stored as read.
            Line($"{FillDictExpr(k, dict, keyExpr, name)};");
            return;
        }

        if (val.IsValueType || val.Kind == JsonKind.Enum)
        {
            Line($"var __dv_{NextId()} = {ReadExpr(val)};");
            Line(FillDictExpr(k, dict, keyExpr, "__dv_" + _lastId) + ";");
        }
        else if (val.Kind == JsonKind.String)
        {
            Line($"var __dv_{NextId()} = {ReadExpr(val)};");
            Line(FillDictExpr(k, dict, keyExpr, "__dv_" + _lastId) + ";");
        }
        else
        {
            // Reference-typed value: an explicit JSON null keeps the dictionary entry (null value).
            Line($"if (r.TryNull()) {{ {FillDictExpr(k, dict, keyExpr, "null!")}; }}");
            Line("else");
            Line("{");
            _indent++;
            Line($"var __dv_{NextId()} = {ReadExpr(val)};");
            Line("if (__dv_" + _lastId + " != null) { " + FillDictExpr(k, dict, keyExpr, "__dv_" + _lastId) + "; }");
            _indent--;
            Line("}");
        }
    }

    private static string FillDictExpr(KindInfo k, string dict, string key, string val)
    {
        return k.FillMethod == "Add" ? $"{dict}.Add({key}, {val})" : $"{dict}[{key}] = {val}";
    }

    private string ReadExpr(KindInfo k)
    {
        switch (k.Kind)
        {
            case JsonKind.String: return "r.ReadString()";
            case JsonKind.Dynamic: return "R_Dyn(r)";
            case JsonKind.Reflection: return k.IsValueType
                ? $"(({k.CsType})global::{_options.Namespace}.SaveJsonDynamic.ReadTypedValue(r, {EmitTypeSpec(k.Type)})!)"
                : $"global::{_options.Namespace}.SaveJsonDynamic.ReadTypedValue(r, {EmitTypeSpec(k.Type)})";
            case JsonKind.Bool: return "r.ReadBool()";
            case JsonKind.Int64: return $"({k.CsType})r.ReadInt64()";
            case JsonKind.UInt64: return $"({k.CsType})r.ReadUInt64()";
            case JsonKind.Single: return "r.ReadSingle()";
            case JsonKind.Double: return "r.ReadDouble()";
            case JsonKind.Decimal: return $"decimal.Parse(r.ReadString(), global::System.Globalization.CultureInfo.InvariantCulture)";
            case JsonKind.Char: return "r.ReadString()[0]";
            case JsonKind.Guid: return "r.ReadGuid()";
            case JsonKind.TimeSpan: return "global::System.TimeSpan.Parse(r.ReadString(), global::System.Globalization.CultureInfo.InvariantCulture)";
            case JsonKind.DateTime: return "global::System.DateTime.Parse(r.ReadString(), global::System.Globalization.CultureInfo.InvariantCulture, global::System.Globalization.DateTimeStyles.RoundtripKind)";
            case JsonKind.Enum: return EnumHelper(k);
            case JsonKind.Nullable: return $"r.TryNull() ? ({k.CsType})null : ({k.CsType}){ReadExpr(k.Inner!)}";
            case JsonKind.Struct:
                {
                    TypeModel sm = _scanner.StructModels[ScanFullNameOf(k.Type)];
                    if (sm.IsValueType) return $"R_{sm.Key}(r)";
                    return $"R_{sm.Key}(r)!";
                }

            case JsonKind.ScalarWrapper:
                return WrapperHelper(k);
            default:
                throw new InvalidOperationException("ReadExpr does not support kind " + k.Kind + " at " + _dbg + ".");
        }
    }

}

internal static class ProjectBuilder
{
    public static string WriteProject(SaveSerializationGenerationOptions options, string outputDir, string runtimeDir)
    {
        static string Esc(string? value) => System.Security.SecurityElement.Escape(value ?? string.Empty);
        var sb = new StringBuilder(2048);
        sb.Append("<Project Sdk=\"Microsoft.NET.Sdk\">\n\n  <PropertyGroup>\n");
        sb.Append("    <OutputType>Library</OutputType>\n");
        sb.Append("    <TargetFramework>").Append(Esc(options.TargetFramework)).Append("</TargetFramework>\n");
        sb.Append("    <LangVersion>latest</LangVersion>\n");
        sb.Append("    <Nullable>enable</Nullable>\n");
        sb.Append("    <ImplicitUsings>disable</ImplicitUsings>\n");
        sb.Append("    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>\n");
        sb.Append("    <Deterministic>true</Deterministic>\n");
        sb.Append("    <DebugType>none</DebugType>\n    <DebugSymbols>false</DebugSymbols>\n");
        sb.Append("    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n");
        sb.Append("    <NoWarn>CS0162;CS0168;CS0219;CS0414;CS0649;CS0612;CS0618;CS0672;CS0809</NoWarn>\n");
        sb.Append("    <AssemblyName>").Append(Esc(options.AssemblyName)).Append("</AssemblyName>\n");
        sb.Append("    <RootNamespace>").Append(Esc(options.Namespace)).Append("</RootNamespace>\n");
        sb.Append("    <Version>0.1.0</Version>\n    <AssemblyVersion>0.1.0.0</AssemblyVersion>\n    <Product>StardewMAPI-nx</Product>\n");
        sb.Append("  </PropertyGroup>\n\n  <ItemGroup>\n");
        sb.Append("    <Compile Include=\"").Append(SaveJsonGenerator.SourceFileName).Append("\" />\n");
        sb.Append("    <Compile Include=\"").Append(SaveJsonGenerator.RuntimeFolderName).Append("/JsonOut.cs\" />\n");
        sb.Append("    <Compile Include=\"").Append(SaveJsonGenerator.RuntimeFolderName).Append("/JsonIn.cs\" />\n");
        sb.Append("    <Compile Include=\"").Append(SaveJsonGenerator.RuntimeFolderName).Append("/SaveJsonCodec.cs\" />\n");
        sb.Append("    <Compile Include=\"").Append(SaveJsonGenerator.RuntimeFolderName).Append("/SaveJsonParallel.cs\" />\n");
        sb.Append("    <Compile Include=\"").Append(SaveJsonGenerator.RuntimeFolderName).Append("/SaveJsonDynamic.cs\" />\n");
        sb.Append("  </ItemGroup>\n\n  <ItemGroup>\n");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<string> { options.GameAssemblyPath };
        // Same load order as Scanner: game, reference directories (real framework assemblies), then mods.
        foreach (string rdir in options.ReferenceDirectories ?? [])
        {
            if (!string.IsNullOrWhiteSpace(rdir) && Directory.Exists(rdir))
            {
                // Game installs contain native DLLs (api-ms-win-*, vcruntime*, ...) that are not managed
                // references; skip anything Cecil cannot read as an assembly (also avoids MSB3246 warnings).
                candidates.AddRange(Directory.GetFiles(rdir, "*.dll").Where(IsManagedAssembly));
            }
        }

        candidates.AddRange(options.ModAssemblyPaths ?? []);

        foreach (string path in candidates)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            string full;
            try { full = Path.GetFullPath(path); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            // Deduplicate references by assembly simple name (the C# compiler cannot import two assemblies with the
            // same simple name at once), not by file name: modX/Helper.dll (assembly ModX) and modY/Helper.dll
            // (assembly ModY) are distinct references even though both files are called Helper.dll.
            string? include = ReadAssemblySimpleName(full);
            if (include is null) continue;
            if (include.StartsWith("System.", StringComparison.Ordinal) || include is "Mono.Cecil" or "SkiaSharp" or "netstandard" or "mscorlib") continue;
            if (!seen.Add(include)) continue;
            string rel = Path.GetRelativePath(outputDir, full).Replace('\\', '/');
            sb.Append("    <Reference Include=\"").Append(Esc(include)).Append("\">\n");
            sb.Append("      <HintPath>").Append(Esc(rel)).Append("</HintPath>\n");
            sb.Append("      <Private>false</Private>\n    </Reference>\n");
        }

        sb.Append("  </ItemGroup>\n</Project>\n");
        return sb.ToString();
    }

    private static string? ReadAssemblySimpleName(string path)
    {
        try
        {
            using AssemblyDefinition? assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true, ReadSymbols = false });
            return assembly?.Name.Name;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    internal static bool IsManagedAssembly(string path)
    {
        try
        {
            using AssemblyDefinition? assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true, ReadSymbols = false });
            return assembly is not null;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }
}
