using System.Text;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Collections.Generic;

namespace StardewMAPI.Nx.Proxies.Internal;

/// <summary>Raw <c>GetApi&lt;T&gt;</c> call site collected before interface resolution.</summary>
internal sealed class RawRequest
{
    public required string ConsumerAssembly { get; init; }
    public string? ConsumerModUniqueId { get; init; }
    public required TypeReference InterfaceType { get; init; }
    public string? RequestedUniqueId { get; init; }
    public string? CallSite { get; init; }
}

/// <summary>Outcome of resolving one requested interface type reference.</summary>
internal sealed class InterfaceResolution
{
    public TypeDefinition? Definition { get; init; }
    public string? DeclaringAssembly { get; init; }
    public TypeReference? ClosedInterface { get; init; }
    public IReadOnlyList<TypeReference> ClosedArguments { get; init; } = [];
    public string Key { get; init; } = string.Empty;
    public bool Usable { get; init; }
}

/// <summary>A nested interface type that needs a generated adapter proxy so provider values can be wrapped.</summary>
internal sealed class AdapterRequest
{
    public required TypeDefinition Definition { get; init; }
    public required TypeReference ClosedInterface { get; init; }
    public required IReadOnlyList<TypeReference> ClosedArguments { get; init; }
    public required string DeclaringAssembly { get; init; }
    public required string Key { get; init; }
}

/// <summary>Result of the whole scan/plan analysis.</summary>
internal sealed class ProxyAnalysis
{
    private readonly List<ProxyDiagnostic> _diagnostics = [];
    private readonly List<ApiScannedAssembly> _assemblies = [];
    private readonly List<ApiProviderInfo> _providers = [];
    private readonly List<ApiProxyPlanEntry> _planEntries = [];
    private readonly List<RawRequest> _rawRequests = [];
    private readonly List<ApiRequestInfo> _requests = [];
    private readonly Dictionary<string, string> _assemblyAliases = new(StringComparer.Ordinal);
    private readonly HashSet<string> _adapterEligibleAssemblies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AdapterRequest> _adapterRequests = new(StringComparer.Ordinal);
    private readonly HashSet<string> _plannedKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedClassNames = new(StringComparer.Ordinal);
    private CSharpTypeContext _typeContext = CSharpTypeContext.Empty;

    /// <summary>The rendered namespace for generated code.</summary>
    public string Namespace { get; private set; } = "StardewMAPI.Nx.Baked";

    /// <summary>The rendered registry class name.</summary>
    public string RegistryClassName { get; private set; } = "GeneratedApiProxyRegistry";

    /// <summary>Run the scan and build the report and plan.</summary>
    public static ApiScanResult Scan(IReadOnlyList<string> assemblyPaths, ApiScanOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);
        ArgumentNullException.ThrowIfNull(options);

        var analysis = new ProxyAnalysis();
        analysis.Run(assemblyPaths, options, cancellationToken);
        return analysis.BuildResult();
    }

    private void Run(IReadOnlyList<string> assemblyPaths, ApiScanOptions options, CancellationToken cancellationToken)
    {
        // 1. Validate options.
        string? renderedNamespace = CSharpTypeRenderer.RenderNamespace(options.Namespace);
        if (renderedNamespace is null)
            AddError("INVALID_NAMESPACE", $"The namespace '{options.Namespace}' is not a valid C# namespace.");
        else
            this.Namespace = renderedNamespace;

        if (!CSharpTypeRenderer.IsValidIdentifier(options.RegistryClassName))
            AddError("INVALID_REGISTRY_CLASS", $"The registry class name '{options.RegistryClassName}' is not a valid non-keyword C# identifier.");
        else
            this.RegistryClassName = options.RegistryClassName;

        // 2. Resolve input paths.
        var inputPaths = new List<string>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string rawPath in assemblyPaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                AddError("INPUT_PATH_INVALID", "An input assembly path was empty.");
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                AddError("INPUT_PATH_INVALID", $"Input assembly path '{rawPath}' is invalid: {ex.Message}");
                continue;
            }

            if (!File.Exists(fullPath))
            {
                AddError("ASSEMBLY_NOT_FOUND", $"Input assembly was not found at '{fullPath}'.");
                continue;
            }

            if (seenPaths.Add(fullPath))
                inputPaths.Add(fullPath);
        }

        // 3. Build resolver search path: input directories + explicit search directories only.
        // A strict resolver is used so a missing contract assembly isn't accidentally resolved from
        // the host's base directory or the TRUSTED_PLATFORM_ASSEMBLIES list.
        var searchDirectories = new List<string>();
        var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in inputPaths)
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory) && seenDirectories.Add(directory))
                searchDirectories.Add(directory);
        }

        foreach (string rawDirectory in options.SearchDirectories)
        {
            if (string.IsNullOrWhiteSpace(rawDirectory))
                continue;
            string? fullDirectory;
            try
            {
                fullDirectory = Path.GetFullPath(rawDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                AddWarning("SEARCH_DIRECTORY_INVALID", $"Search directory '{rawDirectory}' is invalid: {ex.Message}");
                continue;
            }

            if (!Directory.Exists(fullDirectory))
            {
                AddWarning("SEARCH_DIRECTORY_NOT_FOUND", $"Search directory was not found at '{fullDirectory}'.");
                continue;
            }

            if (seenDirectories.Add(fullDirectory))
                searchDirectories.Add(fullDirectory);
        }

        var resolver = new StrictAssemblyResolver(searchDirectories);

        // 4. Load input assemblies and scan them.
        var loaded = new List<(string Path, AssemblyDefinition Assembly, string AssemblyName, string? ModUniqueId)>();
        foreach (string path in inputPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var readerParameters = new ReaderParameters
                {
                    AssemblyResolver = resolver,
                    ReadingMode = ReadingMode.Deferred,
                    InMemory = true,
                };
                AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path, readerParameters);
                resolver.RegisterAssembly(assembly);
                string? modUniqueId = TryReadModUniqueId(path);
                loaded.Add((path, assembly, assembly.Name.Name, modUniqueId));
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                AddError("ASSEMBLY_INVALID", $"Couldn't read assembly '{path}': {ex.Message}");
            }
        }

        foreach ((string path, AssemblyDefinition assembly, string assemblyName, string? modUniqueId) in loaded)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int requestStart = this._rawRequests.Count;
            int providerStart = this._providers.Count;
            bool hasModEntry = false;
            var genericResolver = new GenericGetApiResolver(assembly.MainModule);

            foreach (TypeDefinition type in EnumerateTypes(assembly.MainModule))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (IsConcreteModEntry(type))
                    hasModEntry = true;

                ScanRequests(assemblyName, modUniqueId, type, genericResolver, this._rawRequests, cancellationToken);
                ScanProviders(assemblyName, modUniqueId, type, this._providers, cancellationToken);
            }

            this._assemblies.Add(new ApiScannedAssembly
            {
                AssemblyName = assemblyName,
                Path = path,
                ModUniqueId = modUniqueId,
                HasModEntryType = hasModEntry,
                RequestCount = this._rawRequests.Count - requestStart,
                ProviderCount = this._providers.Count - providerStart,
            });
        }

        // 5. Resolve requested interfaces.
        var resolutionCache = new Dictionary<string, InterfaceResolution>(StringComparer.Ordinal);
        foreach (RawRequest raw in this._rawRequests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string cacheKey = raw.ConsumerAssembly + "|" + (raw.InterfaceType.FullName ?? raw.InterfaceType.Name);
            if (!resolutionCache.TryGetValue(cacheKey, out InterfaceResolution? resolution))
            {
                resolution = ResolveInterface(raw.ConsumerAssembly, raw.InterfaceType);
                resolutionCache[cacheKey] = resolution;
            }

            this._requests.Add(new ApiRequestInfo
            {
                ConsumerAssembly = raw.ConsumerAssembly,
                ConsumerModUniqueId = raw.ConsumerModUniqueId,
                InterfaceFullName = CSharpTypeRenderer.RenderDisplayOpen(raw.InterfaceType),
                InterfaceMetadataName = raw.InterfaceType.FullName,
                RequestedUniqueId = raw.RequestedUniqueId,
                CallSite = raw.CallSite,
                InterfaceResolved = resolution.Usable,
                InterfaceAssembly = resolution.DeclaringAssembly,
            });
        }

        // 6. Build plan entries (one per distinct resolved interface copy).
        // A duplicate type full name across referenced assemblies is a C# CS0433 ambiguity, so each declaring
        // assembly that owns one is referenced through its own extern alias; a proxy that references only its
        // declaring assembly's copy is unambiguous and each copy gets its own runtime Type-keyed proxy.
        this.BuildAssemblyAliases(loaded);

        var candidates = new List<(InterfaceResolution Resolution, RawRequest Request)>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (RawRequest raw in this._rawRequests)
        {
            string cacheKey = raw.ConsumerAssembly + "|" + (raw.InterfaceType.FullName ?? raw.InterfaceType.Name);
            InterfaceResolution resolution = resolutionCache[cacheKey];
            if (!resolution.Usable || resolution.Definition is null || resolution.ClosedInterface is null)
                continue;
            if (!seenKeys.Add(resolution.Key))
                continue;
            candidates.Add((resolution, raw));
        }

        foreach ((InterfaceResolution resolution, RawRequest _) in candidates
            .OrderBy(candidate => CSharpTypeRenderer.RenderDisplayOpen(candidate.Resolution.ClosedInterface!), StringComparer.Ordinal)
            .ThenBy(candidate => candidate.Resolution.DeclaringAssembly ?? string.Empty, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            TypeDefinition definition = resolution.Definition!;
            TypeReference closedInterface = resolution.ClosedInterface!;
            string displayName = CSharpTypeRenderer.RenderDisplayOpen(closedInterface);
            string declaringAssembly = resolution.DeclaringAssembly ?? definition.Module.Assembly.Name.Name;
            string? alias = this._assemblyAliases.TryGetValue(declaringAssembly, out string? declaredAlias) ? declaredAlias : null;

            string? interfaceExpression = CSharpTypeRenderer.RenderType(closedInterface, this._typeContext, global: true);
            if (interfaceExpression is null)
            {
                AddError("UNSUPPORTED_INTERFACE_SHAPE", $"The interface '{displayName}' couldn't be rendered as a C# type expression.", interfaceName: displayName);
                continue;
            }

            string proxyClassName = MakeUniqueClassName(declaringAssembly, displayName, this._usedClassNames);
            var collector = new InterfaceCollector(this, displayName, this._typeContext);
            bool ok = collector.Collect(closedInterface, definition, resolution.ClosedArguments, cancellationToken);
            if (!ok)
                continue;
            if (!this._plannedKeys.Add(resolution.Key))
                continue;

            // Aggregate the requesters of this resolved interface key.
            var requestedBy = new SortedSet<string>(StringComparer.Ordinal);
            var requestedUniqueIds = new SortedSet<string>(StringComparer.Ordinal);
            foreach (RawRequest raw in this._rawRequests)
            {
                string cacheKey = raw.ConsumerAssembly + "|" + (raw.InterfaceType.FullName ?? raw.InterfaceType.Name);
                if (!string.Equals(resolutionCache[cacheKey].Key, resolution.Key, StringComparison.Ordinal))
                    continue;
                requestedBy.Add(raw.ConsumerAssembly);
                if (raw.RequestedUniqueId is not null)
                    requestedUniqueIds.Add(raw.RequestedUniqueId);
            }

            this._planEntries.Add(new ApiProxyPlanEntry
            {
                InterfaceFullName = displayName,
                MetadataName = closedInterface.FullName ?? displayName,
                InterfaceType = interfaceExpression,
                DeclaringAssembly = declaringAssembly,
                DeclaringAssemblyAlias = alias,
                ProxyNamespace = this.Namespace,
                ProxyClassName = proxyClassName,
                ProxyFullName = this.Namespace + "." + proxyClassName,
                RequestedBy = requestedBy.ToArray(),
                RequestedUniqueIds = requestedUniqueIds.ToArray(),
                Members = collector.Members,
                SkippedMembers = collector.SkippedMembers,
            });
        }

        // Nested interface types returned or out/ref by proxied members may be the consumer's own copy; generate
        // adapter proxies for them too (recursively, as their members may nest further).
        this.CollectAdapterEntries(cancellationToken);
    }

    private void BuildAssemblyAliases(List<(string Path, AssemblyDefinition Assembly, string AssemblyName, string? ModUniqueId)> loaded)
    {
        var typeOwners = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach ((string _, AssemblyDefinition assembly, string assemblyName, string? _) in loaded)
        {
            this._adapterEligibleAssemblies.Add(assemblyName);
            foreach (TypeDefinition type in EnumerateTypes(assembly.MainModule))
            {
                if (!IsEffectivelyPublic(type))
                    continue;
                if (!typeOwners.TryGetValue(type.FullName, out SortedSet<string>? owners))
                    typeOwners[type.FullName] = owners = new SortedSet<string>(StringComparer.Ordinal);
                owners.Add(assemblyName);
            }
        }

        var duplicatedAssemblies = new SortedSet<string>(StringComparer.Ordinal);
        foreach (SortedSet<string> owners in typeOwners.Values)
        {
            if (owners.Count <= 1)
                continue;
            foreach (string owner in owners)
                duplicatedAssemblies.Add(owner);
        }

        var usedAliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (string assembly in duplicatedAssemblies)
            this._assemblyAliases[assembly] = MakeAliasName(assembly, usedAliases);

        this._typeContext = new CSharpTypeContext { AssemblyAliases = this._assemblyAliases };
    }

    private static string MakeAliasName(string assemblyName, HashSet<string> usedAliases)
    {
        var builder = new StringBuilder("modasm_");
        foreach (char ch in assemblyName)
            builder.Append(char.IsAsciiLetterOrDigit(ch) || ch == '_' ? ch : '_');
        string baseName = builder.ToString();
        string candidate = baseName;
        int suffix = 2;
        while (!usedAliases.Add(candidate))
        {
            candidate = baseName + "_" + suffix;
            suffix++;
        }

        return candidate;
    }

    private void CollectAdapterEntries(CancellationToken cancellationToken)
    {
        if (this._adapterRequests.Count == 0)
            return;

        var processed = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AdapterRequest? next = null;
            string? nextKey = null;
            foreach (KeyValuePair<string, AdapterRequest> pair in this._adapterRequests.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                if (this._plannedKeys.Contains(pair.Key) || processed.Contains(pair.Key))
                    continue;
                processed.Add(pair.Key);
                next = pair.Value;
                nextKey = pair.Key;
                break;
            }

            if (next is null || nextKey is null)
                break;

            string displayName = CSharpTypeRenderer.RenderDisplayOpen(next.ClosedInterface);
            string? interfaceExpression = CSharpTypeRenderer.RenderType(next.ClosedInterface, this._typeContext, global: true);
            if (interfaceExpression is null)
            {
                AddError("UNSUPPORTED_INTERFACE_SHAPE", $"The nested interface '{displayName}' couldn't be rendered as a C# type expression.", interfaceName: displayName);
                continue;
            }

            string proxyClassName = MakeUniqueClassName(next.DeclaringAssembly, displayName, this._usedClassNames);
            var collector = new InterfaceCollector(this, displayName, this._typeContext);
            if (!collector.Collect(next.ClosedInterface, next.Definition, next.ClosedArguments, cancellationToken))
                continue;
            if (!this._plannedKeys.Add(nextKey))
                continue;

            string? alias = this._assemblyAliases.TryGetValue(next.DeclaringAssembly, out string? declaredAlias) ? declaredAlias : null;
            this._planEntries.Add(new ApiProxyPlanEntry
            {
                InterfaceFullName = displayName,
                MetadataName = next.ClosedInterface.FullName ?? displayName,
                InterfaceType = interfaceExpression,
                DeclaringAssembly = next.DeclaringAssembly,
                DeclaringAssemblyAlias = alias,
                IsAdapter = true,
                ProxyNamespace = this.Namespace,
                ProxyClassName = proxyClassName,
                ProxyFullName = this.Namespace + "." + proxyClassName,
                Members = collector.Members,
                SkippedMembers = collector.SkippedMembers,
            });
        }
    }

    private bool TryGetAdapterConversion(TypeReference rawType, CSharpTypeContext context, out ApiValueConversion conversion, out string? adapterType)
    {
        conversion = ApiValueConversion.None;
        adapterType = null;

        TypeReference type = InterfaceCollector.ApplySubstitution(UnwrapTypeModifiers(rawType), context);
        if (type is GenericParameter)
            return false;

        if (type is ArrayType array)
        {
            if (this.TryGetInterfaceAdapterExpression(array.ElementType, context, out string? elementExpression))
            {
                conversion = ApiValueConversion.Array;
                adapterType = elementExpression;
                return true;
            }

            return false;
        }

        if (type is GenericInstanceType generic)
        {
            if (IsAdaptableCollection(generic.ElementType.FullName) && generic.GenericArguments.Count == 1)
            {
                if (this.TryGetInterfaceAdapterExpression(generic.GenericArguments[0], context, out string? elementExpression))
                {
                    conversion = ApiValueConversion.List;
                    adapterType = elementExpression;
                    return true;
                }

                return false;
            }

            if (this.TryGetInterfaceAdapterExpression(type, context, out string? interfaceExpression))
            {
                conversion = ApiValueConversion.Interface;
                adapterType = interfaceExpression;
                return true;
            }

            return false;
        }

        if (type is ByReferenceType or PointerType or FunctionPointerType)
            return false;

        if (this.TryGetInterfaceAdapterExpression(type, context, out string? expression))
        {
            conversion = ApiValueConversion.Interface;
            adapterType = expression;
            return true;
        }

        return false;
    }

    private bool TryGetInterfaceAdapterExpression(TypeReference rawType, CSharpTypeContext context, out string? expression)
    {
        expression = null;
        TypeReference type = InterfaceCollector.ApplySubstitution(UnwrapTypeModifiers(rawType), context);
        TypeReference elementType = type;
        IReadOnlyList<TypeReference> arguments = [];
        if (type is GenericInstanceType generic)
        {
            elementType = generic.ElementType;
            arguments = generic.GenericArguments.ToArray();
        }

        TypeDefinition? definition = TryResolve(elementType);
        if (definition is null || !definition.IsInterface || !IsEffectivelyPublic(definition))
            return false;

        string declaringAssembly = definition.Module.Assembly.Name.Name;
        if (!this.IsAdapterEligible(declaringAssembly, definition))
            return false;

        string? rendered = CSharpTypeRenderer.RenderType(type, context, global: true);
        if (rendered is null)
            return false;

        string key = declaringAssembly + "|" + (type.FullName ?? rendered);
        if (!this._plannedKeys.Contains(key) && !this._adapterRequests.ContainsKey(key))
        {
            this._adapterRequests[key] = new AdapterRequest
            {
                Definition = definition,
                ClosedInterface = type,
                ClosedArguments = arguments,
                DeclaringAssembly = declaringAssembly,
                Key = key,
            };
        }

        expression = rendered;
        return true;
    }

    private bool IsAdapterEligible(string declaringAssembly, TypeDefinition definition)
    {
        if (!this._adapterEligibleAssemblies.Contains(declaringAssembly))
            return false;
        if (IsSystemNamespace(definition))
            return false;
        if (declaringAssembly is "StardewModdingAPI" or "Stardew Valley" or "StardewValley.GameData" or "MonoGame.Framework" or "xTile" or "BmFont")
            return false;
        if (declaringAssembly.StartsWith("StardewModdingAPI.", StringComparison.Ordinal)
            || declaringAssembly.StartsWith("SMAPI.", StringComparison.Ordinal)
            || declaringAssembly.StartsWith("System.", StringComparison.Ordinal)
            || declaringAssembly.StartsWith("Microsoft.", StringComparison.Ordinal))
            return false;
        return true;
    }

    private static bool IsAdaptableCollection(string? fullName)
        => fullName is "System.Collections.Generic.List`1"
            or "System.Collections.Generic.IList`1"
            or "System.Collections.Generic.ICollection`1"
            or "System.Collections.Generic.IEnumerable`1"
            or "System.Collections.Generic.IReadOnlyCollection`1"
            or "System.Collections.Generic.IReadOnlyList`1";

    private static TypeReference UnwrapTypeModifiers(TypeReference type)
    {
        while (true)
        {
            switch (type)
            {
                case RequiredModifierType required:
                    type = required.ElementType;
                    continue;
                case OptionalModifierType optional:
                    type = optional.ElementType;
                    continue;
                case PinnedType pinned:
                    type = pinned.ElementType;
                    continue;
                case SentinelType sentinel:
                    type = sentinel.ElementType;
                    continue;
            }

            return type;
        }
    }

    private ApiScanResult BuildResult()
    {
        ApiScannedAssembly[] assemblies = this._assemblies.ToArray();
        ApiRequestInfo[] requests = this._requests
            .OrderBy(request => request.ConsumerAssembly, StringComparer.Ordinal)
            .ThenBy(request => request.CallSite ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(request => request.InterfaceFullName, StringComparer.Ordinal)
            .ThenBy(request => request.RequestedUniqueId ?? string.Empty, StringComparer.Ordinal)
            .ToArray();
        ApiProviderInfo[] providers = this._providers
            .OrderBy(provider => provider.ProviderAssembly, StringComparer.Ordinal)
            .ThenBy(provider => provider.EntryType, StringComparer.Ordinal)
            .ThenBy(provider => provider.GetApiMethod, StringComparer.Ordinal)
            .ToArray();

        var report = new ApiScanReport
        {
            Schema = ApiScanReport.CurrentSchema,
            Assemblies = assemblies,
            Requests = requests,
            Providers = providers,
            Diagnostics = this._diagnostics.ToArray(),
        };

        ApiProxyPlanEntry[] entries = this._planEntries
            .OrderBy(entry => entry.InterfaceFullName, StringComparer.Ordinal)
            .ThenBy(entry => entry.DeclaringAssembly, StringComparer.Ordinal)
            .ToArray();

        // Only emit extern aliases that the generated source actually references: an extern alias with no matching
        // aliased reference is CS0430, and aliased references without any use would need not be aliased at all.
        var planTypeText = new StringBuilder();
        foreach (ApiProxyPlanEntry entry in entries)
        {
            planTypeText.Append(entry.InterfaceType).Append('\n');
            foreach (ApiMemberPlan member in entry.Members)
            {
                planTypeText.Append(member.DeclaringInterface).Append('\n').Append(member.ReturnType).Append('\n');
                if (member.AdapterType is not null)
                    planTypeText.Append(member.AdapterType).Append('\n');
                foreach (ApiParameterPlan parameter in member.Parameters)
                {
                    planTypeText.Append(parameter.Type).Append('\n');
                    if (parameter.AdapterType is not null)
                        planTypeText.Append(parameter.AdapterType).Append('\n');
                }

                foreach (ApiTypeParameterPlan typeParameter in member.TypeParameters)
                {
                    foreach (string constraint in typeParameter.Constraints)
                        planTypeText.Append(constraint).Append('\n');
                }
            }
        }

        string usedTypeText = planTypeText.ToString();
        ApiAssemblyAliasPlan[] usedAliases = this._assemblyAliases
            .Where(pair => usedTypeText.Contains(pair.Value + "::", StringComparison.Ordinal))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new ApiAssemblyAliasPlan { Assembly = pair.Key, Alias = pair.Value })
            .ToArray();

        var plan = new ApiProxyPlan
        {
            Schema = ApiProxyPlan.CurrentSchema,
            Namespace = this.Namespace,
            RegistryClassName = this.RegistryClassName,
            AssemblyAliases = usedAliases,
            Interfaces = entries,
        };

        return new ApiScanResult { Report = report, Plan = plan };
    }

    private InterfaceResolution ResolveInterface(string consumerAssembly, TypeReference interfaceType)
    {
        string displayName = CSharpTypeRenderer.RenderDisplayOpen(interfaceType);
        TypeDefinition? definition;
        try
        {
            definition = interfaceType.Resolve();
        }
        catch (Exception ex) when (ex is AssemblyResolutionException or ResolutionException)
        {
            definition = null;
        }

        if (definition is null)
        {
            AddError(
                "INTERFACE_NOT_RESOLVED",
                $"Couldn't resolve the definition of interface '{displayName}' requested by '{consumerAssembly}'. Add the declaring assembly directory with --search-dir.",
                assemblyName: consumerAssembly,
                interfaceName: displayName);
            return new InterfaceResolution();
        }

        string declaringAssembly = definition.Module.Assembly.Name.Name;
        if (!definition.IsInterface)
        {
            AddError(
                "NOT_AN_INTERFACE",
                $"The type '{displayName}' requested by '{consumerAssembly}' is not an interface.",
                assemblyName: consumerAssembly,
                interfaceName: displayName);
            return new InterfaceResolution { Definition = definition, DeclaringAssembly = declaringAssembly };
        }

        if (!IsEffectivelyPublic(definition))
        {
            AddError(
                "INTERFACE_NOT_PUBLIC",
                $"The interface '{displayName}' requested by '{consumerAssembly}' is not public (SMAPI's GetApi<T> requires a public interface).",
                assemblyName: consumerAssembly,
                interfaceName: displayName);
            return new InterfaceResolution { Definition = definition, DeclaringAssembly = declaringAssembly };
        }

        IReadOnlyList<TypeReference> closedArguments = [];
        if (interfaceType is GenericInstanceType instanceType)
        {
            if (instanceType.GenericArguments.Count != definition.GenericParameters.Count)
            {
                AddError(
                    "GENERIC_ARITY_MISMATCH",
                    $"The closed interface '{displayName}' has {instanceType.GenericArguments.Count} generic argument(s) but its definition declares {definition.GenericParameters.Count}.",
                    assemblyName: consumerAssembly,
                    interfaceName: displayName);
                return new InterfaceResolution { Definition = definition, DeclaringAssembly = declaringAssembly };
            }

            closedArguments = instanceType.GenericArguments.ToArray();
        }
        else if (definition.HasGenericParameters)
        {
            AddError(
                "UNSUPPORTED_INTERFACE_SHAPE",
                $"The open generic interface '{displayName}' can't be proxied; GetApi<T> must use a closed generic interface.",
                assemblyName: consumerAssembly,
                interfaceName: displayName);
            return new InterfaceResolution { Definition = definition, DeclaringAssembly = declaringAssembly };
        }

        TypeReference closedInterface;
        if (closedArguments.Count > 0)
        {
            var constructed = new GenericInstanceType(definition);
            foreach (TypeReference argument in closedArguments)
                constructed.GenericArguments.Add(argument);
            closedInterface = constructed;
        }
        else
        {
            closedInterface = definition;
        }

        string? expression = CSharpTypeRenderer.RenderType(closedInterface, CSharpTypeContext.Empty, global: true);
        if (expression is null)
        {
            AddError(
                "UNSUPPORTED_INTERFACE_SHAPE",
                $"The interface '{displayName}' can't be rendered as a C# type expression (unsupported generic argument shape).",
                assemblyName: consumerAssembly,
                interfaceName: displayName);
            return new InterfaceResolution { Definition = definition, DeclaringAssembly = declaringAssembly };
        }

        return new InterfaceResolution
        {
            Definition = definition,
            DeclaringAssembly = declaringAssembly,
            ClosedInterface = closedInterface,
            ClosedArguments = closedArguments,
            Key = declaringAssembly + "|" + (closedInterface.FullName ?? displayName),
            Usable = true,
        };
    }

    private static string MakeUniqueClassName(string declaringAssembly, string displayName, HashSet<string> usedClassNames)
    {
        static string Sanitize(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (char ch in value)
            {
                if (char.IsAsciiLetterOrDigit(ch) || ch == '_')
                    builder.Append(ch);
                else if (builder.Length > 0 && builder[^1] != '_')
                    builder.Append('_');
            }

            string sanitized = builder.ToString().Trim('_');
            if (sanitized.Length == 0)
                sanitized = "Interface";
            if (char.IsAsciiDigit(sanitized[0]))
                sanitized = "_" + sanitized;
            return sanitized;
        }

        // The declaring assembly prefix is only added when the display name doesn't already start with it, so
        // duplicate interface copies from different assemblies always get distinct proxy class names.
        string sanitizedDisplay = Sanitize(displayName);
        string baseName = displayName.StartsWith(declaringAssembly + ".", StringComparison.Ordinal)
            ? "GeneratedApiProxy_" + sanitizedDisplay
            : "GeneratedApiProxy_" + Sanitize(declaringAssembly) + "_" + sanitizedDisplay;
        string candidate = baseName;
        int suffix = 2;
        while (!usedClassNames.Add(candidate))
        {
            candidate = baseName + "_" + suffix;
            suffix++;
        }

        return candidate;
    }

    private void AddError(string code, string message, string? assemblyName = null, string? interfaceName = null)
        => this._diagnostics.Add(new ProxyDiagnostic
        {
            Severity = ProxySeverity.Error,
            Code = code,
            Message = message,
            Assembly = assemblyName,
            Interface = interfaceName,
        });

    private void AddWarning(string code, string message, string? assemblyName = null, string? interfaceName = null)
        => this._diagnostics.Add(new ProxyDiagnostic
        {
            Severity = ProxySeverity.Warning,
            Code = code,
            Message = message,
            Assembly = assemblyName,
            Interface = interfaceName,
        });

    internal void ReportUnsupportedMember(string interfaceName, string message, bool isError)
    {
        if (isError)
            AddError("UNSUPPORTED_INTERFACE_SHAPE", message, interfaceName: interfaceName);
        else
            AddWarning("UNSUPPORTED_MEMBER", message, interfaceName: interfaceName);
    }

    private static IEnumerable<TypeDefinition> EnumerateTypes(ModuleDefinition module)
    {
        foreach (TypeDefinition type in module.Types)
        {
            yield return type;
            foreach (TypeDefinition nested in EnumerateNestedTypes(type))
                yield return nested;
        }

        static IEnumerable<TypeDefinition> EnumerateNestedTypes(TypeDefinition type)
        {
            foreach (TypeDefinition nested in type.NestedTypes)
            {
                yield return nested;
                foreach (TypeDefinition deeper in EnumerateNestedTypes(nested))
                    yield return deeper;
            }
        }
    }

    private static bool IsConcreteModEntry(TypeDefinition type)
        => type.IsClass && !type.IsAbstract && !type.IsInterface && !type.HasGenericParameters && DerivesFromMod(type);

    private static bool DerivesFromMod(TypeDefinition type)
    {
        TypeReference? current = type.BaseType;
        for (int guard = 0; current is not null && guard < 64; guard++)
        {
            if (current.FullName == "StardewModdingAPI.Mod")
                return true;

            TypeDefinition? resolved = current as TypeDefinition ?? TryResolve(current);
            if (resolved is null)
                return false;
            current = resolved.BaseType;
        }

        return false;
    }

    private static bool IsEffectivelyPublic(TypeDefinition type)
    {
        if (type.IsPublic)
            return true;
        if (type.IsNestedPublic && type.DeclaringType is not null)
            return IsEffectivelyPublic(type.DeclaringType);
        return false;
    }

    private static TypeDefinition? TryResolve(TypeReference type)
    {
        try
        {
            return type.Resolve();
        }
        catch (Exception ex) when (ex is AssemblyResolutionException or ResolutionException)
        {
            return null;
        }
    }

    private static string GetNamespace(TypeReference type)
    {
        if (!string.IsNullOrEmpty(type.Namespace))
            return type.Namespace;
        return type.DeclaringType is not null ? GetNamespace(type.DeclaringType) : string.Empty;
    }

    private static bool IsSystemNamespace(TypeReference type)
    {
        string ns = GetNamespace(type);
        return ns == "System"
            || ns.StartsWith("System.", StringComparison.Ordinal)
            || ns == "Microsoft"
            || ns.StartsWith("Microsoft.", StringComparison.Ordinal);
    }

    private void ScanRequests(string assemblyName, string? modUniqueId, TypeDefinition type, GenericGetApiResolver genericResolver, List<RawRequest> rawRequests, CancellationToken cancellationToken)
    {
        foreach (MethodDefinition method in type.Methods)
        {
            if (!method.HasBody)
                continue;

            cancellationToken.ThrowIfCancellationRequested();
            Collection<Instruction> instructions = method.Body.Instructions;
            for (int i = 0; i < instructions.Count; i++)
            {
                Instruction instruction = instructions[i];
                if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt))
                    continue;
                if (instruction.Operand is not MethodReference reference)
                    continue;

                string? requestedUniqueId = TryGetPrecedingString(instructions, i);
                string callSite = type.FullName + "::" + method.Name;

                if (IsGetApiReference(reference))
                {
                    var generic = (GenericInstanceMethod)reference;
                    TypeReference interfaceType = generic.GenericArguments[0];
                    if (interfaceType is GenericParameter)
                    {
                        IReadOnlyList<TypeReference> candidates = genericResolver.Resolve(interfaceType, cancellationToken);
                        foreach (TypeReference candidate in candidates)
                        {
                            if (!IsProxyableInterfaceCandidate(candidate))
                                continue;
                            rawRequests.Add(new RawRequest
                            {
                                ConsumerAssembly = assemblyName,
                                ConsumerModUniqueId = modUniqueId,
                                InterfaceType = candidate,
                                RequestedUniqueId = requestedUniqueId,
                                CallSite = callSite,
                            });
                        }

                        // GetApi<TApi>() inside a generic method/type has no statically known interface when the
                        // generic helper cannot be expanded: skip it instead of reporting INTERFACE_NOT_RESOLVED
                        // for the placeholder name.
                        continue;
                    }

                    if (ContainsGenericParameter(interfaceType))
                        continue;

                    rawRequests.Add(new RawRequest
                    {
                        ConsumerAssembly = assemblyName,
                        ConsumerModUniqueId = modUniqueId,
                        InterfaceType = interfaceType,
                        RequestedUniqueId = requestedUniqueId,
                        CallSite = callSite,
                    });
                    continue;
                }

                // Generic GetApi<T> pass-through helpers in another assembly (e.g. SpaceShared.ModExtensions.GetApi<T>):
                // the helper body calls StardewModdingAPI.GetApi<T> with its own generic parameter, so expand the
                // consumer's closed generic argument here.
                if (!TryGetHelperGetApiParameter(reference, assemblyName, out int genericKind, out int genericPosition))
                    continue;

                TypeReference? closedArgument = genericKind == 1
                    ? (reference is GenericInstanceMethod genericMethod && genericMethod.GenericArguments.Count > genericPosition
                        ? genericMethod.GenericArguments[genericPosition]
                        : null)
                    : (reference.DeclaringType is GenericInstanceType genericDeclaring && genericDeclaring.GenericArguments.Count > genericPosition
                        ? genericDeclaring.GenericArguments[genericPosition]
                        : null);
                if (closedArgument is null)
                    continue;

                if (closedArgument is GenericParameter)
                {
                    foreach (TypeReference candidate in genericResolver.Resolve(closedArgument, cancellationToken))
                    {
                        if (!IsProxyableInterfaceCandidate(candidate))
                            continue;
                        rawRequests.Add(new RawRequest
                        {
                            ConsumerAssembly = assemblyName,
                            ConsumerModUniqueId = modUniqueId,
                            InterfaceType = candidate,
                            RequestedUniqueId = requestedUniqueId,
                            CallSite = callSite,
                        });
                    }

                    continue;
                }

                if (ContainsGenericParameter(closedArgument))
                    continue;

                rawRequests.Add(new RawRequest
                {
                    ConsumerAssembly = assemblyName,
                    ConsumerModUniqueId = modUniqueId,
                    InterfaceType = closedArgument,
                    RequestedUniqueId = requestedUniqueId,
                    CallSite = callSite,
                });
            }
        }
    }

    private static bool IsProxyableInterfaceCandidate(TypeReference candidate)
    {
        TypeReference element = candidate is GenericInstanceType generic ? generic.ElementType : candidate;
        TypeDefinition? definition = TryResolve(element);
        if (definition is null)
            return true; // unresolved candidates are reported by ResolveInterface with an actionable diagnostic
        return definition.IsInterface && IsEffectivelyPublic(definition);
    }

    private readonly Dictionary<string, (int Kind, int Position)?> _helperGetApiCache = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns (1, method generic parameter position) or (2, declaring type generic parameter position) when
    /// <paramref name="reference"/> calls a generic helper in another assembly whose body reaches
    /// <c>StardewModdingAPI.*GetApi&lt;T&gt;</c> with that generic parameter.
    /// </summary>
    private bool TryGetHelperGetApiParameter(MethodReference reference, string consumerAssemblyName, out int kind, out int position)
    {
        kind = 0;
        position = 0;
        MethodReference element = reference is GenericInstanceMethod genericInstance ? genericInstance.ElementMethod : reference;
        string key = consumerAssemblyName + "|" + element.FullName;
        if (!_helperGetApiCache.TryGetValue(key, out (int Kind, int Position)? cached))
        {
            cached = FindHelperGetApiParameter(element, consumerAssemblyName);
            _helperGetApiCache[key] = cached;
        }

        if (cached is null)
            return false;
        kind = cached.Value.Kind;
        position = cached.Value.Position;
        return true;
    }

    private static (int Kind, int Position)? FindHelperGetApiParameter(MethodReference element, string consumerAssemblyName)
    {
        if (!element.HasParameters || !element.Parameters.Any(parameter => parameter.ParameterType.FullName == "System.String"))
            return null;

        MethodDefinition? definition;
        try
        {
            definition = element.Resolve();
        }
        catch (Exception ex) when (ex is AssemblyResolutionException or ResolutionException)
        {
            definition = null;
        }

        if (definition is null || !definition.HasBody)
            return null;
        if (string.Equals(definition.Module.Assembly.Name.Name, consumerAssemblyName, StringComparison.Ordinal))
            return null;

        foreach (Instruction instruction in definition.Body.Instructions)
        {
            if (instruction.OpCode.Code is not (Code.Call or Code.Callvirt))
                continue;
            if (instruction.Operand is not MethodReference callee || !IsGetApiReference(callee))
                continue;
            var getApi = (GenericInstanceMethod)callee;
            if (getApi.GenericArguments[0] is not GenericParameter parameter)
                continue;
            if (parameter.Type == GenericParameterType.Method)
            {
                return (1, parameter.Position);
            }

            return (2, parameter.Position);
        }

        return null;
    }

    private static bool ContainsGenericParameter(TypeReference type) => type switch
    {
        GenericParameter => true,
        GenericInstanceType generic => ContainsGenericParameter(generic.ElementType) || generic.GenericArguments.Any(ContainsGenericParameter),
        ArrayType array => ContainsGenericParameter(array.ElementType),
        ByReferenceType byRef => ContainsGenericParameter(byRef.ElementType),
        PointerType pointer => ContainsGenericParameter(pointer.ElementType),
        _ => false,
    };

    private static bool IsGetApiReference(MethodReference reference)
    {
        if (reference is not GenericInstanceMethod { GenericArguments.Count: 1 } instance)
            return false;

        MethodReference element = instance.ElementMethod;
        if (element.Name != "GetApi")
            return false;
        if (element.Parameters.Count != 1)
            return false;
        if (element.Parameters[0].ParameterType.FullName != "System.String")
            return false;

        string ns = GetNamespace(element.DeclaringType);
        return ns == "StardewModdingAPI" || ns.StartsWith("StardewModdingAPI.", StringComparison.Ordinal);
    }

    private static string? TryGetPrecedingString(Collection<Instruction> instructions, int callIndex)
    {
        for (int i = callIndex - 1; i >= 0 && i >= callIndex - 8; i--)
        {
            Instruction instruction = instructions[i];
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
            FieldDefinition? definition = field.Resolve();
            if (definition is null)
                return null;
            if (definition.HasConstant && definition.Constant is string literal)
                return literal;
            if (!definition.IsStatic || !definition.IsInitOnly || definition.DeclaringType is not TypeDefinition declaringType)
                return null;

            foreach (MethodDefinition method in declaringType.Methods)
            {
                if (method.Name != ".cctor" || !method.HasBody)
                    continue;

                Collection<Instruction> instructions = method.Body.Instructions;
                for (int i = 1; i < instructions.Count; i++)
                {
                    if (instructions[i].OpCode.Code != Code.Stsfld || instructions[i].Operand is not FieldReference stored)
                        continue;
                    if (stored.FullName != definition.FullName)
                        continue;
                    for (int j = i - 1; j >= 0 && j >= i - 3; j--)
                    {
                        if (instructions[j].OpCode.Code == Code.Ldstr)
                            return instructions[j].Operand as string;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is AssemblyResolutionException or ResolutionException)
        {
            return null;
        }

        return null;
    }

    private static void ScanProviders(string assemblyName, string? modUniqueId, TypeDefinition type, List<ApiProviderInfo> providers, CancellationToken cancellationToken)
    {
        if (!type.IsClass || type.IsAbstract || type.IsInterface || !DerivesFromMod(type))
            return;

        foreach (MethodDefinition method in type.Methods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!method.IsVirtual || method.IsNewSlot || method.IsStatic || method.Name != "GetApi")
                continue;
            if (method.Parameters.Count > 1)
                continue;
            if (method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName != "StardewModdingAPI.IModInfo")
                continue;

            var implementationTypes = new SortedSet<string>(StringComparer.Ordinal);
            var interfaces = new SortedSet<string>(StringComparer.Ordinal);

            if (method.HasBody)
            {
                foreach (Instruction instruction in method.Body.Instructions)
                {
                    TypeReference? candidate = instruction.OpCode.Code switch
                    {
                        Code.Newobj when instruction.Operand is MethodReference constructor => constructor.DeclaringType,
                        Code.Ldfld or Code.Ldsfld when instruction.Operand is FieldReference field => field.FieldType,
                        _ => null,
                    };
                    if (candidate is null || IsSystemNamespace(candidate))
                        continue;

                    TypeDefinition? candidateDefinition = TryResolve(candidate);
                    string candidateDisplay = CSharpTypeRenderer.RenderDisplayOpen(candidate);
                    if (candidateDefinition is not null && candidateDefinition.IsInterface)
                    {
                        interfaces.Add(candidateDisplay);
                        continue;
                    }

                    implementationTypes.Add(candidateDisplay);
                    if (candidateDefinition is null)
                        continue;

                    for (TypeDefinition? current = candidateDefinition; current is not null; current = current.BaseType is null ? null : TryResolve(current.BaseType))
                    {
                        foreach (InterfaceImplementation implementation in current.Interfaces)
                        {
                            TypeReference interfaceType = implementation.InterfaceType;
                            if (!IsSystemNamespace(interfaceType))
                                interfaces.Add(CSharpTypeRenderer.RenderDisplayOpen(interfaceType));
                        }

                        if (current.BaseType is null)
                            break;
                    }
                }
            }

            providers.Add(new ApiProviderInfo
            {
                ProviderAssembly = assemblyName,
                ProviderModUniqueId = modUniqueId,
                EntryType = type.FullName,
                GetApiMethod = method.Parameters.Count == 0 ? "GetApi()" : "GetApi(IModInfo)",
                ApiImplementationTypes = implementationTypes.ToArray(),
                ApiInterfaces = interfaces.ToArray(),
            });
        }
    }

    private static string? TryReadModUniqueId(string assemblyPath)
    {
        try
        {
            string? directory = Path.GetDirectoryName(assemblyPath);
            if (string.IsNullOrEmpty(directory))
                return null;
            string? manifestPath = FindManifestFile(directory);
            if (manifestPath is null)
                return null;

            using JsonDocument document = JsonDocument.Parse(
                ProxyManifestReader.ReadText(manifestPath),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            string? entryDll = TryGetStringProperty(root, "EntryDll");
            if (string.IsNullOrWhiteSpace(entryDll))
                return null;

            string entryFileName = entryDll.Replace('\\', '/').Split('/').Last();
            if (!string.Equals(entryFileName, Path.GetFileName(assemblyPath), StringComparison.OrdinalIgnoreCase))
                return null;

            return TryGetStringProperty(root, "UniqueID");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static string? FindManifestFile(string directory)
    {
        try
        {
            string exact = Path.Combine(directory, "manifest.json");
            if (File.Exists(exact))
                return exact;
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                if (string.Equals(Path.GetFileName(file), "manifest.json", StringComparison.OrdinalIgnoreCase))
                    return file;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return null;
    }

    private static string? TryGetStringProperty(JsonElement element, string name)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        }

        return null;
    }

    /// <summary>Collects the proxyable members of one closed interface (including base interfaces).</summary>
    private sealed class InterfaceCollector
    {
        private readonly ProxyAnalysis _owner;
        private readonly string _interfaceDisplayName;
        private readonly CSharpTypeContext _baseContext;
        private readonly HashSet<string> _visited = new(StringComparer.Ordinal);
        private readonly List<ApiMemberPlan> _members = [];

        public InterfaceCollector(ProxyAnalysis owner, string interfaceDisplayName, CSharpTypeContext baseContext)
        {
            this._owner = owner;
            this._interfaceDisplayName = interfaceDisplayName;
            this._baseContext = baseContext;
        }

        public IReadOnlyList<ApiMemberPlan> Members => this._members.OrderBy(member => member.DeclaringInterface, StringComparer.Ordinal)
            .ThenBy(member => member.Kind)
            .ThenBy(member => member.Name, StringComparer.Ordinal)
            .ThenBy(member => member.Signature, StringComparer.Ordinal)
            .ToArray();

        public IReadOnlyList<string> SkippedMembers { get; private set; } = [];

        public bool Collect(TypeReference closedInterface, TypeDefinition definition, IReadOnlyList<TypeReference> closedArguments, CancellationToken cancellationToken)
        {
            var skipped = new List<string>();
            bool ok = this.CollectInterface(closedInterface, definition, closedArguments, skipped, cancellationToken);
            skipped.Sort(StringComparer.Ordinal);
            this.SkippedMembers = skipped;
            return ok;
        }

        private bool CollectInterface(TypeReference closedInterface, TypeDefinition definition, IReadOnlyList<TypeReference> closedArguments, List<string> skipped, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string visitKey = closedInterface.FullName ?? definition.FullName;
            if (!this._visited.Add(visitKey))
                return true;

            var context = new CSharpTypeContext { TypeArguments = closedArguments, AssemblyAliases = this._baseContext.AssemblyAliases };
            string? interfaceExpression = CSharpTypeRenderer.RenderType(closedInterface, new CSharpTypeContext { AssemblyAliases = this._baseContext.AssemblyAliases }, global: true);
            if (interfaceExpression is null)
            {
                this._owner.ReportUnsupportedMember(this._interfaceDisplayName, $"The interface '{visitKey}' couldn't be rendered as a C# type expression.", isError: true);
                return false;
            }

            // Accessor methods are handled through their property/event declarations.
            var accessorMethods = new HashSet<MethodDefinition>();
            foreach (PropertyDefinition property in definition.Properties)
            {
                if (property.GetMethod is not null)
                    accessorMethods.Add(property.GetMethod);
                if (property.SetMethod is not null)
                    accessorMethods.Add(property.SetMethod);
                foreach (MethodDefinition other in property.OtherMethods)
                    accessorMethods.Add(other);
            }

            foreach (EventDefinition @event in definition.Events)
            {
                if (@event.AddMethod is not null)
                    accessorMethods.Add(@event.AddMethod);
                if (@event.RemoveMethod is not null)
                    accessorMethods.Add(@event.RemoveMethod);
                if (@event.InvokeMethod is not null)
                    accessorMethods.Add(@event.InvokeMethod);
                foreach (MethodDefinition other in @event.OtherMethods)
                    accessorMethods.Add(other);
            }

            // Methods
            foreach (MethodDefinition method in definition.Methods.OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => m.Parameters.Count).ThenBy(m => m.GenericParameters.Count))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (accessorMethods.Contains(method))
                    continue;
                if (!this.TryPlanMethod(method, interfaceExpression, context, out ApiMemberPlan? plan, out string? skippedReason, out bool unsupported))
                {
                    if (unsupported)
                        return false;
                    if (skippedReason is not null)
                        skipped.Add($"{method.Name} ({skippedReason})");
                    continue;
                }

                if (plan is not null)
                    this._members.Add(plan);
            }

            // Properties and indexers
            foreach (PropertyDefinition property in definition.Properties.OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Parameters.Count))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!this.TryPlanProperty(property, interfaceExpression, context, out ApiMemberPlan? plan, out string? skippedReason, out bool unsupported))
                {
                    if (unsupported)
                        return false;
                    if (skippedReason is not null)
                        skipped.Add($"{property.Name} ({skippedReason})");
                    continue;
                }

                if (plan is not null)
                    this._members.Add(plan);
            }

            // Events
            foreach (EventDefinition @event in definition.Events.OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!this.TryPlanEvent(@event, interfaceExpression, context, out ApiMemberPlan? plan, out string? skippedReason, out bool unsupported))
                {
                    if (unsupported)
                        return false;
                    if (skippedReason is not null)
                        skipped.Add($"{@event.Name} ({skippedReason})");
                    continue;
                }

                if (plan is not null)
                    this._members.Add(plan);
            }

            // Base interfaces (sorted by closed full name for deterministic output).
            var baseInterfaces = new List<(string Key, TypeReference Closed, TypeDefinition Definition, IReadOnlyList<TypeReference> Arguments)>();
            foreach (InterfaceImplementation implementation in definition.Interfaces)
            {
                TypeReference closedBase = ApplySubstitution(implementation.InterfaceType, context);
                TypeDefinition? baseDefinition = TryResolve(closedBase);
                if (baseDefinition is null)
                {
                    this._owner.ReportUnsupportedMember(
                        this._interfaceDisplayName,
                        $"Couldn't resolve base interface '{closedBase.FullName}' of '{visitKey}'. Add the declaring assembly directory with --search-dir.",
                        isError: true);
                    return false;
                }

                IReadOnlyList<TypeReference> baseArguments = closedBase is GenericInstanceType genericBase ? genericBase.GenericArguments.ToArray() : [];
                if (baseArguments.Count != baseDefinition.GenericParameters.Count)
                {
                    this._owner.ReportUnsupportedMember(
                        this._interfaceDisplayName,
                        $"Base interface '{closedBase.FullName}' of '{visitKey}' has a mismatched generic arity.",
                        isError: true);
                    return false;
                }

                baseInterfaces.Add((closedBase.FullName ?? baseDefinition.FullName, closedBase, baseDefinition, baseArguments));
            }

            foreach ((string _, TypeReference closedBase, TypeDefinition baseDefinition, IReadOnlyList<TypeReference> baseArguments) in baseInterfaces.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                if (!this.CollectInterface(closedBase, baseDefinition, baseArguments, skipped, cancellationToken))
                    return false;
            }

            return true;
        }

        private bool TryPlanMethod(MethodDefinition method, string interfaceExpression, CSharpTypeContext context, out ApiMemberPlan? plan, out string? skippedReason, out bool unsupported)
        {
            plan = null;
            skippedReason = null;
            unsupported = false;

            if (method.IsStatic)
            {
                if (method.IsAbstract)
                {
                    this._owner.ReportUnsupportedMember(this._interfaceDisplayName, $"Static abstract member '{method.Name}' on '{this._interfaceDisplayName}' can't be implemented by an instance proxy.", isError: true);
                    unsupported = true;
                }
                else
                {
                    skippedReason = "static member with default implementation";
                }

                return false;
            }

            if (method.HasBody)
            {
                skippedReason = "default interface member";
                return false;
            }

            if (!method.IsAbstract)
            {
                skippedReason = "non-abstract member";
                return false;
            }

            TypeReference returnType = UnwrapModifiers(method.ReturnType);
            bool returnsByRef = false;
            if (returnType is ByReferenceType byRefReturn)
            {
                returnsByRef = true;
                returnType = UnwrapModifiers(byRefReturn.ElementType);
            }

            string renderedReturn;
            if (!returnsByRef && returnType.MetadataType == MetadataType.Void)
            {
                renderedReturn = "void";
            }
            else if (!CSharpTypeRenderer.TryRenderType(returnType, context, global: true, out renderedReturn))
            {
                this._owner.ReportUnsupportedMember(this._interfaceDisplayName, $"Member '{method.Name}' on '{this._interfaceDisplayName}' uses an unsupported return type '{method.ReturnType.FullName}' (pointer or function pointer).", isError: true);
                unsupported = true;
                return false;
            }

            var parameters = new List<ApiParameterPlan>();
            var signature = new StringBuilder();
            signature.Append(returnsByRef ? "ref " : string.Empty).Append(DisplayType(returnType, context)).Append(' ').Append(CSharpTypeRenderer.EscapeIdentifier(method.Name));

            var typeParameters = new List<ApiTypeParameterPlan>();
            if (method.HasGenericParameters)
            {
                signature.Append('<');
                for (int i = 0; i < method.GenericParameters.Count; i++)
                {
                    if (i > 0)
                        signature.Append(", ");
                    signature.Append(CSharpTypeRenderer.EscapeIdentifier(method.GenericParameters[i].Name, "T"));
                }

                signature.Append('>');

                foreach (GenericParameter genericParameter in method.GenericParameters)
                {
                    var constraints = new List<string>();
                    bool isStruct = genericParameter.HasNotNullableValueTypeConstraint;
                    bool isClass = genericParameter.HasReferenceTypeConstraint;
                    bool hasNew = genericParameter.HasDefaultConstructorConstraint && !isStruct;
                    if (isStruct)
                        constraints.Add("struct");
                    else if (isClass)
                        constraints.Add("class");

                    foreach (GenericParameterConstraint constraint in genericParameter.Constraints)
                    {
                        TypeReference constraintType = constraint.ConstraintType;
                        string fullName = constraintType.FullName;
                        if (fullName is "System.ValueType" or "System.Object")
                            continue;
                        if (!CSharpTypeRenderer.TryRenderType(constraintType, context, global: true, out string renderedConstraint))
                        {
                            this._owner.ReportUnsupportedMember(this._interfaceDisplayName, $"Generic method '{method.Name}' on '{this._interfaceDisplayName}' has an unsupported constraint '{fullName}'.", isError: true);
                            unsupported = true;
                            return false;
                        }

                        constraints.Add(renderedConstraint);
                    }

                    if (hasNew)
                        constraints.Add("new()");

                    typeParameters.Add(new ApiTypeParameterPlan
                    {
                        Name = genericParameter.Name,
                        Constraints = constraints,
                    });
                }
            }

            signature.Append('(');
            if (!this.TryPlanParameters(method.Parameters, context, parameters, signature, isError: true, out unsupported))
                return false;
            signature.Append(')');

            if (typeParameters.Count > 0)
            {
                foreach (ApiTypeParameterPlan typeParameter in typeParameters)
                {
                    if (typeParameter.Constraints.Count == 0)
                        continue;
                    signature.Append(" where ").Append(CSharpTypeRenderer.EscapeIdentifier(typeParameter.Name, "T")).Append(" : ").Append(string.Join(", ", typeParameter.Constraints));
                }
            }

            if (returnsByRef)
            {
                this._owner.ReportUnsupportedMember(
                    this._interfaceDisplayName,
                    $"Member '{method.Name}' on '{this._interfaceDisplayName}' returns by reference; the generated proxy throws NotSupportedException for it.",
                    isError: false);
            }

            ApiValueConversion returnConversion = ApiValueConversion.None;
            string? returnAdapterType = null;
            if (!returnsByRef && returnType.MetadataType != MetadataType.Void)
                this._owner.TryGetAdapterConversion(returnType, context, out returnConversion, out returnAdapterType);

            plan = new ApiMemberPlan
            {
                Kind = ApiMemberKind.Method,
                Name = method.Name,
                DeclaringInterface = interfaceExpression,
                ReturnType = renderedReturn,
                Parameters = parameters,
                TypeParameters = typeParameters,
                ReturnsByRef = returnsByRef,
                Conversion = returnConversion,
                AdapterType = returnAdapterType,
                Signature = signature.ToString(),
            };
            return true;
        }

        private bool TryPlanProperty(PropertyDefinition property, string interfaceExpression, CSharpTypeContext context, out ApiMemberPlan? plan, out string? skippedReason, out bool unsupported)
        {
            plan = null;
            skippedReason = null;
            unsupported = false;

            MethodDefinition? getter = property.GetMethod;
            MethodDefinition? setter = property.SetMethod;

            if (!TryClassifyAccessor(getter, out bool hasGetter, out bool getterUnsupported))
            {
                if (getterUnsupported)
                {
                    unsupported = true;
                    this._owner.ReportUnsupportedMember(this._interfaceDisplayName, $"Static abstract property '{property.Name}' on '{this._interfaceDisplayName}' can't be implemented by an instance proxy.", isError: true);
                    return false;
                }

                if (getter is not null)
                    skippedReason = "default interface member";
            }

            if (!TryClassifyAccessor(setter, out bool hasSetter, out bool setterUnsupported))
            {
                if (setterUnsupported)
                {
                    unsupported = true;
                    this._owner.ReportUnsupportedMember(this._interfaceDisplayName, $"Static abstract property '{property.Name}' on '{this._interfaceDisplayName}' can't be implemented by an instance proxy.", isError: true);
                    return false;
                }

                if (setter is not null)
                    skippedReason = "default interface member";
            }

            if (!hasGetter && !hasSetter)
            {
                skippedReason ??= "no abstract accessor";
                return false;
            }

            if (skippedReason is not null)
                return false;

            TypeReference propertyType = UnwrapModifiers(property.PropertyType);
            bool returnsByRef = false;
            if (propertyType is ByReferenceType byRefProperty)
            {
                returnsByRef = true;
                propertyType = UnwrapModifiers(byRefProperty.ElementType);
            }

            if (!CSharpTypeRenderer.TryRenderType(propertyType, context, global: true, out string renderedType))
            {
                this._owner.ReportUnsupportedMember(this._interfaceDisplayName, $"Property '{property.Name}' on '{this._interfaceDisplayName}' uses an unsupported type '{property.PropertyType.FullName}'.", isError: true);
                unsupported = true;
                return false;
            }

            if (returnsByRef)
            {
                if (hasSetter)
                {
                    this._owner.ReportUnsupportedMember(this._interfaceDisplayName, $"Property '{property.Name}' on '{this._interfaceDisplayName}' has a by-reference getter and a setter, which can't be proxied.", isError: true);
                    unsupported = true;
                    return false;
                }

                this._owner.ReportUnsupportedMember(
                    this._interfaceDisplayName,
                    $"Property '{property.Name}' on '{this._interfaceDisplayName}' returns by reference; the generated proxy throws NotSupportedException for it.",
                    isError: false);
            }

            var parameters = new List<ApiParameterPlan>();
            var signature = new StringBuilder();
            if (returnsByRef)
                signature.Append("ref ");
            signature.Append(DisplayType(propertyType, context)).Append(' ');
            bool isIndexer = property.HasParameters;
            if (isIndexer)
            {
                signature.Append("this[");
                if (!this.TryPlanParameters(property.Parameters, context, parameters, signature, isError: true, out unsupported))
                    return false;
                signature.Append(']');
            }
            else
            {
                signature.Append(CSharpTypeRenderer.EscapeIdentifier(property.Name));
            }

            signature.Append(" { ");
            if (hasGetter)
                signature.Append("get; ");
            if (hasSetter)
                signature.Append("set; ");
            signature.Append('}');

            ApiValueConversion propertyConversion = ApiValueConversion.None;
            string? propertyAdapterType = null;
            if (hasGetter)
                this._owner.TryGetAdapterConversion(propertyType, context, out propertyConversion, out propertyAdapterType);

            plan = new ApiMemberPlan
            {
                Kind = ApiMemberKind.Property,
                Name = property.Name,
                DeclaringInterface = interfaceExpression,
                ReturnType = renderedType,
                Parameters = parameters,
                HasGetter = hasGetter,
                HasSetter = hasSetter,
                IsIndexer = isIndexer,
                ReturnsByRef = returnsByRef,
                Conversion = propertyConversion,
                AdapterType = propertyAdapterType,
                Signature = signature.ToString(),
            };
            return true;
        }

        private static bool TryClassifyAccessor(MethodDefinition? accessor, out bool usable, out bool unsupported)
        {
            usable = false;
            unsupported = false;
            if (accessor is null)
                return false;
            if (accessor.IsStatic)
            {
                unsupported = accessor.IsAbstract;
                return false;
            }

            if (accessor.HasBody || !accessor.IsAbstract)
                return false;

            usable = true;
            return true;
        }

        private bool TryPlanEvent(EventDefinition @event, string interfaceExpression, CSharpTypeContext context, out ApiMemberPlan? plan, out string? skippedReason, out bool unsupported)
        {
            plan = null;
            skippedReason = null;
            unsupported = false;

            bool addUsable = TryClassifyAccessor(@event.AddMethod, out bool hasAdd, out bool addUnsupported);
            bool removeUsable = TryClassifyAccessor(@event.RemoveMethod, out bool hasRemove, out bool removeUnsupported);
            if (!addUsable || !hasAdd || !removeUsable || !hasRemove)
            {
                if (addUnsupported || removeUnsupported)
                {
                    this._owner.ReportUnsupportedMember(this._interfaceDisplayName, $"Static abstract event '{@event.Name}' on '{this._interfaceDisplayName}' can't be implemented by an instance proxy.", isError: true);
                    unsupported = true;
                    return false;
                }

                skippedReason = "default interface member";
                return false;
            }

            TypeReference eventType = UnwrapModifiers(@event.EventType);
            if (!CSharpTypeRenderer.TryRenderType(eventType, context, global: true, out string renderedType))
            {
                this._owner.ReportUnsupportedMember(this._interfaceDisplayName, $"Event '{@event.Name}' on '{this._interfaceDisplayName}' uses an unsupported type '{@event.EventType.FullName}'.", isError: true);
                unsupported = true;
                return false;
            }

            plan = new ApiMemberPlan
            {
                Kind = ApiMemberKind.Event,
                Name = @event.Name,
                DeclaringInterface = interfaceExpression,
                ReturnType = renderedType,
                Signature = "event " + DisplayType(eventType, context) + " " + CSharpTypeRenderer.EscapeIdentifier(@event.Name),
            };
            return true;
        }

        private bool TryPlanParameters(Collection<ParameterDefinition> source, CSharpTypeContext context, List<ApiParameterPlan> parameters, StringBuilder signature, bool isError, out bool unsupported)
        {
            unsupported = false;
            for (int i = 0; i < source.Count; i++)
            {
                ParameterDefinition parameter = source[i];
                if (i > 0)
                    signature.Append(", ");

                TypeReference parameterType = UnwrapModifiers(parameter.ParameterType);
                ApiParameterModifier modifier = ApiParameterModifier.None;
                string modifierText = string.Empty;
                if (parameterType is ByReferenceType byRef)
                {
                    bool isIn = !parameter.IsOut && (parameter.IsIn || HasInModifier(parameter.ParameterType));
                    modifier = parameter.IsOut ? ApiParameterModifier.Out : isIn ? ApiParameterModifier.In : ApiParameterModifier.Ref;
                    modifierText = modifier switch
                    {
                        ApiParameterModifier.Out => "out ",
                        ApiParameterModifier.In => "in ",
                        _ => "ref ",
                    };
                    parameterType = UnwrapModifiers(byRef.ElementType);
                }

                if (!CSharpTypeRenderer.TryRenderType(parameterType, context, global: true, out string renderedType))
                {
                    this._owner.ReportUnsupportedMember(this._interfaceDisplayName, $"Parameter '{parameter.Name}' at position {i} uses an unsupported type '{parameter.ParameterType.FullName}' (pointer or function pointer).", isError: isError);
                    unsupported = true;
                    return false;
                }

                ApiValueConversion parameterConversion = ApiValueConversion.None;
                string? parameterAdapterType = null;
                if (modifier is ApiParameterModifier.Ref or ApiParameterModifier.Out)
                    this._owner.TryGetAdapterConversion(parameterType, context, out parameterConversion, out parameterAdapterType);

                string parameterName = string.IsNullOrWhiteSpace(parameter.Name) ? "arg" + i : parameter.Name;
                parameterName = MakeUniqueParameterName(parameterName, parameters);
                parameters.Add(new ApiParameterPlan
                {
                    Name = parameterName,
                    Type = renderedType,
                    Modifier = modifier,
                    IsOptional = parameter.IsOptional,
                    Conversion = parameterConversion,
                    AdapterType = parameterAdapterType,
                });

                signature.Append(modifierText).Append(DisplayType(parameterType, context)).Append(' ').Append(CSharpTypeRenderer.EscapeIdentifier(parameterName, "arg" + i));
                if (parameter.IsOptional)
                    signature.Append(" = default");
            }

            return true;
        }

        private static string MakeUniqueParameterName(string rawName, List<ApiParameterPlan> existing)
        {
            string name = rawName;
            if (name.StartsWith("__proxy", StringComparison.Ordinal))
                name = "arg" + name;

            string candidate = name;
            int suffix = 2;
            while (existing.Any(parameter => string.Equals(parameter.Name, candidate, StringComparison.Ordinal)))
            {
                candidate = name + "_" + suffix;
                suffix++;
            }

            return candidate;
        }

        private static string DisplayType(TypeReference type, CSharpTypeContext context)
            => CSharpTypeRenderer.RenderType(type, context, global: false) ?? CSharpTypeRenderer.RenderDisplay(type);

        private static TypeReference UnwrapModifiers(TypeReference type)
        {
            while (true)
            {
                switch (type)
                {
                    case RequiredModifierType required:
                        type = required.ElementType;
                        continue;
                    case OptionalModifierType optional:
                        type = optional.ElementType;
                        continue;
                    case PinnedType pinned:
                        type = pinned.ElementType;
                        continue;
                    case SentinelType sentinel:
                        type = sentinel.ElementType;
                        continue;
                }

                return type;
            }
        }

        private static bool HasInModifier(TypeReference type)
        {
            for (int guard = 0; guard < 16 && type is RequiredModifierType required; guard++)
            {
                string name = required.ModifierType.FullName;
                if (name is "System.Runtime.InteropServices.InAttribute" or "System.Runtime.CompilerServices.IsReadOnlyAttribute")
                    return true;
                type = required.ElementType;
            }

            return false;
        }

        internal static TypeReference ApplySubstitution(TypeReference type, CSharpTypeContext context)
        {
            switch (type)
            {
                case GenericParameter { Type: GenericParameterType.Type } parameter
                    when context.TypeArguments is not null && parameter.Position >= 0 && parameter.Position < context.TypeArguments.Count:
                    return context.TypeArguments[parameter.Position];

                case GenericInstanceType generic:
                    var instance = new GenericInstanceType(generic.ElementType);
                    foreach (TypeReference argument in generic.GenericArguments)
                        instance.GenericArguments.Add(ApplySubstitution(argument, context));
                    return instance;

                case ArrayType array:
                    return new ArrayType(ApplySubstitution(array.ElementType, context));

                case ByReferenceType byRef:
                    return new ByReferenceType(ApplySubstitution(byRef.ElementType, context));

                case RequiredModifierType required:
                    return new RequiredModifierType(required.ModifierType, ApplySubstitution(required.ElementType, context));

                case OptionalModifierType optional:
                    return new OptionalModifierType(optional.ModifierType, ApplySubstitution(optional.ElementType, context));

                case PinnedType pinned:
                    return new PinnedType(ApplySubstitution(pinned.ElementType, context));

                default:
                    return type;
            }
        }
    }
}
