using System.Globalization;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Internal;

internal sealed class ModScanSession
{
    private static readonly Version StubHarmonyVersion = new(2, 2, 2, 0);
    private static readonly Version SupportedSmapiVersion = new(4, 5, 2, 0);

    private readonly string _assemblyPath;
    private readonly AssemblyDefinition _assembly;
    private readonly ModuleDefinition _module;
    private readonly AnalyzerOptions _options;
    private readonly ModManifestInfo? _manifest;
    private readonly bool? _manifestEntryDllMatches;
    private readonly IReadOnlySet<string>? _modSetAssemblyNames;
    private readonly CancellationToken _cancellationToken;
    private readonly List<AnalysisIssue> _issues;
    private readonly List<ModTypeInfo> _modTypes = [];
    private readonly List<HarmonyPatchInfo> _harmonyPatches = [];
    private readonly List<DynamicHarmonyCall> _dynamicHarmonyCalls = [];
    private readonly List<ApiProxyRequest> _apiProxyRequests = [];
    private readonly List<PInvokeImport> _pInvokeImports = [];
    private readonly List<string> _referencedAssemblies = [];
    private readonly List<AssemblyNameReference> _assemblyReferences = [];
    private readonly Dictionary<string, UnsupportedApiUsage> _unsupportedApis = new(StringComparer.Ordinal);
    private readonly List<string> _modContentPngLoads = [];
    private readonly List<string> _modContentTmxLoads = [];
    private readonly List<string> _modContentUnsupportedImageLoads = [];
    private readonly HashSet<string> _unsupportedHarmonyFacadeMembers = new(StringComparer.Ordinal);

    private GetApiGenericResolver? _genericGetApiResolver;

    private string? _targetFrameworkAttribute;
    private string? _targetPlatformAttribute;
    private ModFolderInfo? _folderInfo;
    private ModKind _modKind = ModKind.Unknown;
    private bool _referencesSmapi;
    private bool _isSmapiMod;
    private bool _hasEntryMethod;
    private string? _entryType;
    private string? _entryMethod;

    private bool _usesReflectionEmit;
    private bool _referencesReflectionEmitTypes;
    private bool _usesDynamicMethod;
    private bool _usesTypeBuilder;
    private bool _usesAssemblyBuilder;
    private bool _usesContentPatcher;
    private bool _usesSpaceCore;
    private bool _usesPyTk;
    private bool _mentionsContentPatcher;
    private bool _mentionsSpaceCore;
    private bool _mentionsPyTk;
    private bool _usesAsync;
    private bool _usesThreads;
    private bool _usesFileIo;
    private bool _usesSocket;
    private bool _usesHttp;

    private bool _usesDynamicRuntime;
    private bool _usesDlrTypes;
    private bool _usesMonoMod;
    private bool _referencesSkiaSharp;
    private int _expressionCompileCount;
    private string? _expressionCompileFirst;
    private int _createDelegateCount;
    private string? _createDelegateFirst;
    private int _makeGenericMethodCount;
    private string? _makeGenericMethodFirst;
    private int _makeGenericTypeCount;
    private string? _makeGenericTypeFirst;

    public ModScanSession(
        string assemblyPath,
        AssemblyDefinition assembly,
        AnalyzerOptions options,
        ModManifestInfo? manifest,
        bool? manifestEntryDllMatches,
        IReadOnlySet<string>? modSetAssemblyNames,
        List<AnalysisIssue> issues,
        CancellationToken cancellationToken)
    {
        _assemblyPath = assemblyPath;
        _assembly = assembly;
        _module = assembly.MainModule;
        _options = options;
        _manifest = manifest;
        _manifestEntryDllMatches = manifestEntryDllMatches;
        _modSetAssemblyNames = modSetAssemblyNames;
        _issues = issues;
        _cancellationToken = cancellationToken;
    }

    public ModAnalysisReport Scan()
    {
        _cancellationToken.ThrowIfCancellationRequested();

        _targetFrameworkAttribute = ReadTargetFramework();
        _targetPlatformAttribute = ReadTargetPlatform();
        ScanAssemblyReferences();
        ScanReferenceMetadata();
        ScanTypes();
        ScanFolderContent();

        _harmonyPatches.AddRange(HarmonyScanner.Scan(_module, _cancellationToken));
        ApplyDynamicHarmonyResolution();
        FinalizeIssues();

        var sortedIssues = IssueOrdering.Sort(_issues);

        return new ModAnalysisReport
        {
            AssemblyPath = _assemblyPath,
            AssemblyName = _assembly.Name?.Name ?? Path.GetFileNameWithoutExtension(_assemblyPath),
            TargetFrameworkAttribute = _targetFrameworkAttribute,
            IsSmapiMod = _isSmapiMod,
            ReferencesSmapi = _referencesSmapi,
            ModTypes = [.. _modTypes.OrderBy(type => type.FullName, StringComparer.Ordinal)],
            HasEntryMethod = _hasEntryMethod,
            EntryType = _entryType,
            EntryMethod = _entryMethod,
            ReferencedAssemblies = [.. _referencedAssemblies
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)],
            HarmonyPatches = _harmonyPatches,
            DynamicHarmonyCalls = [.. _dynamicHarmonyCalls
                .OrderBy(call => call.CallerType, StringComparer.Ordinal)
                .ThenBy(call => call.CallerMethod, StringComparer.Ordinal)
                .ThenBy(call => call.IlOffset)
                .ThenBy(call => call.MethodName, StringComparer.Ordinal)],
            ApiProxyRequests = [.. _apiProxyRequests
                .OrderBy(request => request.Interface, StringComparer.Ordinal)
                .ThenBy(request => request.TargetUniqueId ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(request => request.CallerType ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(request => request.CallerMethod ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(request => request.IlOffset)],
            UsesReflectionEmit = _usesReflectionEmit,
            UsesReflectionEmitTypeReferences = _referencesReflectionEmitTypes,
            UsesDynamicMethod = _usesDynamicMethod,
            UsesTypeBuilder = _usesTypeBuilder,
            UsesAssemblyBuilder = _usesAssemblyBuilder,
            PInvokeImports = [.. _pInvokeImports
                .OrderBy(import => import.DeclaringType, StringComparer.Ordinal)
                .ThenBy(import => import.MethodName, StringComparer.Ordinal)
                .ThenBy(import => import.ModuleName, StringComparer.Ordinal)],
            UnsupportedApis = [.. _unsupportedApis.Values
                .OrderBy(usage => usage.Api, StringComparer.Ordinal)
                .ThenBy(usage => usage.Member, StringComparer.Ordinal)
                .ThenBy(usage => usage.UsedByType, StringComparer.Ordinal)
                .ThenBy(usage => usage.UsedByMethod, StringComparer.Ordinal)],
            UsesContentPatcher = _usesContentPatcher,
            UsesSpaceCore = _usesSpaceCore,
            UsesPyTK = _usesPyTk,
            UsesAsync = _usesAsync,
            UsesThreads = _usesThreads,
            UsesFileIo = _usesFileIo,
            UsesSocket = _usesSocket,
            UsesHttp = _usesHttp,
            CompatibilityLevel = ComputeCompatibility(),
            Kind = _modKind,
            Folder = _folderInfo,
            Issues = sortedIssues,
            Manifest = _manifest,
            ManifestEntryDllMatches = _manifestEntryDllMatches,
        };
    }

    private string? ReadTargetFramework()
    {
        foreach (var attribute in _assembly.CustomAttributes.Concat(_module.CustomAttributes))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!CecilHelpers.GetTypeFullName(attribute.AttributeType)
                    .Equals("System.Runtime.Versioning.TargetFrameworkAttribute", StringComparison.Ordinal))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Count > 0
                && attribute.ConstructorArguments[0].Value is string frameworkName)
            {
                return frameworkName;
            }
        }

        return null;
    }

    private string? ReadTargetPlatform()
    {
        foreach (var attribute in _assembly.CustomAttributes.Concat(_module.CustomAttributes))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!CecilHelpers.GetTypeFullName(attribute.AttributeType)
                    .Equals("System.Runtime.Versioning.TargetPlatformAttribute", StringComparison.Ordinal))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Count > 0
                && attribute.ConstructorArguments[0].Value is string platformName)
            {
                return platformName;
            }
        }

        return null;
    }

    private void ScanAssemblyReferences()
    {
        foreach (var reference in _module.AssemblyReferences)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var name = reference.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            _referencedAssemblies.Add(name);
            _assemblyReferences.Add(reference);

            if (ApiNameScanner.IsSmapiAssemblyName(name))
            {
                _referencesSmapi = true;
            }

            if (ApiNameScanner.ContainsContentPatcherMarker(name))
            {
                _usesContentPatcher = true;
            }

            if (ApiNameScanner.ContainsSpaceCoreMarker(name))
            {
                _usesSpaceCore = true;
            }

            if (ApiNameScanner.ContainsPyTkMarker(name))
            {
                _usesPyTk = true;
            }

            if (ApiNameScanner.IsReflectionEmitAssemblyName(name))
            {
                _referencesReflectionEmitTypes = true;
                if (ApiNameScanner.IsRuntimeReflectionEmitAssemblyName(name))
                {
                    _usesReflectionEmit = true;
                }
            }

            if (name.Equals("Microsoft.CSharp", StringComparison.OrdinalIgnoreCase))
            {
                _usesDynamicRuntime = true;
            }

            if (ApiNameScanner.IsMonoModAssemblyName(name))
            {
                _usesMonoMod = true;
            }

            if (ApiNameScanner.IsSkiaSharpAssemblyName(name))
            {
                _referencesSkiaSharp = true;
            }

            if (name.Equals("System.Net.Http", StringComparison.OrdinalIgnoreCase))
            {
                _usesHttp = true;
            }

            if (name.Equals("System.Net.Sockets", StringComparison.OrdinalIgnoreCase))
            {
                _usesSocket = true;
            }

            if (name.StartsWith("System.IO", StringComparison.OrdinalIgnoreCase))
            {
                _usesFileIo = true;
            }

            if (name.StartsWith("System.Threading", StringComparison.OrdinalIgnoreCase))
            {
                if (name.StartsWith("System.Threading.Tasks", StringComparison.OrdinalIgnoreCase))
                {
                    _usesAsync = true;
                }
                else
                {
                    _usesThreads = true;
                }
            }

            var match = ApiNameScanner.MatchAssembly(name);
            if (match is not null)
            {
                RecordUnsupportedApi(match.Value, name, null, null, IssueSeverity.Error);
            }
        }
    }

    private void ScanReferenceMetadata()
    {
        foreach (var typeReference in _module.GetTypeReferences())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            AnalyzeTypeReference(typeReference, null, null);
        }

        foreach (var memberReference in _module.GetMemberReferences())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            switch (memberReference)
            {
                case MethodReference method:
                    AnalyzeMemberReference(method, null, null, null);
                    break;
                case FieldReference field:
                    AnalyzeFieldReference(field, null, null);
                    break;
            }
        }
    }

    private void ScanTypes()
    {
        foreach (var type in CecilHelpers.EnumerateTypes(_module))
        {
            _cancellationToken.ThrowIfCancellationRequested();

            if (CecilHelpers.InheritsFromMod(type, _cancellationToken))
            {
                ScanModType(type);
            }

            foreach (var method in type.Methods)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                ScanMethodAttributes(method);

                if (method.IsPInvokeImpl)
                {
                    ScanPInvoke(type, method);
                }

                try
                {
                    if (!method.HasBody)
                    {
                        continue;
                    }

                    ScanMethodBody(type, method);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _issues.Add(new AnalysisIssue(
                        IssueSeverity.Warning,
                        "IL_SCAN_INCOMPLETE",
                        $"Could not scan IL of '{type.FullName}.{method.Name}': {ex.GetType().Name}: {ex.Message}",
                        "Report this mod to the analyzer maintainers; findings from the unscanned method may be missing.",
                        AnalysisGates.Input));
                }
            }
        }
    }

    private void ScanFolderContent()
    {
        var directory = Path.GetDirectoryName(_assemblyPath);
        var (info, issues) = FolderContentScanner.Scan(directory, _cancellationToken);
        _folderInfo = info;
        _issues.AddRange(issues);
    }

    private void ScanModType(TypeDefinition type)
    {
        var entryMethod = FindEntryMethod(type);
        var hasStaticConstructor = type.Methods.Any(method => method.IsConstructor && method.IsStatic);

        _modTypes.Add(new ModTypeInfo
        {
            FullName = type.FullName,
            Name = type.Name,
            BaseType = type.BaseType is null ? string.Empty : CecilHelpers.GetTypeFullName(type.BaseType),
            IsPublic = CecilHelpers.IsEffectivelyPublic(type),
            IsAbstract = type.IsAbstract,
            IsGeneric = IsGenericTypeDefinition(type),
            HasEntryMethod = entryMethod is not null,
            HasStaticConstructor = hasStaticConstructor,
            EntryMethodSignature = entryMethod?.FullName,
        });
    }

    private static bool IsGenericTypeDefinition(TypeDefinition type)
    {
        for (var current = type; current is not null; current = current.DeclaringType)
        {
            if (current.HasGenericParameters)
            {
                return true;
            }
        }

        return false;
    }

    private MethodDefinition? FindEntryMethod(TypeDefinition type)
    {
        foreach (var candidateType in CecilHelpers.EnumerateTypeHierarchy(type, _cancellationToken))
        {
            foreach (var method in candidateType.Methods)
            {
                if (IsEntryMethod(method))
                {
                    return method;
                }
            }
        }

        return null;
    }

    private static bool IsEntryMethod(MethodDefinition method)
    {
        if (!method.IsPublic
            || method.IsStatic
            || method.IsAbstract
            || method.IsConstructor
            || !method.Name.Equals("Entry", StringComparison.Ordinal)
            || method.Parameters.Count != 1
            || !CecilHelpers.GetTypeFullName(method.ReturnType).Equals("System.Void", StringComparison.Ordinal))
        {
            return false;
        }

        return IsModHelperType(method.Parameters[0].ParameterType);
    }

    private static bool IsModHelperType(TypeReference parameterType)
    {
        var fullName = CecilHelpers.GetTypeFullName(parameterType);
        if (fullName is "StardewModdingAPI.IModHelper" or "SwitchSMAPI.Framework.IModHelper")
        {
            return true;
        }

        var element = CecilHelpers.GetElementTypeReference(parameterType);
        return element.Name.Equals("IModHelper", StringComparison.Ordinal)
            && (element.Namespace.StartsWith("StardewModdingAPI", StringComparison.Ordinal)
                || element.Namespace.StartsWith("SwitchSMAPI", StringComparison.Ordinal));
    }

    private void ScanMethodAttributes(MethodDefinition method)
    {
        foreach (var attribute in method.CustomAttributes)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var attributeType = CecilHelpers.GetTypeFullName(attribute.AttributeType);
            if (attributeType is "System.Runtime.CompilerServices.AsyncStateMachineAttribute"
                or "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute")
            {
                _usesAsync = true;
            }
        }
    }

    private void ScanPInvoke(TypeDefinition type, MethodDefinition method)
    {
        var info = method.PInvokeInfo;
        if (info is null)
        {
            return;
        }

        var moduleName = info.Module?.Name ?? string.Empty;
        var entryPoint = string.IsNullOrWhiteSpace(info.EntryPoint) ? method.Name : info.EntryPoint;
        _pInvokeImports.Add(new PInvokeImport
        {
            MethodName = method.Name,
            DeclaringType = type.FullName,
            ModuleName = moduleName,
            EntryPoint = entryPoint,
        });

        var category = ApiNameScanner.ClassifyNativeLibrary(moduleName);
        if (category is not null)
        {
            var description = category switch
            {
                "DirectX" => "P/Invoke into a DirectX native library is not available on the Switch Vulkan target.",
                "Steamworks" => "P/Invoke into Steamworks is not available in a Switch homebrew build.",
                "Win32" => "P/Invoke into a Windows system library is not available on Switch.",
                "SkiaSharp" => "P/Invoke into SkiaSharp (libSkiaSharp) hits stubbed native imports on the Switch build and cannot decode images.",
                _ => "Native library is not available on Switch.",
            };
            var match = new UnsupportedApiMatch(category, "P/Invoke", description);
            RecordUnsupportedApi(match, $"{moduleName}!{entryPoint}", type.FullName, method.Name, IssueSeverity.Error, isNativeImport: true);
            return;
        }

        _issues.Add(new AnalysisIssue(
            IssueSeverity.Warning,
            "PINVOKE_IMPORT",
            $"Method '{type.FullName}.{method.Name}' P/Invokes native library '{moduleName}' (entry point '{entryPoint}'); verify a Switch/ARM64 build of that library is available.",
            "Provide an ARM64 Switch build of the native library and link it explicitly, or remove the P/Invoke; the pipeline does not ship arbitrary native libraries.",
            AnalysisGates.Native));
    }

    private void ScanMethodBody(TypeDefinition type, MethodDefinition method)
    {
        var instructions = method.Body.Instructions;
        for (var index = 0; index < instructions.Count; index++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var instruction = instructions[index];
            switch (instruction.Operand)
            {
                case string literal:
                    AnalyzeMarkerText(literal);
                    break;
                case MethodReference calledMethod:
                    if (calledMethod is GenericInstanceMethod generic
                        && ApiNameScanner.IsGetApiCall(generic))
                    {
                        RecordGetApiRequest(generic, instructions, index, type, method, instruction.Offset);
                    }

                    var elementMethod = calledMethod is GenericInstanceMethod instance
                        ? instance.ElementMethod
                        : calledMethod;
                    if (ApiNameScanner.IsModContentLoadCall(elementMethod))
                    {
                        RecordModContentLoad(instructions, index);
                    }

                    AnalyzeMemberReference(calledMethod, type.FullName, method.Name, instruction.Offset);
                    break;
                case FieldReference field:
                    AnalyzeFieldReference(field, type.FullName, method.Name);
                    break;
                case TypeReference typeReference:
                    AnalyzeTypeReference(typeReference, type.FullName, method.Name);
                    break;
            }
        }
    }

    private void RecordGetApiRequest(
        GenericInstanceMethod generic,
        IList<Instruction> instructions,
        int callIndex,
        TypeDefinition type,
        MethodDefinition method,
        int offset)
    {
        var interfaceType = generic.GenericArguments[0];
        var targetUniqueId = TryReadPrecedingString(instructions, callIndex);

        if (interfaceType is GenericParameter)
        {
            _genericGetApiResolver ??= new GetApiGenericResolver(_module);
            var candidates = _genericGetApiResolver.Resolve(interfaceType, _cancellationToken);
            if (candidates.Count > 0)
            {
                foreach (var candidate in candidates)
                {
                    RecordGetApiRequestForInterface(candidate, targetUniqueId, type, method, offset);
                }
            }

            // An open generic parameter with no closed instantiation in this module cannot be resolved here
            // (e.g. a helper library whose derived mod closes TApi in another assembly): defer instead of
            // recording an unresolved concrete request that falsely blocks the helper/mod.
            return;
        }

        RecordGetApiRequestForInterface(interfaceType, targetUniqueId, type, method, offset);
    }

    private void RecordGetApiRequestForInterface(
        TypeReference interfaceType,
        string? targetUniqueId,
        TypeDefinition type,
        MethodDefinition method,
        int offset)
    {
        var definition = CecilHelpers.TryResolve(interfaceType);
        var resolved = definition is not null;
        var isInterface = !resolved || definition!.IsInterface;
        var isPublic = resolved && isInterface && CecilHelpers.IsEffectivelyPublic(definition!);

        string? assemblyName = definition?.Module.Assembly?.Name.Name;
        if (assemblyName is null)
        {
            var element = interfaceType is GenericInstanceType genericInstance
                ? genericInstance.ElementType
                : interfaceType;
            assemblyName = element.Scope switch
            {
                AssemblyNameReference assemblyReference => assemblyReference.Name,
                ModuleDefinition module => module.Assembly?.Name.Name,
                _ => null,
            };
        }

        _apiProxyRequests.Add(new ApiProxyRequest
        {
            Interface = interfaceType.FullName,
            TargetUniqueId = targetUniqueId,
            CallerType = type.FullName,
            CallerMethod = method.Name,
            IlOffset = offset,
            InterfaceAssembly = assemblyName,
            Resolved = resolved,
            IsInterface = isInterface,
            IsPublic = isPublic,
        });
    }

    private void RecordModContentLoad(IList<Instruction> instructions, int callIndex)
    {
        var literal = TryReadPrecedingString(instructions, callIndex);
        if (string.IsNullOrWhiteSpace(literal))
        {
            return;
        }

        var path = literal.Trim();
        var extension = Path.GetExtension(path);
        if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            if (!_modContentPngLoads.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                _modContentPngLoads.Add(path);
            }
        }
        else if (extension.Equals(".tmx", StringComparison.OrdinalIgnoreCase))
        {
            if (!_modContentTmxLoads.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                _modContentTmxLoads.Add(path);
            }
        }
        else if (extension.ToLowerInvariant() is ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".ico")
        {
            if (!_modContentUnsupportedImageLoads.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                _modContentUnsupportedImageLoads.Add(path);
            }
        }
    }

    private static string? TryReadPrecedingString(IList<Instruction> instructions, int callIndex)
    {
        for (var i = callIndex - 1; i >= 0 && i >= callIndex - 8; i--)
        {
            var instruction = instructions[i];
            switch (instruction.OpCode.Code)
            {
                case Code.Nop:
                case Code.Dup:
                    continue;
                case Code.Ldstr:
                    return instruction.Operand as string;
                case Code.Ldsfld:
                    return instruction.Operand is FieldReference field ? TryGetFieldString(field) : null;
                default:
                    return null;
            }
        }

        return null;
    }

    private static string? TryGetFieldString(FieldReference field)
    {
        try
        {
            var definition = field.Resolve();
            if (definition is null)
            {
                return null;
            }

            if (definition.HasConstant && definition.Constant is string literal)
            {
                return literal;
            }

            if (!definition.IsStatic || !definition.IsInitOnly || definition.DeclaringType is not TypeDefinition declaringType)
            {
                return null;
            }

            foreach (var method in declaringType.Methods)
            {
                if (!method.Name.Equals(".cctor", StringComparison.Ordinal) || !method.HasBody)
                {
                    continue;
                }

                var instructions = method.Body.Instructions;
                for (var i = 1; i < instructions.Count; i++)
                {
                    if (instructions[i].OpCode.Code != Code.Stsfld
                        || instructions[i].Operand is not FieldReference stored
                        || stored.FullName != definition.FullName)
                    {
                        continue;
                    }

                    for (var j = i - 1; j >= 0 && j >= i - 3; j--)
                    {
                        if (instructions[j].OpCode.Code == Code.Ldstr)
                        {
                            return instructions[j].Operand as string;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }

        return null;
    }

    private void AnalyzeTypeReference(TypeReference type, string? usedByType, string? usedByMethod)
    {
        var fullName = CecilHelpers.GetTypeFullName(type);
        AnalyzeTypeName(fullName, usedByType, usedByMethod, fullName);
    }

    private void AnalyzeFieldReference(FieldReference field, string? usedByType, string? usedByMethod)
    {
        if (field.DeclaringType is null)
        {
            return;
        }

        var declaringType = CecilHelpers.GetTypeFullName(field.DeclaringType);
        AnalyzeTypeName(declaringType, usedByType, usedByMethod, $"{declaringType}.{field.Name}");
    }

    private void AnalyzeMemberReference(MethodReference method, string? callerType, string? callerMethod, int? offset)
    {
        var declaringFullName = method.DeclaringType is null
            ? string.Empty
            : CecilHelpers.GetTypeFullName(method.DeclaringType);

        if (declaringFullName.Length > 0)
        {
            AnalyzeTypeName(declaringFullName, callerType, callerMethod, $"{declaringFullName}.{method.Name}");
        }

        if (ApiNameScanner.IsRuntimeReflectionEmitCall(method))
        {
            _usesReflectionEmit = true;
            _referencesReflectionEmitTypes = true;
        }

        if (ApiNameScanner.ContainsContentPatcherMarker(method.Name))
        {
            _mentionsContentPatcher = true;
        }

        if (ApiNameScanner.ContainsSpaceCoreMarker(method.Name))
        {
            _mentionsSpaceCore = true;
        }

        if (ApiNameScanner.ContainsPyTkMarker(method.Name))
        {
            _mentionsPyTk = true;
        }

        if (ApiNameScanner.IsProcessStartCall(method))
        {
            var match = new UnsupportedApiMatch(
                "Process.Start",
                "System.Diagnostics",
                "Starting external processes is a harmless no-op on Switch: the patched System.Diagnostics.Process BCL shim returns false/null instead of throwing, so optional desktop features do nothing but the mod still loads.");
            var member = declaringFullName.Length > 0 ? $"{declaringFullName}.{method.Name}" : method.Name;
            RecordUnsupportedApi(match, member, callerType, callerMethod, IssueSeverity.Info);
        }

        if (callerType is not null && offset.HasValue)
        {
            var site = $"{callerType}.{callerMethod ?? "?"} @ IL_{offset.Value:X4}";
            if (ApiNameScanner.IsExpressionCompileCall(method))
            {
                _expressionCompileCount++;
                _expressionCompileFirst ??= site;
            }

            if (ApiNameScanner.IsCreateDelegateCall(method))
            {
                _createDelegateCount++;
                _createDelegateFirst ??= site;
            }

            if (ApiNameScanner.IsMakeGenericMethodCall(method))
            {
                _makeGenericMethodCount++;
                _makeGenericMethodFirst ??= site;
            }

            if (ApiNameScanner.IsMakeGenericTypeCall(method))
            {
                _makeGenericTypeCount++;
                _makeGenericTypeFirst ??= site;
            }

            if (ApiNameScanner.IsUnsupportedHarmonyFacadeMember(method))
            {
                _unsupportedHarmonyFacadeMembers.Add(method.Name);
            }
        }

        if (callerType is not null
            && offset.HasValue
            && ApiNameScanner.IsHarmonyDynamicPatchCall(method))
        {
            _dynamicHarmonyCalls.Add(new DynamicHarmonyCall
            {
                DeclaringType = declaringFullName,
                MethodName = method.Name,
                Signature = method.FullName,
                CallerType = callerType,
                CallerMethod = callerMethod ?? string.Empty,
                IlOffset = offset.Value,
            });
        }
    }

    private void AnalyzeTypeName(string fullName, string? usedByType, string? usedByMethod, string memberDisplay)
    {
        if (string.IsNullOrEmpty(fullName))
        {
            return;
        }

        if (ApiNameScanner.IsSmapiTypeName(fullName))
        {
            _referencesSmapi = true;
        }

        if (ApiNameScanner.ContainsContentPatcherMarker(fullName))
        {
            _usesContentPatcher = true;
        }

        if (ApiNameScanner.ContainsSpaceCoreMarker(fullName))
        {
            _usesSpaceCore = true;
        }

        if (ApiNameScanner.ContainsPyTkMarker(fullName))
        {
            _usesPyTk = true;
        }

        if (ApiNameScanner.IsAsyncTypeName(fullName))
        {
            _usesAsync = true;
        }

        if (ApiNameScanner.IsThreadTypeName(fullName))
        {
            _usesThreads = true;
        }

        if (ApiNameScanner.IsFileIoTypeName(fullName))
        {
            _usesFileIo = true;
        }

        if (ApiNameScanner.IsSocketTypeName(fullName))
        {
            _usesSocket = true;
        }

        if (ApiNameScanner.IsHttpTypeName(fullName))
        {
            _usesHttp = true;
        }

        if (ApiNameScanner.IsDynamicRuntimeTypeName(fullName))
        {
            _usesDynamicRuntime = true;
        }

        if (ApiNameScanner.IsDlrTypeName(fullName))
        {
            _usesDlrTypes = true;
        }

        if (ApiNameScanner.IsSkiaSharpTypeName(fullName))
        {
            _referencesSkiaSharp = true;
        }

        if (ApiNameScanner.IsDynamicMethodTypeName(fullName))
        {
            _usesDynamicMethod = true;
            _usesReflectionEmit = true;
            _referencesReflectionEmitTypes = true;
        }

        if (ApiNameScanner.IsTypeBuilderTypeName(fullName))
        {
            _usesTypeBuilder = true;
            _usesReflectionEmit = true;
            _referencesReflectionEmitTypes = true;
        }

        if (ApiNameScanner.IsAssemblyBuilderTypeName(fullName))
        {
            _usesAssemblyBuilder = true;
            _usesReflectionEmit = true;
            _referencesReflectionEmitTypes = true;
        }

        if (ApiNameScanner.IsReflectionEmitTypeName(fullName))
        {
            _referencesReflectionEmitTypes = true;
            if (ApiNameScanner.IsRuntimeReflectionEmitTypeName(fullName))
            {
                _usesReflectionEmit = true;
            }
        }

        var match = ApiNameScanner.MatchType(fullName);
        if (match is not null)
        {
            RecordUnsupportedApi(match.Value, memberDisplay, usedByType, usedByMethod, IssueSeverity.Error);
        }
    }

    private void AnalyzeMarkerText(string value)
    {
        // A bare string literal mentioning Content Patcher/SpaceCore/PyTK (log message, translation note,
        // README-like text) is not a dependency: keep it as an informational hint and reserve the warning
        // USES_* issues for assembly/type/member references and manifest dependencies.
        if (ApiNameScanner.ContainsContentPatcherMarker(value))
        {
            _mentionsContentPatcher = true;
        }

        if (ApiNameScanner.ContainsSpaceCoreMarker(value))
        {
            _mentionsSpaceCore = true;
        }

        if (ApiNameScanner.ContainsPyTkMarker(value))
        {
            _mentionsPyTk = true;
        }
    }

    private void RecordUnsupportedApi(
        UnsupportedApiMatch match,
        string member,
        string? usedByType,
        string? usedByMethod,
        IssueSeverity severity,
        bool isNativeImport = false)
    {
        var key = match.Api;
        if (_unsupportedApis.TryGetValue(key, out var existing))
        {
            if (existing.UsedByType is null && existing.UsedByMethod is null && (usedByType is not null || usedByMethod is not null))
            {
                _unsupportedApis[key] = existing with
                {
                    Member = string.IsNullOrWhiteSpace(member) ? existing.Member : member,
                    UsedByType = usedByType ?? existing.UsedByType,
                    UsedByMethod = usedByMethod ?? existing.UsedByMethod,
                    IsNativeImport = existing.IsNativeImport || isNativeImport,
                };
            }
            else if (string.IsNullOrWhiteSpace(existing.Member) && !string.IsNullOrWhiteSpace(member))
            {
                _unsupportedApis[key] = existing with { Member = member };
            }
            else if (isNativeImport && !existing.IsNativeImport)
            {
                _unsupportedApis[key] = existing with { IsNativeImport = true };
            }

            return;
        }

        _unsupportedApis[key] = new UnsupportedApiUsage
        {
            Api = match.Api,
            Category = match.Category,
            Member = string.IsNullOrWhiteSpace(member) ? null : member,
            UsedByType = usedByType,
            UsedByMethod = usedByMethod,
            Description = match.Description,
            Severity = severity,
            IsNativeImport = isNativeImport,
        };
    }

    private void FinalizeIssues()
    {
        // SMAPI selects mod entry types with DefinedTypes.Where(type => typeof(Mod).IsAssignableFrom(type) && !type.IsAbstract)
        // (Framework/SCore.cs::TryLoadModEntry): visibility is irrelevant, open generic types are not
        // instantiable, and an abstract Mod subclass is not an entry type.
        var concreteModTypes = _modTypes
            .Where(type => !type.IsAbstract && !type.IsGeneric)
            .ToList();

        _isSmapiMod = _modTypes.Count > 0;
        _hasEntryMethod = _modTypes.Any(type => type.HasEntryMethod);
        _modKind = _modTypes.Count > 0 ? ModKind.SmapiCodeMod : ModKind.NonModAssembly;

        var entryCandidate = concreteModTypes.FirstOrDefault(type => type.HasEntryMethod)
            ?? concreteModTypes.FirstOrDefault()
            ?? _modTypes.FirstOrDefault(type => type.HasEntryMethod)
            ?? _modTypes.FirstOrDefault();
        _entryType = entryCandidate?.FullName;
        _entryMethod = entryCandidate?.EntryMethodSignature
            ?? _modTypes.FirstOrDefault(type => type.HasEntryMethod)?.EntryMethodSignature;

        if (_modTypes.Count == 0)
        {
            if (_referencesSmapi)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "NO_MOD_TYPE",
                    "Assembly references SMAPI but defines no subclass of StardewModdingAPI.Mod or SwitchSMAPI.Framework.Mod; it cannot be loaded as a mod entry DLL.",
                    "Reference SMAPI and define a concrete class deriving from StardewModdingAPI.Mod with an Entry method (or provide manifest ContentPackFor for a content pack).",
                    AnalysisGates.ModEntry);
            }
            else
            {
                AddIssue(
                    IssueSeverity.Warning,
                    "NOT_SMAPI_MOD",
                    "Assembly does not reference SMAPI and defines no Mod subclass; it is probably a library or non-mod assembly.",
                    "Only SMAPI Mod assemblies or content packs are baked; this assembly is ignored by the mod catalog generator.",
                    AnalysisGates.ModEntry);
            }
        }
        else
        {
            if (concreteModTypes.Count == 0)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "NO_MOD_TYPE",
                    "Assembly defines Mod subclass(es) but no concrete (non-abstract, non-generic) Mod class; SMAPI requires exactly one concrete Mod entry class (visibility is ignored).",
                    "Make the Mod entry class non-abstract and non-generic.",
                    AnalysisGates.ModEntry);
            }
            else if (concreteModTypes.Count > 1)
            {
                var names = string.Join(", ", concreteModTypes.Select(type => type.FullName));
                AddIssue(
                    IssueSeverity.Error,
                    "MULTIPLE_MOD_TYPES",
                    $"Assembly defines {concreteModTypes.Count} concrete Mod subclasses ({names}); SMAPI requires exactly one Mod entry class (visibility is ignored).",
                    "Keep exactly one concrete Mod subclass.",
                    AnalysisGates.ModEntry);
            }

            if (!_hasEntryMethod)
            {
                AddIssue(
                    IssueSeverity.Warning,
                    "NO_ENTRY_METHOD",
                    "No Mod subclass implements public void Entry(IModHelper helper).",
                    "Implement public override void Entry(IModHelper helper) so SMAPI can initialize the mod.",
                    AnalysisGates.ModEntry);
            }
        }

        EvaluateHarmonyPatches();
        EvaluateReflectionAndDlr();
        EvaluateDynamicHarmonyCalls();
        EvaluateUnsupportedApis();
        EvaluateDependencies();
        EvaluateFrameworkAndManifest();
        EvaluateApiProxyRequests();
        EvaluateModContentLoads();

        if (_usesContentPatcher)
        {
            AddIssue(
                IssueSeverity.Warning,
                "USES_CONTENT_PATCHER",
                "Assembly references, type names, or strings mention Content Patcher; runtime content patching is not available in the offline AOT build.",
                "Remove the Content Patcher integration or pre-bake its effects; Content Patcher itself is not supported by the no-JIT runtime.",
                AnalysisGates.Content);
        }

        if (_usesSpaceCore)
        {
            AddIssue(
                IssueSeverity.Warning,
                "USES_SPACECORE",
                "Assembly references, type names, or strings mention SpaceCore; SpaceCore is not part of the Switch-SMAPI runtime and must be ported or removed.",
                "Remove the SpaceCore dependency or port the required behavior into the mod.",
                AnalysisGates.Content);
        }

        if (_usesPyTk)
        {
            AddIssue(
                IssueSeverity.Warning,
                "USES_PYTK",
                "Assembly references, type names, or strings mention PyTK; PyTK relies on runtime patching and is not compatible with the offline AOT build.",
                "Remove the PyTK dependency or port the required behavior into the mod.",
                AnalysisGates.Content);
        }

        if (!_options.IncludeInformationalIssues)
        {
            if (_mentionsContentPatcher && !_usesContentPatcher)
            {
                // Keep the gate/finding unchanged for pure text mentions; only the real USES_* warning is suppressed.
            }

            return;
        }

        if (_mentionsContentPatcher && !_usesContentPatcher)
        {
            AddIssue(
                IssueSeverity.Info,
                "TEXT_MENTIONS_CONTENT_PATCHER",
                "A string literal or method name mentions Content Patcher, but no assembly/type/member reference was found; treating as explanatory text, not a dependency.",
                "No change needed; ignore unless the mod actually integrates with Content Patcher.",
                AnalysisGates.Content);
        }

        if (_mentionsSpaceCore && !_usesSpaceCore)
        {
            AddIssue(
                IssueSeverity.Info,
                "TEXT_MENTIONS_SPACECORE",
                "A string literal or method name mentions SpaceCore, but no assembly/type/member reference was found; treating as explanatory text, not a dependency.",
                "No change needed; ignore unless the mod actually integrates with SpaceCore.",
                AnalysisGates.Content);
        }

        if (_mentionsPyTk && !_usesPyTk)
        {
            AddIssue(
                IssueSeverity.Info,
                "TEXT_MENTIONS_PYTK",
                "A string literal or method name mentions PyTK, but no assembly/type/member reference was found; treating as explanatory text, not a dependency.",
                "No change needed; ignore unless the mod actually integrates with PyTK.",
                AnalysisGates.Content);
        }

        foreach (var request in _apiProxyRequests.Where(request => request.ProxySupported))
        {
            var site = $"{request.CallerType}.{request.CallerMethod}";
            AddIssue(
                IssueSeverity.Info,
                "API_PROXY_REQUEST",
                $"GetApi<{request.Interface}>('{request.TargetUniqueId ?? "?"}') in {site} at IL_{request.IlOffset:X4} requests a public interface from '{request.InterfaceAssembly ?? "?"}'; a baked proxy can be generated.",
                "Handled automatically by StardewMAPI.Nx.Proxies/Baking (--api-proxies); when the provider mod is absent GetApi<T> returns null at runtime.",
                AnalysisGates.ApiProxy);
        }

        if (_expressionCompileCount > 0)
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_EXPRESSION_COMPILE",
                $"Calls Expression.Compile/CompileToMethod {_expressionCompileCount} time(s) (first at {_expressionCompileFirst}); mono-nx has no JIT, so System.Linq.Expressions falls back to the managed interpreter (works for common shapes, slower, not guaranteed for every expression shape).",
                "Prefer static code; keep compiled expressions small/simple if the interpreter fallback is needed.",
                AnalysisGates.DynamicCode);
        }

        foreach (var modType in _modTypes.Where(type => type.HasStaticConstructor))
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_STATIC_CONSTRUCTOR",
                $"Mod type '{modType.FullName}' has a static constructor (.cctor); it runs when the type is first accessed.",
                "Keep static constructors deterministic and free of AOT-unsafe reflection/dynamic code.",
                AnalysisGates.Runtime);
        }

        if (_usesAsync)
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_ASYNC",
                "Uses async/Task APIs; Mono AOT requires metadata and generic instantiation coverage for async state machines.",
                "Verify the mod's async paths under mono-nx AOT; prefer simple Task flows already exercised by the pipeline.",
                AnalysisGates.Runtime);
        }

        if (_usesThreads)
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_THREADS",
                "Uses threading APIs; verify Mono AOT thread support and Switch scheduling.",
                "Test thread usage on hardware; avoid blocking the main thread.",
                AnalysisGates.Runtime);
        }

        if (_usesFileIo)
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_FILE_IO",
                "Uses System.IO APIs; Switch file paths must be redirected to the SD card or emulated paths.",
                "Resolve files through SMAPI helpers (Helper.Data, ModContent, config) rather than hard-coded desktop paths.",
                AnalysisGates.Runtime);
        }

        if (_usesSocket)
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_SOCKET",
                "Uses socket or websocket APIs; Switch homebrew network access may be restricted.",
                "Verify network access on hardware or make the feature optional/offline.",
                AnalysisGates.Runtime);
        }

        if (_usesHttp)
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_HTTP",
                "Uses HTTP APIs; Switch homebrew network access may be restricted.",
                "Verify network access on hardware or make the feature optional/offline.",
                AnalysisGates.Runtime);
        }
    }

    private static readonly HashSet<string> SupportedHarmonyMethodTypes = new(StringComparer.Ordinal)
    {
        "Normal",
        "Getter",
        "Setter",
        "Constructor",
        "StaticConstructor",
    };

    private void EvaluateHarmonyPatches()
    {
        foreach (var patch in _harmonyPatches)
        {
            var site = $"{patch.PatchType}.{patch.PatchMethod}";
            var target = patch.TargetType is null
                ? "(unknown target)"
                : $"{patch.TargetType}.{patch.TargetMethod ?? "?"}";

            if (!SupportedHarmonyMethodTypes.Contains(patch.TargetMethodType))
            {
                AddIssue(
                    IssueSeverity.Error,
                    "HARMONY_METHOD_TYPE_UNSUPPORTED",
                    $"Harmony {patch.Kind} patch '{site}' -> '{target}' uses Harmony MethodType '{patch.TargetMethodType}', which the offline Patcher does not support (only Normal, Getter, Setter, Constructor and StaticConstructor are supported).",
                    "Target a regular method/constructor (Normal/Getter/Setter/Constructor/StaticConstructor) or convert the patch to a supported prefix/postfix/finalizer instead of Enumerator/Async.",
                    AnalysisGates.Harmony);
                continue;
            }

            if (patch.Kind == HarmonyPatchKind.Transpiler)
            {
                AddIssue(
                    IssueSeverity.Info,
                    "HARMONY_TRANSPILER_UNSUPPORTED",
                    $"Harmony transpiler patch '{site}' -> '{target}' is executed offline at build time by StardewMAPI.Nx.TranspilerHost (enabled by default in stage_patch/stage_bake when the .NET 8 runtime is present); no runtime transpilation is needed.",
                    "No change needed with the default transpiler-enabled build; ensure the transpiler host is built/provisioned or convert the patch to a prefix/postfix if transpilers are explicitly disabled.",
                    AnalysisGates.Harmony);
                continue;
            }

            if (patch.Kind == HarmonyPatchKind.ReversePatch)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "HARMONY_REVERSE_PATCH_UNSUPPORTED",
                    $"Harmony reverse patch '{site}' -> '{target}' is not supported: reverse patching requires dynamic IL generation and is a logged no-op returning null in the no-JIT facade.",
                    "Replace the reverse patch with a direct call or a manually copied implementation.",
                    AnalysisGates.Harmony);
                continue;
            }

            if (!patch.IsStatic)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "HARMONY_INSTANCE_PATCH_UNSUPPORTED",
                    $"Harmony {patch.Kind} patch '{site}' -> '{target}' is an instance method; the offline Patcher only emits calls to static patch methods.",
                    "Make the patch method static; use __instance and ___field for instance state.",
                    AnalysisGates.Harmony);
            }

            if (patch.IsGeneric)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "HARMONY_GENERIC_PATCH_UNSUPPORTED",
                    $"Harmony {patch.Kind} patch '{site}' -> '{target}' is generic or declared on a generic type; generic patch methods/types are not supported by the offline Patcher.",
                    "Move the patch to a non-generic class/method.",
                    AnalysisGates.Harmony);
            }

            if (patch.ReturnType is not null && !IsSupportedPatchReturnType(patch))
            {
                AddIssue(
                    IssueSeverity.Error,
                    "HARMONY_PATCH_RETURN_TYPE_UNSUPPORTED",
                    $"Harmony {patch.Kind} patch '{site}' -> '{target}' returns '{patch.ReturnType}', which the offline Patcher does not support for this patch kind.",
                    SupportedPatchReturnRecommendation(patch.Kind),
                    AnalysisGates.Harmony);
            }

            var unsupportedArguments = patch.ParameterNames
                .Where(name => IsUnsupportedHarmonyArgument(name, patch.Kind))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (unsupportedArguments.Count > 0)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "HARMONY_PATCH_ARGUMENT_UNSUPPORTED",
                    $"Harmony {patch.Kind} patch '{site}' -> '{target}' uses unsupported special argument(s): {string.Join(", ", unsupportedArguments)}. The offline Patcher supports __instance, __result, __state, __exception (finalizers), __args, __runOriginal, __originalMethod, __0..__N and ___field/___N.",
                    "Use only supported Harmony arguments or compute the value inside the patch.",
                    AnalysisGates.Harmony);
            }

            if (patch.TargetType is null)
            {
                AddIssue(
                    IssueSeverity.Warning,
                    "HARMONY_PATCH_TARGET_UNKNOWN",
                    $"Harmony {patch.Kind} patch '{site}' has no [HarmonyPatch] target type metadata.",
                    "Add [HarmonyPatch(typeof(TargetType), nameof(TargetType.Method))] so the offline Patcher can resolve the target.",
                    AnalysisGates.Harmony);
            }
        }

        foreach (var member in _unsupportedHarmonyFacadeMembers.OrderBy(name => name, StringComparer.Ordinal))
        {
            AddIssue(
                IssueSeverity.Error,
                "HARMONY_FACADE_MEMBER_UNSUPPORTED",
                $"Calls HarmonyLib.AccessTools.{member}, which is not implemented by the no-JIT 0Harmony stub facade (it requires dynamic delegate or field-ref generation).",
                "Use reflection FieldInfo.GetValue/SetValue, Traverse, or a plain delegate instead.",
                AnalysisGates.Harmony);
        }
    }

    private static bool IsSupportedPatchReturnType(HarmonyPatchInfo patch)
    {
        switch (patch.Kind)
        {
            case HarmonyPatchKind.Prefix:
                return patch.ReturnType is "System.Void" or "System.Boolean";
            case HarmonyPatchKind.Postfix:
                return patch.ReturnType == "System.Void" ||
                       (patch.ReturnType is not null &&
                        patch.ParameterTypes.Count > 0 &&
                        string.Equals(patch.ParameterTypes[0], patch.ReturnType, StringComparison.Ordinal));
            case HarmonyPatchKind.Finalizer:
                return patch.ReturnType is "System.Void" or "System.Exception";
            default:
                return true;
        }
    }

    private static string SupportedPatchReturnRecommendation(HarmonyPatchKind kind) => kind switch
    {
        HarmonyPatchKind.Prefix => "Return void (always run the original) or bool (false skips the original).",
        HarmonyPatchKind.Postfix => "Return void, or return the value of a first parameter whose type equals the return type (pass-through postfix).",
        HarmonyPatchKind.Finalizer => "Return void (swallow) or System.Exception (null suppresses, non-null replaces).",
        _ => "Use a supported patch return type.",
    };

    private static bool IsUnsupportedHarmonyArgument(string name, HarmonyPatchKind kind)
    {
        if (string.IsNullOrEmpty(name) || !name.StartsWith("__", StringComparison.Ordinal))
        {
            return false;
        }

        if (name.StartsWith("___", StringComparison.Ordinal))
        {
            return false;
        }

        switch (name)
        {
            case "__instance":
            case "__result":
            case "__state":
            case "__args":
            case "__runOriginal":
            case "__originalMethod":
                return false;
            case "__exception":
                return kind != HarmonyPatchKind.Finalizer;
        }

        if (name.Length > 2)
        {
            var allDigits = true;
            for (var i = 2; i < name.Length; i++)
            {
                if (name[i] is < '0' or > '9')
                {
                    allDigits = false;
                    break;
                }
            }

            if (allDigits)
            {
                return false;
            }
        }

        return true;
    }

    private void EvaluateReflectionAndDlr()
    {
        var usesDynamicTypeBuilders = _usesTypeBuilder || _usesAssemblyBuilder;
        if (_usesReflectionEmit && (usesDynamicTypeBuilders || !_usesDynamicMethod))
        {
            var specifics = new List<string>();
            if (_usesDynamicMethod)
            {
                specifics.Add("DynamicMethod");
            }

            if (_usesTypeBuilder)
            {
                specifics.Add("TypeBuilder");
            }

            if (_usesAssemblyBuilder)
            {
                specifics.Add("AssemblyBuilder");
            }

            var suffix = specifics.Count > 0 ? $" ({string.Join(", ", specifics)})" : string.Empty;
            var message = usesDynamicTypeBuilders
                ? $"Uses Reflection.Emit runtime type generation{suffix}; Mono AOT without JIT cannot compile runtime-defined types, and the build-time aot-jit-shim pass only rewrites DynamicMethod/Expression.Compile."
                : $"Uses Reflection.Emit dynamic code generation{suffix}; Mono AOT without JIT cannot compile runtime-generated code.";
            AddIssue(
                IssueSeverity.Error,
                "DYNAMIC_CODE",
                message,
                "Remove TypeBuilder/AssemblyBuilder/dynamic IL generation at runtime, or move the generated proxy/patch types offline into the build pipeline.",
                AnalysisGates.DynamicCode);
        }
        else if (_usesDynamicMethod)
        {
            AddIssue(
                IssueSeverity.Info,
                "DYNAMIC_CODE",
                "Uses DynamicMethod/ILGenerator (System.Reflection.Emit.Lightweight); the build pipeline's GamePatcher aot-jit-shim pass rewrites DynamicMethod/ILGenerator and Expression.Compile to the AOT-safe StardewMAPI.Nx.JitShim interpreter, so no runtime JIT is needed.",
                "No action needed for common DynamicMethod shapes; keep emitted IL within the interpreter subset (unsupported shapes are reported at build time).",
                AnalysisGates.DynamicCode);
        }
        else if (_referencesReflectionEmitTypes)
        {
            AddIssue(
                IssueSeverity.Warning,
                "DYNAMIC_CODE_ILGENERATION_ONLY",
                "References System.Reflection.Emit.ILGeneration/Primitives metadata types (OpCode/ILGenerator/Label) but no runtime IL generation (DynamicMethod/TypeBuilder/AssemblyBuilder/ILGenerator.Emit) was found; this is typical of Harmony transpiler bodies and only needs the M3 0Harmony stub surface (CodeInstruction/CodeMatcher/Transpilers) to link in the AOT build.",
                "No runtime emit rewrite is needed; ensure the transpiler mod links against the extended 0Harmony facade (M3) before baking.",
                AnalysisGates.DynamicCode);
        }

        if (_usesDynamicRuntime)
        {
            AddIssue(
                IssueSeverity.Error,
                "DYNAMIC_DLR_UNSUPPORTED",
                "Uses C# dynamic / the Microsoft.CSharp runtime binder; Microsoft.CSharp is not linked in the trimmed AOT build and the DLR binder requires dynamic code generation.",
                "Replace dynamic with static types or Newtonsoft.Json JObject/JToken APIs.",
                AnalysisGates.DynamicCode);
        }

        if (_usesDlrTypes && !_usesDynamicRuntime)
        {
            AddIssue(
                IssueSeverity.Warning,
                "DYNAMIC_DLR_TYPE",
                "Uses System.Dynamic / DLR CallSite types; runtime dynamic dispatch may fail or be trimmed in the AOT build.",
                "Prefer static types/interfaces over DLR types.",
                AnalysisGates.DynamicCode);
        }

        if (_usesMonoMod)
        {
            AddIssue(
                IssueSeverity.Error,
                "UNSUPPORTED_MONOMOD",
                "References MonoMod (MonoMod.Core/RuntimeDetour/Utils); MonoMod runtime detours require dynamic code generation/JIT and are not available in the no-JIT build.",
                "Remove the MonoMod dependency and use static [HarmonyPatch] attribute patches handled by the offline Patcher.",
                AnalysisGates.DynamicCode);
        }

        if (_createDelegateCount > 0)
        {
            AddIssue(
                IssueSeverity.Warning,
                "REFLECTION_CREATE_DELEGATE",
                $"Calls Delegate.CreateDelegate/MethodInfo.CreateDelegate {_createDelegateCount} time(s) (first at {_createDelegateFirst}); Mono AOT can bind delegates to compiled methods, but runtime-resolved generic or trimmed targets can fail.",
                "Keep delegate targets static, non-generic and rooted so AOT compiles them; avoid creating delegates from reflection-only or trimmed members.",
                AnalysisGates.DynamicCode);
        }

        var makeGenericTotal = _makeGenericMethodCount + _makeGenericTypeCount;
        if (makeGenericTotal > 0)
        {
            var first = _makeGenericMethodFirst ?? _makeGenericTypeFirst;
            AddIssue(
                IssueSeverity.Warning,
                "REFLECTION_MAKE_GENERIC",
                $"Calls MakeGenericMethod {_makeGenericMethodCount} time(s) and MakeGenericType {_makeGenericTypeCount} time(s) (first at {first}); AOT compiles only generic instantiations referenced statically in IL, so runtime/data-driven type arguments can throw ExecutionEngineException.",
                "Prefer concrete types or pre-instantiated helpers; closed generic types already named in IL are safe.",
                AnalysisGates.DynamicCode);
        }

        if (_referencesSkiaSharp)
        {
            AddIssue(
                IssueSeverity.Warning,
                "SKIASHARP_REFERENCE",
                "References SkiaSharp; libSkiaSharp P/Invokes are stubbed in the Switch build, so SkiaSharp image decoding cannot work.",
                "Avoid SkiaSharp image decoding; use pre-baked XNB content or a managed decoder.",
                AnalysisGates.Native);
        }
    }

    /// <summary>
    /// Reuses the Patcher's static site evaluator so Analyzer<i>DYNAMIC_HARMONY_CALL</i> classification matches what
    /// the offline Patcher can actually resolve/apply. Calls that resolve to fully applicable static patch entries
    /// are marked supported; unresolved or partially-applicable calls keep a diagnostic reason.
    /// </summary>
    private void ApplyDynamicHarmonyResolution()
    {
        if (_dynamicHarmonyCalls.Count == 0)
        {
            return;
        }

        try
        {
            var evaluations = StardewMAPI.Nx.Patcher.HarmonySiteEvaluator.EvaluateCallSites(_assembly);
            var bySite = new Dictionary<(string CallerType, string CallerMethod, int Offset, string Api), StardewMAPI.Nx.Patcher.HarmonyDynamicCallEvaluation>();
            foreach (var evaluation in evaluations)
            {
                bySite[(evaluation.CallerType, evaluation.CallerMethod, evaluation.IlOffset, evaluation.Api)] = evaluation;
            }

            for (int i = 0; i < _dynamicHarmonyCalls.Count; i++)
            {
                var call = _dynamicHarmonyCalls[i];
                string api = call.DeclaringType == "HarmonyLib.PatchProcessor" && call.MethodName == "Patch"
                    ? "PatchProcessor.Patch"
                    : call.MethodName;
                if (!bySite.TryGetValue((call.CallerType, call.CallerMethod, call.IlOffset, api), out var evaluation))
                {
                    continue;
                }

                _dynamicHarmonyCalls[i] = call with
                {
                    Resolved = evaluation.Resolved,
                    Supported = evaluation.Supported || evaluation.RequiresTranspilerHost,
                    Resolution = evaluation.Reason,
                };
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Analysis must stay robust: an evaluator failure leaves calls classified as unresolved/dynamic.
        }
    }

    private void EvaluateDynamicHarmonyCalls()
    {
        var hasAttributePatches = _harmonyPatches.Count > 0;
        foreach (var group in _dynamicHarmonyCalls
                     .GroupBy(call => $"{call.DeclaringType}.{call.MethodName}", StringComparer.Ordinal)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var unresolved = group
                .Where(call => !call.Supported)
                .OrderBy(call => call.CallerType, StringComparer.Ordinal)
                .ThenBy(call => call.CallerMethod, StringComparer.Ordinal)
                .ThenBy(call => call.IlOffset)
                .ToList();
            if (unresolved.Count == 0)
            {
                if (_options.IncludeInformationalIssues)
                {
                    var firstResolved = group
                        .OrderBy(call => call.CallerType, StringComparer.Ordinal)
                        .ThenBy(call => call.CallerMethod, StringComparer.Ordinal)
                        .ThenBy(call => call.IlOffset)
                        .First();
                    AddIssue(
                        IssueSeverity.Info,
                        "DYNAMIC_HARMONY_CALL",
                        $"Dynamic Harmony call '{group.Key}' ({group.Count()} site(s), first in '{firstResolved.CallerType}.{firstResolved.CallerMethod}' at IL_{firstResolved.IlOffset:X4}) was statically resolved to concrete offline patch entries by the Patcher; {firstResolved.Resolution}",
                        "No change needed: the resolved patch entries are applied offline like [HarmonyPatch] attribute patches.",
                        AnalysisGates.Harmony);
                }

                continue;
            }

            var first = unresolved[0];
            var (severity, consequence, recommendation) = first.Resolved
                ? (
                    IssueSeverity.Error,
                    "the call was statically resolved to offline patch entries, but the resolved patch set is not fully applicable offline: " + (first.Resolution ?? "one or more entries are unsupported"),
                    "Convert the unsupported patch kinds (for example transpilers) to supported static patches or remove the transpiler argument.")
                : ClassifyDynamicHarmonyCall(first.MethodName, hasAttributePatches);
            if (severity == IssueSeverity.Info && !_options.IncludeInformationalIssues)
            {
                continue;
            }

            AddIssue(
                severity,
                "DYNAMIC_HARMONY_CALL",
                $"Dynamic Harmony call '{group.Key}' detected {unresolved.Count} unresolved time(s) (first in '{first.CallerType}.{first.CallerMethod}' at IL_{first.IlOffset:X4}); {consequence}",
                recommendation,
                AnalysisGates.Harmony);
        }
    }

    private static (IssueSeverity Severity, string Consequence, string Recommendation) ClassifyDynamicHarmonyCall(
        string methodName,
        bool hasAttributePatches)
    {
        if (methodName == "ReversePatch")
        {
            return (
                IssueSeverity.Error,
                "manual runtime Harmony.ReversePatch cannot run in the no-JIT build and is not applied offline.",
                "Replace manual Harmony.ReversePatch calls with static [HarmonyPatch] attribute patch classes.");
        }

        if (methodName is "Patch" or "PatchProcessor.Patch")
        {
            return (
                IssueSeverity.Warning,
                "manual runtime Harmony.Patch could not be statically resolved to concrete offline patch entries by the analyzer; the runtime call is a no-op in the no-JIT 0Harmony facade, so this patch is only applied if the build-time Patcher resolves it (the Patcher runs with the game/target assemblies and a wider mod set).",
                "Prefer static [HarmonyPatch] attribute classes, or keep the target and patch method constants so the offline Patcher can resolve and apply the patch.");
        }

        if (methodName.StartsWith("Unpatch", StringComparison.Ordinal))
        {
            return (
                IssueSeverity.Warning,
                "runtime unpatching is a logged no-op in the no-JIT 0Harmony facade, so offline-applied patches stay active.",
                "Remove runtime unpatch calls or rely on the offline patch scope.");
        }

        if (methodName is "PatchAll" or "PatchAllUncategorized" or "PatchCategory" or "PatchAllUncategorized")
        {
            return hasAttributePatches
                ? (
                    IssueSeverity.Info,
                    "handled by the no-JIT 0Harmony facade: [HarmonyPatch] attribute patches in this assembly are collected and applied offline by the Patcher; the runtime call is a logged no-op.",
                    "Keep the attribute patch classes; ensure the Patcher plan is generated/applied during bake (stage_bake/Patcher).")
                : (
                    IssueSeverity.Warning,
                    "no [HarmonyPatch] attribute patches were found in this assembly, so this runtime call applies nothing offline.",
                    "Add [HarmonyPatch] attribute patch classes or remove the call.");
        }

        return (
            IssueSeverity.Warning,
            "dynamic Harmony API call is not applied offline.",
            "Use static [HarmonyPatch] attribute patch classes or remove the call.");
    }

    private void EvaluateUnsupportedApis()
    {
        foreach (var usage in _unsupportedApis.Values
                     .OrderBy(usage => usage.Api, StringComparer.Ordinal)
                     .ThenBy(usage => usage.Member, StringComparer.Ordinal)
                     .ThenBy(usage => usage.UsedByType, StringComparer.Ordinal)
                     .ThenBy(usage => usage.UsedByMethod, StringComparer.Ordinal))
        {
            var gate = usage.IsNativeImport ? AnalysisGates.Native : AnalysisGates.UnsupportedApi;
            AddIssue(
                usage.Severity,
                ApiNameScanner.GetIssueCodeForUnsupportedApi(usage.Api),
                BuildUnsupportedApiMessage(usage),
                BuildUnsupportedApiRecommendation(usage),
                gate);
        }
    }

    private static string BuildUnsupportedApiRecommendation(UnsupportedApiUsage usage) => usage.Api switch
    {
        "Process.Start" => "No crash risk (the patched BCL returns false/null); guard or hide optional desktop launch features because no process will start on Switch.",
        "Win32" => "Remove the Win32 P/Invoke or replace it with an ARM64 Switch native library.",
        "System.Windows.Forms" => "Remove WinForms usage; there is no desktop UI stack on Switch.",
        "Microsoft.Win32.Registry" => "Remove Windows registry access; store settings through SMAPI config/data files.",
        "DirectX" => "Use the MonoGame/Vulkan path instead of DirectX or DirectX wrappers.",
        "Steamworks" => "Remove or guard the Steamworks integration; it is unavailable in Switch homebrew builds.",
        "SkiaSharp" => "Avoid SkiaSharp native image decoding; use pre-baked XNB content or a managed decoder.",
        "System.Management" => "Remove WMI usage; it is unavailable on Switch.",
        "System.ServiceProcess" => "Remove Windows service usage; it is unavailable on Switch.",
        "System.Drawing.Common" => "Remove System.Drawing.Common imaging usage (Bitmap/Graphics/Image/Font/Pen/Brush) or replace it with a Switch-compatible decoder; System.Drawing.Primitives value types (Color, Point, Rectangle, Size) remain supported.",
        _ => "Remove or replace the desktop-only API with a Switch-compatible equivalent.",
    };

    private void EvaluateDependencies()
    {
        var localAssemblies = GetLocalAssemblyNames();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in _assemblyReferences)
        {
            var name = reference.Name;
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
            {
                continue;
            }

            if (ApiNameScanner.IsMonoModAssemblyName(name))
            {
                continue; // reported by UNSUPPORTED_MONOMOD
            }

            if (name.Equals("Microsoft.CSharp", StringComparison.OrdinalIgnoreCase))
            {
                continue; // reported by DYNAMIC_DLR_UNSUPPORTED
            }

            if (ApiNameScanner.IsSkiaSharpAssemblyName(name))
            {
                continue; // reported by SKIASHARP_REFERENCE
            }

            if (name.Equals("0Harmony", StringComparison.OrdinalIgnoreCase))
            {
                if (reference.Version is not null && reference.Version > StubHarmonyVersion)
                {
                    AddIssue(
                        IssueSeverity.Warning,
                        "HARMONY_REFERENCE_VERSION",
                        $"References 0Harmony {reference.Version}; the AOT-safe 0Harmony stub facade is version {StubHarmonyVersion} and strict binding of a newer reference (for example Lib.Harmony 2.3.3) needs an assembly reference rewrite/redirect that the bake pipeline does not automate yet.",
                        "Recompile the mod against the bundled 0Harmony 2.2.2.0 facade, or add a 0Harmony reference redirect in the baker/linker before baking.",
                        AnalysisGates.Dependencies);
                }

                continue;
            }

            if (ApiNameScanner.IsKnownRuntimeAssemblyName(name))
            {
                continue;
            }

            if (ApiNameScanner.MatchAssembly(name) is not null)
            {
                continue; // reported as an unsupported API
            }

            if (localAssemblies.Contains(name)
                || (_modSetAssemblyNames is not null && _modSetAssemblyNames.Contains(name)))
            {
                continue;
            }

            var version = reference.Version is null ? "unknown version" : reference.Version.ToString();
            AddIssue(
                IssueSeverity.Warning,
                "MISSING_ASSEMBLY_DEPENDENCY",
                $"Referenced assembly '{name}' ({version}) was not found next to the mod, in the mod set, or in the known game/SMAPI/BCL runtime set.",
                "Ship the dependency DLL in the mod folder, include the dependency mod in the mod set (stage_bake collects it as a dependency AOT input), or remove the reference; confirm the assembly exists in the game/SMAPI set.",
                AnalysisGates.Dependencies);
        }
    }

    private HashSet<string> GetLocalAssemblyNames()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directory = Path.GetDirectoryName(_assemblyPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return result;
        }

        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.dll", SearchOption.AllDirectories))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                result.Add(Path.GetFileNameWithoutExtension(path));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort: unresolved references fall through to a warning.
        }

        return result;
    }

    private void EvaluateFrameworkAndManifest()
    {
        if (string.IsNullOrWhiteSpace(_targetFrameworkAttribute))
        {
            AddIssue(
                IssueSeverity.Warning,
                "TARGET_FRAMEWORK_UNKNOWN",
                "Assembly has no TargetFrameworkAttribute; cannot verify it targets a runtime supported by SMAPI 4.5.2 / mono-nx AOT.",
                "Rebuild the mod for net6.0 or later.",
                AnalysisGates.Framework);
        }
        else
        {
            var tfm = _targetFrameworkAttribute.Trim();
            if (tfm.StartsWith(".NETFramework", StringComparison.OrdinalIgnoreCase))
            {
                AddIssue(
                    IssueSeverity.Error,
                    "TARGET_FRAMEWORK_UNSUPPORTED",
                    $"Target framework '{tfm}' targets .NET Framework; the Switch runtime uses the .NET 10 BCL with SMAPI 4.5.2 (net6.0+).",
                    "Rebuild the mod for net6.0 or later.",
                    AnalysisGates.Framework);
            }
            else if (tfm.StartsWith(".NETStandard", StringComparison.OrdinalIgnoreCase))
            {
                AddIssue(
                    IssueSeverity.Warning,
                    "TARGET_FRAMEWORK_LEGACY",
                    $"Target framework '{tfm}' is .NET Standard; it can load on .NET Core when only compatible BCL APIs are used, but it is not verified against the trimmed AOT runtime.",
                    "Rebuild for net6.0 or later to match SMAPI 4.5.2.",
                    AnalysisGates.Framework);
            }
            else if (tfm.StartsWith(".NETCoreApp", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseNetCoreVersion(tfm, out var netCoreVersion))
                {
                    if (netCoreVersion.Major < 6)
                    {
                        AddIssue(
                            IssueSeverity.Warning,
                            "TARGET_FRAMEWORK_LEGACY",
                            $"Target framework '{tfm}' is older than net6.0 (the SMAPI 4.5.2 / mono-nx runtime target).",
                            "Rebuild for net6.0 or later.",
                            AnalysisGates.Framework);
                    }
                    else if (netCoreVersion > SupportedNetCoreVersion)
                    {
                        AddIssue(
                            IssueSeverity.Error,
                            "TARGET_FRAMEWORK_NEWER_UNSUPPORTED",
                            $"Target framework '{tfm}' targets .NET {netCoreVersion.Major}.{netCoreVersion.Minor}, which is newer than the Switch runtime's bundled .NET 10 BCL (net10.0); the mod may reference APIs/ABI that do not exist at runtime.",
                            "Rebuild the mod for net10.0 or earlier (net6.0 through net10.0 are supported).",
                            AnalysisGates.Framework);
                    }
                }
                else
                {
                    AddIssue(
                        IssueSeverity.Warning,
                        "TARGET_FRAMEWORK_UNKNOWN",
                        $"Could not parse target framework '{tfm}'; expected .NETCoreApp,Version=v6.0 or later.",
                        "Rebuild the mod for net6.0 or later.",
                        AnalysisGates.Framework);
                }
            }
            else
            {
                AddIssue(
                    IssueSeverity.Warning,
                    "TARGET_FRAMEWORK_UNKNOWN",
                    $"Unrecognized target framework '{tfm}'; expected .NETCoreApp,Version=v6.0 or later.",
                    "Rebuild the mod for net6.0 or later.",
                    AnalysisGates.Framework);
            }
        }

        if (!string.IsNullOrWhiteSpace(_targetPlatformAttribute)
            && _targetPlatformAttribute.Trim().StartsWith("Windows", StringComparison.OrdinalIgnoreCase))
        {
            AddIssue(
                IssueSeverity.Error,
                "TARGET_PLATFORM_WINDOWS",
                $"Assembly targets Windows-specific platform '{_targetPlatformAttribute}'; Windows-only BCL/WinForms/WPF APIs are not available on Switch.",
                "Rebuild with a platform-neutral net6.0+ target.",
                AnalysisGates.Framework);
        }

        if (_manifest is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_manifest.MinimumApiVersion))
        {
            if (!TryParseSemanticVersion(_manifest.MinimumApiVersion, out var minimum))
            {
                AddIssue(
                    IssueSeverity.Warning,
                    "MANIFEST_MINIMUM_API_INVALID",
                    $"Manifest MinimumApiVersion '{_manifest.MinimumApiVersion}' is not a valid semantic version.",
                    "Set MinimumApiVersion to a version such as 4.0.0.",
                    AnalysisGates.Framework);
            }
            else if (minimum > SupportedSmapiVersion)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "SMAPI_VERSION_UNSUPPORTED",
                    $"Manifest MinimumApiVersion '{_manifest.MinimumApiVersion}' is newer than the bundled no-JIT SMAPI 4.5.2; SMAPI's manifest validation will skip this mod.",
                    "Use SMAPI 4.5.2 or lower the mod's MinimumApiVersion if compatible.",
                    AnalysisGates.Framework);
            }
        }

        foreach (var dependency in _manifest.Dependencies)
        {
            if (ApiNameScanner.IsUnsupportedContentFramework(dependency))
            {
                AddIssue(
                    IssueSeverity.Info,
                    "MANIFEST_UNSUPPORTED_DEPENDENCY",
                    $"Manifest depends on '{dependency}', which is not supported by the offline no-JIT runtime.",
                    "Remove the dependency or pre-bake its effects; Content Patcher/SpaceCore/PyTK runtime patching is unavailable.",
                    AnalysisGates.Content);
            }
        }
    }

    private void EvaluateApiProxyRequests()
    {
        foreach (var request in _apiProxyRequests)
        {
            var site = $"{request.CallerType}.{request.CallerMethod}";
            var target = request.TargetUniqueId ?? "(dynamic target id)";
            var location = $"{site} at IL_{request.IlOffset:X4}";

            if (!request.Resolved)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "API_PROXY_INTERFACE_UNRESOLVED",
                    $"GetApi<{request.Interface}>('{target}') in {location}: the interface definition could not be resolved; StardewMAPI.Nx.Proxies requires the declaring assembly beside the mod (or in a search dir) to generate a proxy (INTERFACE_NOT_RESOLVED).",
                    "Ship the contract assembly in the mod folder or remove the GetApi request.",
                    AnalysisGates.ApiProxy);
            }
            else if (!request.IsInterface)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "API_PROXY_NOT_AN_INTERFACE",
                    $"GetApi<{request.Interface}>('{target}') in {location}: the requested type is not an interface, so proxy generation will fail (NOT_AN_INTERFACE).",
                    "Request a public interface type.",
                    AnalysisGates.ApiProxy);
            }
            else if (!request.IsPublic)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "API_PROXY_INTERFACE_NOT_PUBLIC",
                    $"GetApi<{request.Interface}>('{target}') in {location}: the requested interface is not public; SMAPI's GetApi<T> requires a public interface and proxy generation fails (INTERFACE_NOT_PUBLIC).",
                    "Make the interface and its declaring types public.",
                    AnalysisGates.ApiProxy);
            }
        }
    }

    private void EvaluateModContentLoads()
    {
        var modDirectory = Path.GetDirectoryName(_assemblyPath);
        foreach (var path in _modContentPngLoads
                     .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(value => value, StringComparer.Ordinal))
        {
            var (probe, format) = ProbePngContent(modDirectory, path, _cancellationToken);
            if (probe == PngContentProbe.NonPng)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED",
                    $"Loads '{path}' as PNG through IModContentHelper.Load, but the file in the mod folder contains {format} data; the managed PNG decoder (StardewMAPI.Nx.ModContent) supports PNG only, so this asset load fails at runtime. Desktop SkiaSharp may decode some non-PNG formats, but the Switch build will not.",
                    "Convert the asset to a real PNG or XNB (or fix the file extension/content).",
                    AnalysisGates.Content);
                continue;
            }

            var verification = probe == PngContentProbe.Png
                ? "PNG signature verified in the mod folder."
                : "File contents could not be verified in the mod folder; assuming a valid PNG.";
            AddIssue(
                IssueSeverity.Info,
                "MOD_CONTENT_PNG_MANAGED_DECODER",
                $"Loads PNG mod content '{path}' through IModContentHelper.Load; SMAPI's ModContentManager.LoadRawImageData is rewritten by GamePatcher pass use-managed-mod-content-images to decode PNGs with StardewMAPI.Nx.ModContent.dll (managed, no SkiaSharp/libSkiaSharp). {verification}",
                "No action needed for PNG assets: the bake stage (stage_bake.sh) patches StardewModdingAPI.dll and stages StardewMAPI.Nx.ModContent.dll when the helper is built (or pass --mod-content-images). Non-PNG formats (JPEG/WebP/BMP/GIF) inside a .png file are not decoded.",
                AnalysisGates.Content);
        }

        foreach (var path in _modContentUnsupportedImageLoads
                     .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(value => value, StringComparer.Ordinal))
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            AddIssue(
                IssueSeverity.Error,
                "MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED",
                $"Loads image mod content '{path}' through IModContentHelper.Load; SMAPI's ModContentManager only decodes '.png' images and the Switch build uses the managed PNG decoder (PNG only), so a '{extension}' asset fails at runtime.",
                "Convert image assets to PNG (managed decoder) or XNB; JPEG/WebP/BMP/GIF/TIFF/ICO are not decoded.",
                AnalysisGates.Content);
        }

        foreach (var path in _modContentTmxLoads
                     .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(value => value, StringComparer.Ordinal))
        {
            AddIssue(
                IssueSeverity.Warning,
                "MOD_CONTENT_TMX_TRIM_RISK",
                $"Loads TMX map content '{path}' through IModContentHelper.Load; TMXTile is a trimmed reference library with serialization warnings, so TMX parsing may lose members at runtime.",
                "Prefer .tbin maps or add TMXTile serialization descriptors/preserve metadata before baking.",
                AnalysisGates.Content);
        }
    }

    private enum PngContentProbe
    {
        Unverified,
        Png,
        NonPng,
    }

    private static (PngContentProbe Probe, string Format) ProbePngContent(
        string? modDirectory,
        string relativePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(modDirectory) || Path.IsPathRooted(relativePath))
        {
            return (PngContentProbe.Unverified, "unknown");
        }

        string fullPath;
        try
        {
            var root = Path.GetFullPath(modDirectory);
            var normalized = relativePath
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);
            fullPath = Path.GetFullPath(Path.Combine(root, normalized));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(prefix, comparison))
            {
                return (PngContentProbe.Unverified, "unknown");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (PngContentProbe.Unverified, "unknown");
        }

        if (!File.Exists(fullPath))
        {
            return (PngContentProbe.Unverified, "unknown");
        }

        var header = new byte[16];
        int read;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            read = stream.Read(header, 0, header.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return (PngContentProbe.Unverified, "unknown");
        }

        return ClassifyImageHeader(header.AsSpan(0, read));
    }

    private static (PngContentProbe Probe, string Format) ClassifyImageHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 8
            && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
            && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
        {
            return (PngContentProbe.Png, "PNG");
        }

        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return (PngContentProbe.NonPng, "JPEG");
        }

        if (header.Length >= 12
            && header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F'
            && header[8] == (byte)'W' && header[9] == (byte)'E' && header[10] == (byte)'B' && header[11] == (byte)'P')
        {
            return (PngContentProbe.NonPng, "WebP");
        }

        if (header.Length >= 2 && header[0] == (byte)'B' && header[1] == (byte)'M')
        {
            return (PngContentProbe.NonPng, "BMP");
        }

        if (header.Length >= 4
            && header[0] == (byte)'G' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'8')
        {
            return (PngContentProbe.NonPng, "GIF");
        }

        if (header.Length >= 4
            && ((header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x2A && header[3] == 0x00)
                || (header[0] == 0x4D && header[1] == 0x4D && header[2] == 0x00 && header[3] == 0x2A)))
        {
            return (PngContentProbe.NonPng, "TIFF");
        }

        if (header.Length >= 4 && header[0] == 0x00 && header[1] == 0x00 && header[2] == 0x01 && header[3] == 0x00)
        {
            return (PngContentProbe.NonPng, "ICO");
        }

        return (PngContentProbe.NonPng, "non-PNG");
    }

    private static readonly Version SupportedNetCoreVersion = new(10, 0);

    private static bool TryParseNetCoreVersion(string frameworkName, out Version version)
    {
        version = new Version(0, 0);
        var marker = frameworkName.IndexOf("Version=v", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
        {
            return false;
        }

        var start = marker + "Version=v".Length;
        var end = start;
        while (end < frameworkName.Length && char.IsDigit(frameworkName[end]))
        {
            end++;
        }

        if (end == start || !int.TryParse(frameworkName.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out int major))
        {
            return false;
        }

        int minor = 0;
        if (end < frameworkName.Length && frameworkName[end] == '.')
        {
            int minorStart = end + 1;
            int minorEnd = minorStart;
            while (minorEnd < frameworkName.Length && char.IsDigit(frameworkName[minorEnd]))
            {
                minorEnd++;
            }

            if (minorEnd > minorStart)
            {
                _ = int.TryParse(frameworkName.AsSpan(minorStart, minorEnd - minorStart), NumberStyles.None, CultureInfo.InvariantCulture, out minor);
            }
        }

        version = new Version(major, minor);
        return true;
    }

    private static bool TryParseSemanticVersion(string text, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        var value = text.Trim();
        var suffix = value.IndexOfAny(['-', '+']);
        if (suffix >= 0)
        {
            value = value[..suffix];
        }

        var parts = value.Split('.');
        if (parts.Length is < 2 or > 4)
        {
            return false;
        }

        var numbers = new int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]) || numbers[i] < 0)
            {
                return false;
            }
        }

        version = new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
        return true;
    }

    private CompatibilityLevel ComputeCompatibility()
    {
        if (_modTypes.Count == 0 && !_referencesSmapi)
        {
            return CompatibilityLevel.Unknown;
        }

        if (_issues.Any(issue => issue.Severity == IssueSeverity.Error))
        {
            return CompatibilityLevel.Red;
        }

        return _issues.Any(issue => issue.Severity == IssueSeverity.Warning)
            ? CompatibilityLevel.Amber
            : CompatibilityLevel.Green;
    }

    private void AddIssue(IssueSeverity severity, string code, string message, string? recommendation, string gate)
    {
        if (severity == IssueSeverity.Info && !_options.IncludeInformationalIssues)
        {
            return;
        }

        _issues.Add(new AnalysisIssue(severity, code, message, recommendation, gate));
    }

    private static string BuildUnsupportedApiMessage(UnsupportedApiUsage usage)
    {
        var builder = new StringBuilder();
        builder.Append("Unsupported API '").Append(usage.Api).Append("' (").Append(usage.Category).Append("): ");
        builder.Append(usage.Description ?? "not supported on the Switch AOT target.");

        if (!string.IsNullOrWhiteSpace(usage.Member))
        {
            builder.Append(" Member: ").Append(usage.Member).Append('.');
        }

        if (!string.IsNullOrWhiteSpace(usage.UsedByType))
        {
            builder.Append(" Used by ").Append(usage.UsedByType);
            if (!string.IsNullOrWhiteSpace(usage.UsedByMethod))
            {
                builder.Append('.').Append(usage.UsedByMethod);
            }

            builder.Append('.');
        }

        return builder.ToString();
    }
}
