using System.Text;
using Mono.Cecil;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer.Internal;

internal sealed class ModScanSession
{
    private readonly string _assemblyPath;
    private readonly AssemblyDefinition _assembly;
    private readonly ModuleDefinition _module;
    private readonly AnalyzerOptions _options;
    private readonly ModManifestInfo? _manifest;
    private readonly bool? _manifestEntryDllMatches;
    private readonly CancellationToken _cancellationToken;
    private readonly List<AnalysisIssue> _issues;
    private readonly List<ModTypeInfo> _modTypes = [];
    private readonly List<HarmonyPatchInfo> _harmonyPatches = [];
    private readonly List<DynamicHarmonyCall> _dynamicHarmonyCalls = [];
    private readonly List<PInvokeImport> _pInvokeImports = [];
    private readonly List<string> _referencedAssemblies = [];
    private readonly Dictionary<string, UnsupportedApiUsage> _unsupportedApis = new(StringComparer.Ordinal);

    private string? _targetFrameworkAttribute;
    private bool _referencesSmapi;
    private bool _isSmapiMod;
    private bool _hasEntryMethod;
    private string? _entryType;
    private string? _entryMethod;

    private bool _usesReflectionEmit;
    private bool _usesDynamicMethod;
    private bool _usesTypeBuilder;
    private bool _usesAssemblyBuilder;
    private bool _usesContentPatcher;
    private bool _usesSpaceCore;
    private bool _usesPyTk;
    private bool _usesAsync;
    private bool _usesThreads;
    private bool _usesFileIo;
    private bool _usesSocket;
    private bool _usesHttp;

    public ModScanSession(
        string assemblyPath,
        AssemblyDefinition assembly,
        AnalyzerOptions options,
        ModManifestInfo? manifest,
        bool? manifestEntryDllMatches,
        List<AnalysisIssue> issues,
        CancellationToken cancellationToken)
    {
        _assemblyPath = assemblyPath;
        _assembly = assembly;
        _module = assembly.MainModule;
        _options = options;
        _manifest = manifest;
        _manifestEntryDllMatches = manifestEntryDllMatches;
        _issues = issues;
        _cancellationToken = cancellationToken;
    }

    public ModAnalysisReport Scan()
    {
        _cancellationToken.ThrowIfCancellationRequested();

        _targetFrameworkAttribute = ReadTargetFramework();
        ScanAssemblyReferences();
        ScanReferenceMetadata();
        ScanTypes();

        _harmonyPatches.AddRange(HarmonyScanner.Scan(_module, _cancellationToken));
        FinalizeIssues();

        var sortedIssues = _issues
            .OrderByDescending(issue => issue.Severity)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal)
            .ThenBy(issue => issue.Message, StringComparer.Ordinal)
            .ToList();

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
            UsesReflectionEmit = _usesReflectionEmit,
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
                _usesReflectionEmit = true;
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
                        $"Could not scan IL of '{type.FullName}.{method.Name}': {ex.GetType().Name}: {ex.Message}"));
                }
            }
        }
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
            HasEntryMethod = entryMethod is not null,
            HasStaticConstructor = hasStaticConstructor,
            EntryMethodSignature = entryMethod?.FullName,
        });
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
                _ => "Native library is not available on Switch.",
            };
            var match = new UnsupportedApiMatch(category, "P/Invoke", description);
            RecordUnsupportedApi(match, $"{moduleName}!{entryPoint}", type.FullName, method.Name, IssueSeverity.Error);
            return;
        }

        _issues.Add(new AnalysisIssue(
            IssueSeverity.Warning,
            "PINVOKE_IMPORT",
            $"Method '{type.FullName}.{method.Name}' P/Invokes native library '{moduleName}' (entry point '{entryPoint}'); verify a Switch/ARM64 build of that library is available."));
    }

    private void ScanMethodBody(TypeDefinition type, MethodDefinition method)
    {
        foreach (var instruction in method.Body.Instructions)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            switch (instruction.Operand)
            {
                case string literal:
                    AnalyzeMarkerText(literal);
                    break;
                case MethodReference calledMethod:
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

        if (ApiNameScanner.ContainsContentPatcherMarker(method.Name))
        {
            _usesContentPatcher = true;
        }

        if (ApiNameScanner.ContainsSpaceCoreMarker(method.Name))
        {
            _usesSpaceCore = true;
        }

        if (ApiNameScanner.ContainsPyTkMarker(method.Name))
        {
            _usesPyTk = true;
        }

        if (ApiNameScanner.IsProcessStartCall(method))
        {
            var match = new UnsupportedApiMatch(
                "Process.Start",
                "System.Diagnostics",
                "Starting external processes is not available on Switch.");
            var member = declaringFullName.Length > 0 ? $"{declaringFullName}.{method.Name}" : method.Name;
            RecordUnsupportedApi(match, member, callerType, callerMethod, IssueSeverity.Error);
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

        if (ApiNameScanner.IsDynamicMethodTypeName(fullName))
        {
            _usesDynamicMethod = true;
            _usesReflectionEmit = true;
        }

        if (ApiNameScanner.IsTypeBuilderTypeName(fullName))
        {
            _usesTypeBuilder = true;
            _usesReflectionEmit = true;
        }

        if (ApiNameScanner.IsAssemblyBuilderTypeName(fullName))
        {
            _usesAssemblyBuilder = true;
            _usesReflectionEmit = true;
        }

        if (ApiNameScanner.IsReflectionEmitTypeName(fullName))
        {
            _usesReflectionEmit = true;
        }

        var match = ApiNameScanner.MatchType(fullName);
        if (match is not null)
        {
            RecordUnsupportedApi(match.Value, memberDisplay, usedByType, usedByMethod, IssueSeverity.Error);
        }
    }

    private void AnalyzeMarkerText(string value)
    {
        if (ApiNameScanner.ContainsContentPatcherMarker(value))
        {
            _usesContentPatcher = true;
        }

        if (ApiNameScanner.ContainsSpaceCoreMarker(value))
        {
            _usesSpaceCore = true;
        }

        if (ApiNameScanner.ContainsPyTkMarker(value))
        {
            _usesPyTk = true;
        }
    }

    private void RecordUnsupportedApi(
        UnsupportedApiMatch match,
        string member,
        string? usedByType,
        string? usedByMethod,
        IssueSeverity severity)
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
                };
            }
            else if (string.IsNullOrWhiteSpace(existing.Member) && !string.IsNullOrWhiteSpace(member))
            {
                _unsupportedApis[key] = existing with { Member = member };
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
        };
    }

    private void FinalizeIssues()
    {
        var publicConcreteModTypes = _modTypes
            .Where(type => type.IsPublic && !type.IsAbstract)
            .ToList();

        _isSmapiMod = _modTypes.Count > 0;
        _hasEntryMethod = _modTypes.Any(type => type.HasEntryMethod);

        var entryCandidate = publicConcreteModTypes.FirstOrDefault(type => type.HasEntryMethod)
            ?? publicConcreteModTypes.FirstOrDefault()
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
                    "Assembly references SMAPI but defines no subclass of StardewModdingAPI.Mod or SwitchSMAPI.Framework.Mod; it cannot be loaded as a mod entry DLL.");
            }
            else
            {
                AddIssue(
                    IssueSeverity.Warning,
                    "NOT_SMAPI_MOD",
                    "Assembly does not reference SMAPI and defines no Mod subclass; it is probably a library or non-mod assembly.");
            }
        }
        else
        {
            if (publicConcreteModTypes.Count == 0)
            {
                AddIssue(
                    IssueSeverity.Error,
                    "NO_PUBLIC_MOD_TYPE",
                    "Assembly defines Mod subclass(es) but no public non-abstract Mod class; SMAPI requires exactly one public Mod entry class.");
            }
            else if (publicConcreteModTypes.Count > 1)
            {
                var names = string.Join(", ", publicConcreteModTypes.Select(type => type.FullName));
                AddIssue(
                    IssueSeverity.Error,
                    "MULTIPLE_MOD_TYPES",
                    $"Assembly defines {publicConcreteModTypes.Count} public Mod subclasses ({names}); SMAPI requires exactly one Mod entry class.");
            }

            if (!_hasEntryMethod)
            {
                AddIssue(
                    IssueSeverity.Warning,
                    "NO_ENTRY_METHOD",
                    "No Mod subclass implements public void Entry(IModHelper helper).");
            }
        }

        if (_usesReflectionEmit)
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
            AddIssue(
                IssueSeverity.Error,
                "DYNAMIC_CODE",
                $"Uses Reflection.Emit dynamic code generation{suffix}; Mono AOT without JIT cannot compile runtime-generated code.");
        }

        foreach (var group in _dynamicHarmonyCalls
                     .GroupBy(call => $"{call.DeclaringType}.{call.MethodName}", StringComparer.Ordinal)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var first = group
                .OrderBy(call => call.CallerType, StringComparer.Ordinal)
                .ThenBy(call => call.CallerMethod, StringComparer.Ordinal)
                .ThenBy(call => call.IlOffset)
                .First();
            AddIssue(
                IssueSeverity.Error,
                "DYNAMIC_HARMONY_CALL",
                $"Dynamic Harmony call '{group.Key}' detected {group.Count()} time(s) (first in '{first.CallerType}.{first.CallerMethod}' at IL_{first.IlOffset:X4}); offline AOT baking requires [HarmonyPatch] attributes or offline patch handling.");
        }

        foreach (var usage in _unsupportedApis.Values
                     .OrderBy(usage => usage.Api, StringComparer.Ordinal)
                     .ThenBy(usage => usage.Member, StringComparer.Ordinal)
                     .ThenBy(usage => usage.UsedByType, StringComparer.Ordinal)
                     .ThenBy(usage => usage.UsedByMethod, StringComparer.Ordinal))
        {
            AddIssue(
                usage.Severity,
                ApiNameScanner.GetIssueCodeForUnsupportedApi(usage.Api),
                BuildUnsupportedApiMessage(usage));
        }

        if (_usesContentPatcher)
        {
            AddIssue(
                IssueSeverity.Warning,
                "USES_CONTENT_PATCHER",
                "Assembly references, type names, or strings mention Content Patcher; runtime content patching is not available in the offline AOT build.");
        }

        if (_usesSpaceCore)
        {
            AddIssue(
                IssueSeverity.Warning,
                "USES_SPACECORE",
                "Assembly references, type names, or strings mention SpaceCore; SpaceCore is not part of the Switch-SMAPI runtime and must be ported or removed.");
        }

        if (_usesPyTk)
        {
            AddIssue(
                IssueSeverity.Warning,
                "USES_PYTK",
                "Assembly references, type names, or strings mention PyTK; PyTK relies on runtime patching and is not compatible with the offline AOT build.");
        }

        if (!_options.IncludeInformationalIssues)
        {
            return;
        }

        foreach (var modType in _modTypes.Where(type => type.HasStaticConstructor))
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_STATIC_CONSTRUCTOR",
                $"Mod type '{modType.FullName}' has a static constructor (.cctor); it runs when the type is first accessed.");
        }

        if (_usesAsync)
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_ASYNC",
                "Uses async/Task APIs; Mono AOT requires metadata and generic instantiation coverage for async state machines.");
        }

        if (_usesThreads)
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_THREADS",
                "Uses threading APIs; verify Mono AOT thread support and Switch scheduling.");
        }

        if (_usesFileIo)
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_FILE_IO",
                "Uses System.IO APIs; Switch file paths must be redirected to the SD card or emulated paths.");
        }

        if (_usesSocket)
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_SOCKET",
                "Uses socket or websocket APIs; Switch homebrew network access may be restricted.");
        }

        if (_usesHttp)
        {
            AddIssue(
                IssueSeverity.Info,
                "INFO_HTTP",
                "Uses HTTP APIs; Switch homebrew network access may be restricted.");
        }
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

    private void AddIssue(IssueSeverity severity, string code, string message) =>
        _issues.Add(new AnalysisIssue(severity, code, message));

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
