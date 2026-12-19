using System.Reflection;
using System.Runtime.Loader;

namespace StardewMAPI.Nx.GamePatcher.Tests;

/// <summary>
/// Loads a patched fixture assembly into a collectible <see cref="AssemblyLoadContext"/> so its methods can be
/// executed and observed through reflection without colliding with the unpatched fixture reference.
/// </summary>
internal sealed class PatchedAssembly : IDisposable
{
    private readonly AssemblyLoadContext _loadContext;

    private PatchedAssembly(string path, AssemblyLoadContext loadContext, Assembly assembly)
    {
        Path = path;
        _loadContext = loadContext;
        Assembly = assembly;
    }

    public string Path { get; }

    public Assembly Assembly { get; }

    public static PatchedAssembly Load(string path) => Load(path, isCollectible: true);

    public static PatchedAssembly Load(string assemblyPath, bool isCollectible)
    {
        var context = new FixtureLoadContext(isCollectible);
        Assembly assembly = context.LoadFromAssemblyPath(System.IO.Path.GetFullPath(assemblyPath));
        return new PatchedAssembly(assemblyPath, context, assembly);
    }

    public Type Type(string fullName)
    {
        Type? type = Assembly.GetType(fullName, throwOnError: false);
        if (type is null)
        {
            throw new InvalidOperationException($"Type '{fullName}' was not found in '{Path}'.");
        }

        return type;
    }

    public object? GetStaticField(string typeName, string fieldName)
    {
        FieldInfo field = Type(typeName).GetField(fieldName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Static field '{typeName}.{fieldName}' was not found.");
        return field.GetValue(null);
    }

    public void SetStaticField(string typeName, string fieldName, object? value)
    {
        FieldInfo field = Type(typeName).GetField(fieldName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Static field '{typeName}.{fieldName}' was not found.");
        field.SetValue(null, value);
    }

    public int GetStaticInt(string typeName, string fieldName) =>
        Convert.ToInt32(GetStaticField(typeName, fieldName), System.Globalization.CultureInfo.InvariantCulture);

    public object CreateInstance(string typeName, params object?[]? args) =>
        Activator.CreateInstance(Type(typeName), args ?? [])!;

    public object? InvokeStatic(string typeName, string methodName, params object?[]? args) =>
        InvokeMethod(Type(typeName), methodName, isStatic: true, instance: null, args ?? []);

    public object? Invoke(object instance, string methodName, params object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return InvokeMethod(instance.GetType(), methodName, isStatic: false, instance, args ?? []);
    }

    public static object? InvokeMethod(Type type, string methodName, bool isStatic, object? instance, object?[] args)
    {
        BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
        List<MethodInfo> candidates = type.GetMethods(flags)
            .Where(method => method.Name == methodName && method.GetParameters().Length == args.Length)
            .ToList();
        if (candidates.Count == 0)
        {
            throw new MissingMethodException(type.FullName, methodName);
        }

        MethodInfo selected = candidates[0];
        if (candidates.Count > 1)
        {
            selected = candidates.First(candidate => ArgumentsMatch(candidate.GetParameters(), args));
        }

        return selected.Invoke(instance, args);
    }

    private static bool ArgumentsMatch(ParameterInfo[] parameters, object?[] args)
    {
        for (int i = 0; i < parameters.Length; i++)
        {
            object? argument = args[i];
            if (argument is null)
            {
                Type parameterType = parameters[i].ParameterType;
                if (parameterType.IsValueType && Nullable.GetUnderlyingType(parameterType) is null)
                {
                    return false;
                }
            }
            else if (!parameters[i].ParameterType.IsInstanceOfType(argument))
            {
                return false;
            }
        }

        return true;
    }

    public void Dispose()
    {
        if (_loadContext.IsCollectible)
        {
            _loadContext.Unload();
        }
    }

    private sealed class FixtureLoadContext : AssemblyLoadContext
    {
        public FixtureLoadContext(bool isCollectible)
            : base("FixtureGamePatched", isCollectible)
        {
        }

        // Returning null falls back to the default context for BCL assemblies; the fixture is self-contained.
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }
}
