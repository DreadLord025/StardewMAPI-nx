using System.Reflection;

namespace HarmonyLib;

public enum MethodType
{
    Normal = 0,
    Getter = 1,
    Setter = 2,
    Constructor = 3,
    StaticConstructor = 4,
    Enumerator = 5,
    Async = 6,
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Assembly, AllowMultiple = true)]
public class HarmonyAttribute : Attribute
{
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Assembly, AllowMultiple = true)]
public class HarmonyPatch : HarmonyAttribute
{
    public HarmonyPatch()
    {
    }

    public HarmonyPatch(Type declaringType)
    {
    }

    public HarmonyPatch(Type declaringType, string methodName)
    {
    }

    public HarmonyPatch(Type declaringType, string methodName, params Type[] argumentTypes)
    {
    }

    public HarmonyPatch(string methodName)
    {
    }

    public HarmonyPatch(string typeName, string methodName)
    {
    }

    public HarmonyPatch(Type declaringType, MethodType methodType)
    {
    }

    public HarmonyPatch(Type declaringType, string methodName, MethodType methodType)
    {
    }

    public HarmonyPatch(string typeName, string methodName, MethodType methodType)
    {
    }
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public class HarmonyPrefix : HarmonyAttribute
{
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public class HarmonyPostfix : HarmonyAttribute
{
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public class HarmonyTranspiler : HarmonyAttribute
{
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public class HarmonyFinalizer : HarmonyAttribute
{
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public class HarmonyReversePatch : HarmonyAttribute
{
}

public class HarmonyMethod
{
    public HarmonyMethod()
    {
    }

    public HarmonyMethod(Type methodType)
    {
    }

    public HarmonyMethod(Type methodType, string methodName, Type[]? argumentTypes = null)
    {
    }
}

public static class AccessTools
{
    public static object? FieldRefAccess(string fieldName) => null;

    public static MethodInfo? Method(Type type, string name, Type[]? parameters = null, Type[]? generics = null) =>
        type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
}

public class Harmony
{
    public Harmony(string id)
    {
    }

    public void PatchAll()
    {
    }

    public void PatchAll(Type type)
    {
    }

    public void Patch(MethodBase original, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null, HarmonyMethod? transpiler = null, HarmonyMethod? finalizer = null)
    {
    }

    public void Unpatch(MethodBase original)
    {
    }

    public void UnpatchAll(string? harmonyID = null)
    {
    }

    public void UnpatchSelf()
    {
    }
}
