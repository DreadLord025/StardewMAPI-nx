using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using HarmonyLib;

namespace StardewMAPI.Nx.TranspilerHost;

internal sealed class TranspilerHostException : Exception
{
    public TranspilerHostException(string stage, string message, string? transpiler = null, Exception? inner = null)
        : base(message, inner)
    {
        Stage = stage;
        Transpiler = transpiler;
    }

    public string Stage { get; }

    public string? Transpiler { get; }
}

/// <summary>
/// Isolated load context for one job: resolves probe assemblies from explicit directories, maps any
/// <c>0Harmony</c> request (2.2.2.0, 2.3.3.0, ...) to the single real Harmony 2.3.3 loaded in the
/// default context (so mods and the worker share CodeInstruction type identity), and leaves
/// platform assemblies to the default context.
/// </summary>
internal sealed class TranspilerJobLoadContext : AssemblyLoadContext
{
    private static readonly HashSet<string> PlatformAssemblies = BuildPlatformAssemblySet();

    private readonly List<string> _probeDirectories;
    private readonly Assembly _harmonyAssembly;
    private readonly Dictionary<string, Assembly> _resolved = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> ProbeDirectories => _probeDirectories;

    public TranspilerJobLoadContext(string name, IEnumerable<string> probeDirectories, Assembly harmonyAssembly)
        : base(name, isCollectible: false)
    {
        _probeDirectories = probeDirectories
            .Where(static directory => !string.IsNullOrWhiteSpace(directory))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        _harmonyAssembly = harmonyAssembly;
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        string? name = assemblyName.Name;
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (string.Equals(name, "0Harmony", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "Lib.Harmony", StringComparison.OrdinalIgnoreCase))
        {
            return _harmonyAssembly;
        }

        if (PlatformAssemblies.Contains(name))
        {
            return null;
        }

        lock (_resolved)
        {
            if (_resolved.TryGetValue(name, out Assembly? cached))
            {
                return cached;
            }

            foreach (string directory in _probeDirectories)
            {
                string candidate = Path.Combine(directory, name + ".dll");
                if (File.Exists(candidate))
                {
                    Assembly loaded = LoadFromAssemblyPath(candidate);
                    _resolved[name] = loaded;
                    return loaded;
                }
            }
        }

        return null;
    }

    private static HashSet<string> BuildPlatformAssemblySet()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (string path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                names.Add(Path.GetFileNameWithoutExtension(path));
            }
        }

        names.Add("mscorlib");
        names.Add("netstandard");
        return names;
    }
}

internal sealed record ResolvedTranspiler(TranspilerJobItem Item, MethodInfo Method)
{
    public string DisplayName => $"{Method.DeclaringType!.FullName!.Replace('+', '/')}:{Method.Name}";
}

/// <summary>No-op dynamic proxy used to seed null static <c>StardewModdingAPI.IMonitor</c> members before invoking transpilers.</summary>
public class NoOpMonitorProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Type? returnType = targetMethod?.ReturnType;
        if (returnType is null || returnType == typeof(void))
        {
            return null;
        }

        if (returnType == typeof(string))
        {
            return "";
        }

        return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
    }
}

internal static class TranspilerInvoker
{
    /// <summary>
    /// Invokes one transpiler the way Harmony's <c>CodeTranspiler.GetResult</c> does: parameters are
    /// bound by type (ILGenerator, MethodBase, IEnumerable&lt;CodeInstruction&gt;), a null return keeps the
    /// previous instruction list, and the returned sequence is materialized and size-capped.
    /// </summary>
    public static (List<CodeInstruction> Instructions, bool ReturnedNull) Invoke(
        ResolvedTranspiler transpiler,
        List<CodeInstruction> current,
        ILGenerator generator,
        MethodBase original,
        int maxInstructions)
    {
        MethodInfo method = transpiler.Method;
        ParameterInfo[] parameters = method.GetParameters();
        var arguments = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            Type parameterType = parameters[i].ParameterType;
            if (typeof(ILGenerator).IsAssignableFrom(parameterType))
            {
                arguments[i] = generator;
            }
            else if (typeof(MethodBase).IsAssignableFrom(parameterType))
            {
                arguments[i] = original;
            }
            else if (typeof(IEnumerable<CodeInstruction>).IsAssignableFrom(parameterType))
            {
                if (!parameterType.IsAssignableFrom(typeof(List<CodeInstruction>)))
                {
                    throw new TranspilerHostException(
                        "bind",
                        $"transpiler '{transpiler.DisplayName}' parameter '{parameters[i].Name}' has type '{ReflectionTypeNames.Friendly(parameterType)}', which is not compatible with List<CodeInstruction>",
                        transpiler.DisplayName);
                }

                arguments[i] = current;
            }
            else
            {
                throw new TranspilerHostException(
                    "bind",
                    $"transpiler '{transpiler.DisplayName}' parameter '{parameters[i].Name}' of type '{ReflectionTypeNames.Friendly(parameterType)}' is not a Harmony transpiler parameter (supported: IEnumerable<CodeInstruction>, ILGenerator, MethodBase)",
                    transpiler.DisplayName);
            }
        }

        object? returned;
        try
        {
            returned = method.Invoke(null, arguments);
        }
        catch (TargetInvocationException ex)
        {
            Exception inner = ex.InnerException ?? ex;
            string chain = DescribeExceptionChain(inner);
            throw new TranspilerHostException(
                "invoke",
                $"transpiler '{transpiler.DisplayName}' threw {inner.GetType().Name}: {inner.Message}{(chain.Length == 0 ? "" : $" ({chain})")}",
                transpiler.DisplayName,
                inner);
        }

        if (returned is null)
        {
            // Harmony semantics: a transpiler returning null leaves the previous instruction list unchanged.
            return (current, true);
        }

        if (returned is not IEnumerable enumerable)
        {
            throw new TranspilerHostException(
                "return",
                $"transpiler '{transpiler.DisplayName}' returned '{returned.GetType().FullName}', which is not an IEnumerable<CodeInstruction>",
                transpiler.DisplayName);
        }

        var result = new List<CodeInstruction>();
        try
        {
            foreach (object? item in enumerable)
            {
                if (item is not CodeInstruction instruction)
                {
                    throw new TranspilerHostException(
                        "return",
                        $"transpiler '{transpiler.DisplayName}' returned a sequence containing '{(item is null ? "null" : item.GetType().FullName)}' instead of CodeInstruction",
                        transpiler.DisplayName);
                }

                if (result.Count >= maxInstructions)
                {
                    throw new TranspilerHostException(
                        "return",
                        $"transpiler '{transpiler.DisplayName}' produced more than {maxInstructions} instructions (limit exceeded)",
                        transpiler.DisplayName);
                }

                result.Add(instruction);
            }
        }
        catch (TranspilerHostException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new TranspilerHostException(
                "enumerate",
                $"enumerating the result of transpiler '{transpiler.DisplayName}' threw {ex.GetType().Name}: {ex.Message}",
                transpiler.DisplayName,
                ex);
        }

        return (result, false);
    }

    /// <summary>Innermost exception messages (for example a <c>TypeInitializationException</c> cause).</summary>
    private static string DescribeExceptionChain(Exception exception)
    {
        var parts = new List<string>();
        Exception? current = exception.InnerException;
        while (current is not null && parts.Count < 4)
        {
            parts.Add($"{current.GetType().Name}: {current.Message}");
            current = current.InnerException;
        }

        return string.Join(" -> ", parts);
    }
}

internal static class TranspilerRunner
{
    public static TranspilerResult Run(TranspilerJob job)
    {
        var result = new TranspilerResult
        {
            HarmonyVersion = typeof(Harmony).Assembly.GetName().Version?.ToString(),
            Runtime = Environment.Version.ToString(),
        };

        try
        {
            if (Environment.Version.Major != 8)
            {
                throw new TranspilerHostException(
                    "runtime",
                    $"the offline transpiler host requires the .NET 8 runtime (Lib.Harmony 2.3.3 / MonoMod CecilILGenerator does not support .NET {Environment.Version.Major}+ where System.Reflection.Emit.LocalBuilder is abstract); current runtime {Environment.Version}");
            }

            if (string.IsNullOrWhiteSpace(job.TargetAssembly) || !File.Exists(job.TargetAssembly))
            {
                throw new TranspilerHostException("job", $"target assembly not found: '{job.TargetAssembly}'");
            }

            Assembly harmonyAssembly = typeof(Harmony).Assembly;
            var probeDirectories = job.ProbeDirectories
                .Where(static directory => !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                .ToList();
            string? targetDirectory = Path.GetDirectoryName(Path.GetFullPath(job.TargetAssembly));
            if (targetDirectory is not null)
            {
                probeDirectories.Add(targetDirectory);
            }

            string? workerDirectory = Path.GetDirectoryName(harmonyAssembly.Location);
            if (workerDirectory is not null)
            {
                probeDirectories.Add(workerDirectory);
            }

            var context = new TranspilerJobLoadContext("transpiler-job", probeDirectories, harmonyAssembly);
            Assembly targetAssembly = context.LoadFromAssemblyPath(Path.GetFullPath(job.TargetAssembly));
            string targetTypeName = (job.TargetType ?? "").Replace('/', '+');
            Type? targetType = targetAssembly.GetType(targetTypeName, throwOnError: false);
            if (targetType is null)
            {
                throw new TranspilerHostException(
                    "resolve-target",
                    $"target type '{job.TargetType}' was not found in assembly '{targetAssembly.GetName().Name}'");
            }

            MethodBase targetMethod = ResolveTargetMethod(targetType, job);

            var modAssemblies = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
            var transpilers = new List<ResolvedTranspiler>();
            foreach (TranspilerJobItem item in job.Transpilers)
            {
                string display = $"{item.Type}:{item.Method}";
                if (string.IsNullOrWhiteSpace(item.Assembly) || !File.Exists(item.Assembly))
                {
                    throw new TranspilerHostException("resolve-transpiler", $"transpiler assembly not found: '{item.Assembly}'", display);
                }

                string assemblyPath = Path.GetFullPath(item.Assembly);
                if (!modAssemblies.TryGetValue(assemblyPath, out Assembly? modAssembly))
                {
                    modAssembly = context.LoadFromAssemblyPath(assemblyPath);
                    modAssemblies[assemblyPath] = modAssembly;
                }

                transpilers.Add(new ResolvedTranspiler(item, ResolveTranspiler(context, modAssembly, item)));
            }

            ILGenerator generator;
            List<CodeInstruction> instructions;
            try
            {
                generator = PatchProcessor.CreateILGenerator(targetMethod);
                instructions = PatchProcessor.GetOriginalInstructions(targetMethod, generator);
            }
            catch (Exception ex) when (ex is not TranspilerHostException)
            {
                throw new TranspilerHostException(
                    "read-il",
                    $"Harmony could not read the original IL of '{targetMethod.DeclaringType?.FullName}::{targetMethod.Name}': {ex.GetType().Name}: {ex.Message}",
                    inner: ex);
            }

            int maxInstructions = job.MaxInstructions > 0 ? job.MaxInstructions : TranspilerProtocol.DefaultMaxInstructions;
            foreach (Assembly modAssembly in modAssemblies.Values.Distinct())
            {
                SeedStaticMonitors(modAssembly);
            }

            foreach (ResolvedTranspiler transpiler in transpilers)
            {
                int before = instructions.Count;
                var (next, returnedNull) = TranspilerInvoker.Invoke(transpiler, instructions, generator, targetMethod, maxInstructions);
                result.Steps.Add(new TranspilerStep
                {
                    Transpiler = transpiler.DisplayName,
                    Before = before,
                    After = next.Count,
                    ReturnedNull = returnedNull,
                });
                instructions = next;
            }

            var serializer = new IlSerializer(transpilers.Count > 0 ? transpilers[^1].DisplayName : "chain");
            result.Instructions = serializer.Serialize(instructions);
            result.Locals = serializer.Locals;
            result.Success = true;
            return result;
        }
        catch (TranspilerHostException ex)
        {
            result.Success = false;
            result.Error = new TranspilerError
            {
                Stage = ex.Stage,
                Message = ex.Message,
                Detail = ex.InnerException?.ToString() ?? ex.StackTrace,
                Transpiler = ex.Transpiler,
            };
            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = new TranspilerError { Stage = "internal", Message = ex.Message, Detail = ex.ToString() };
            return result;
        }
    }

    /// <summary>
    /// Seeds null static fields/properties typed <c>StardewModdingAPI.IMonitor</c> in a mod assembly with a
    /// no-op proxy so transpilers that log through a static Monitor/MonitorObject do not NRE in the host.
    /// </summary>
    private static void SeedStaticMonitors(Assembly assembly)
    {
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(static t => t is not null).ToArray()!;
        }
        catch (Exception)
        {
            return;
        }

        const BindingFlags Flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (Type type in types)
        {
            foreach (FieldInfo field in type.GetFields(Flags))
            {
                if (!IsMonitorType(field.FieldType))
                {
                    continue;
                }

                try
                {
                    if (field.GetValue(null) is null)
                    {
                        field.SetValue(null, CreateMonitorProxy(field.FieldType));
                    }
                }
                catch (Exception)
                {
                    // Best-effort seed; one failing field/cctor must not abort transpiling.
                }
            }

            foreach (PropertyInfo property in type.GetProperties(Flags))
            {
                if (!IsMonitorType(property.PropertyType) || property.GetMethod is null || property.SetMethod is null)
                {
                    continue;
                }

                try
                {
                    if (property.GetValue(null) is null)
                    {
                        property.SetValue(null, CreateMonitorProxy(property.PropertyType));
                    }
                }
                catch (Exception)
                {
                    // Best-effort seed.
                }
            }
        }
    }

    private static bool IsMonitorType(Type type) =>
        string.Equals(type.FullName, "StardewModdingAPI.IMonitor", StringComparison.Ordinal);

    private static object CreateMonitorProxy(Type monitorInterface) =>
        DispatchProxy.Create(monitorInterface, typeof(NoOpMonitorProxy));

    private static MethodBase ResolveTargetMethod(Type targetType, TranspilerJob job)
    {
            const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            string name = job.TargetMethod ?? "";
            List<string> expectedParameters = job.TargetParameters ?? [];
            // Constructor targets (.ctor/.cctor) are supported by the Patcher (MethodType.Constructor /
            // StaticConstructor); Type.GetMethods never returns constructors, so resolve them explicitly.
            List<MethodBase> candidates;
            if (name == ".ctor")
            {
                candidates = targetType.GetConstructors(Flags).Cast<MethodBase>().ToList();
            }
            else if (name == ".cctor")
            {
                ConstructorInfo? staticConstructor = targetType.TypeInitializer;
                candidates = staticConstructor is null ? [] : [staticConstructor];
            }
            else
            {
                candidates = targetType.GetMethods(Flags).Where(method => method.Name == name).Cast<MethodBase>().ToList();
            }

            List<MethodBase> matches = candidates.Where(method => ParametersMatch(method, expectedParameters)).ToList();
            if (matches.Count == 0 && job.TargetMetadataToken != 0)
            {
                matches = candidates.Where(method => SafeToken(method) == job.TargetMetadataToken).ToList();
            }

            if (matches.Count > 1 && job.TargetMetadataToken != 0)
            {
                matches = matches.Where(method => SafeToken(method) == job.TargetMetadataToken).ToList();
            }

            string signature = $"{targetType.FullName}::{name}({string.Join(",", expectedParameters)})";
            if (matches.Count == 0)
            {
                throw new TranspilerHostException(
                    "resolve-target",
                    $"target method '{signature}' was not found in '{targetType.Assembly.GetName().Name}' ({candidates.Count} overload(s) with that name)");
            }

            if (matches.Count > 1)
            {
                throw new TranspilerHostException(
                    "resolve-target",
                    $"target method '{signature}' is ambiguous ({matches.Count} overloads match)");
            }

            MethodBase method = matches[0];
            if (method.GetMethodBody() is null)
            {
                throw new TranspilerHostException("resolve-target", $"target method '{signature}' has no IL body");
            }

            return method;
        }

    private static MethodInfo ResolveTranspiler(TranspilerJobLoadContext context, Assembly assembly, TranspilerJobItem item)
    {
        string display = $"{item.Type}:{item.Method}";
        string typeName = (item.Type ?? "").Replace('/', '+');
        Type? type = assembly.GetType(typeName, throwOnError: false);
        if (type is null)
        {
            // The type may live in a companion assembly next to the scanned mod DLL (or beside a
            // referenced one); try those before failing, and report the real reflection error.
            type = FindTypeInProbeAssemblies(context, assembly, typeName);
        }

        if (type is null)
        {
            string reason;
            try
            {
                assembly.GetType(typeName, throwOnError: true);
                reason = "was not found";
            }
            catch (TypeLoadException ex)
            {
                reason = $"could not be loaded: {ex.Message}";
            }
            catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException or IOException)
            {
                reason = $"could not be loaded (missing dependency?): {ex.GetType().Name}: {ex.Message}";
            }

            throw new TranspilerHostException(
                "resolve-transpiler",
                $"transpiler type '{item.Type}' {reason} in assembly '{assembly.GetName().Name}'",
                display);
        }

        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        List<MethodInfo> candidates = type.GetMethods(Flags).Where(method => method.Name == item.Method).ToList();
        List<string> expectedParameters = item.ParameterTypes ?? [];
        List<MethodInfo> matches;
        if (expectedParameters.Count == 0 && candidates.Count == 1)
        {
            matches = candidates;
        }
        else
        {
            matches = candidates.Where(method => ParametersMatch(method, expectedParameters)).ToList();
        }

        if (matches.Count == 0)
        {
            throw new TranspilerHostException(
                "resolve-transpiler",
                $"transpiler method '{display}' was not found (candidates: {candidates.Count}, expected parameters: ({string.Join(", ", expectedParameters)}))",
                display);
        }

        if (matches.Count > 1)
        {
            throw new TranspilerHostException(
                "resolve-transpiler",
                $"transpiler method '{display}' is ambiguous ({matches.Count} overloads match)",
                display);
        }

        MethodInfo method = matches[0];
        if (!method.IsStatic)
        {
            throw new TranspilerHostException(
                "resolve-transpiler",
                $"Harmony requires static patch methods (transpiler '{display}' is not static)",
                display);
        }

        if (method.ContainsGenericParameters)
        {
            throw new TranspilerHostException(
                "resolve-transpiler",
                $"generic transpiler methods are not supported ('{display}')",
                display);
        }

        return method;
    }

    private static Type? FindTypeInProbeAssemblies(TranspilerJobLoadContext context, Assembly declaringAssembly, string typeName)
    {
        string? declaringPath = declaringAssembly.Location;
        foreach (string directory in context.ProbeDirectories)
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly).OrderBy(static p => p, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string file in files)
            {
                if (!string.IsNullOrEmpty(declaringPath) && string.Equals(Path.GetFullPath(file), Path.GetFullPath(declaringPath), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    Assembly candidate = context.LoadFromAssemblyPath(Path.GetFullPath(file));
                    Type? found = candidate.GetType(typeName, throwOnError: false);
                    if (found is not null)
                    {
                        return found;
                    }
                }
                catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or FileNotFoundException or TypeLoadException or IOException)
                {
                    // Not a managed assembly, already loaded, or missing a dependency: keep searching.
                }
            }
        }

        return null;
    }

    private static bool ParametersMatch(MethodBase method, IReadOnlyList<string> expected)
    {
        ParameterInfo[] parameters = method.GetParameters();
        if (parameters.Length != expected.Count)
        {
            return false;
        }

        for (int i = 0; i < parameters.Length; i++)
        {
            string actual;
            try
            {
                actual = ReflectionTypeNames.Friendly(parameters[i].ParameterType);
            }
            catch (NotSupportedException)
            {
                continue;
            }

            if (!string.Equals(actual, expected[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static int SafeToken(MemberInfo member)
    {
        try
        {
            return member.MetadataToken;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            return 0;
        }
    }
}
