using Mono.Cecil;

namespace StardewMAPI.Nx.Analyzer.Internal;

internal readonly record struct UnsupportedApiMatch(string Api, string Category, string Description);

internal static class ApiNameScanner
{
    private static readonly HashSet<string> DynamicHarmonyMethods = new(StringComparer.Ordinal)
    {
        "Patch",
        "PatchAll",
        "PatchAllUncategorized",
        "PatchCategory",
        "Unpatch",
        "UnpatchAll",
        "UnpatchSelf",
        "UnpatchCategory",
        "ReversePatch",
    };

    private static readonly HashSet<string> WindowsNativeModules = new(StringComparer.OrdinalIgnoreCase)
    {
        "advapi32", "bcrypt", "bthprops", "cfgmgr32", "combase", "comctl32", "comdlg32", "crypt32",
        "dbghelp", "dnsapi", "dwmapi", "gdi32", "glu32", "hid", "imm32", "iphlpapi", "kernel32",
        "mpr", "msvcrt", "ncrypt", "netapi32", "normaliz", "ntdll", "ole32", "oleaut32", "opengl32",
        "propsys", "psapi", "rpcrt4", "samcli", "secur32", "setupapi", "shell32", "shlwapi", "ucrtbase",
        "user32", "userenv", "uxtheme", "vcruntime140", "version", "winhttp", "wininet", "winmm",
        "winspool", "winspool.drv", "wldap32", "ws2_32", "wsock32", "wtsapi32", "xinput",
        "xinput1_3", "xinput1_4", "xinput9_1_0",
    };

    private static readonly string[] DirectXNativePrefixes =
    [
        "d2d1", "d3d", "dcomp", "ddraw", "dinput", "dsound", "dwrite", "dxgi", "x3daudio", "xaudio2",
    ];

    private static readonly string[] DirectXNamespacePrefixes =
    [
        "Microsoft.DirectX", "SharpDX", "SlimDX", "Vortice.D3D", "Vortice.DirectX",
    ];

    public static bool IsSmapiAssemblyName(string name) =>
        name.Equals("StardewModdingAPI", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("StardewModdingAPI.", StringComparison.OrdinalIgnoreCase)
        || name.Equals("SwitchSMAPI", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("SwitchSMAPI.", StringComparison.OrdinalIgnoreCase);

    public static bool IsSmapiTypeName(string fullName) =>
        fullName.StartsWith("StardewModdingAPI.", StringComparison.Ordinal)
        || fullName.StartsWith("SwitchSMAPI.", StringComparison.Ordinal);

    public static bool ContainsContentPatcherMarker(string value) =>
        value.Contains("ContentPatcher", StringComparison.OrdinalIgnoreCase)
        || value.Contains("Content Patcher", StringComparison.OrdinalIgnoreCase)
        || value.Contains("IContentPatcherAPI", StringComparison.OrdinalIgnoreCase);

    public static bool ContainsSpaceCoreMarker(string value) =>
        value.Contains("SpaceCore", StringComparison.OrdinalIgnoreCase);

    public static bool ContainsPyTkMarker(string value) =>
        value.Contains("PyTK", StringComparison.OrdinalIgnoreCase);

    public static bool IsAsyncTypeName(string fullName)
    {
        if (fullName.StartsWith("System.Threading.Tasks.Parallel", StringComparison.Ordinal))
        {
            return false;
        }

        return fullName.StartsWith("System.Threading.Tasks.", StringComparison.Ordinal)
            || fullName.Contains("AsyncStateMachineAttribute", StringComparison.Ordinal)
            || fullName.StartsWith("System.Runtime.CompilerServices.TaskAwaiter", StringComparison.Ordinal)
            || fullName.StartsWith("System.Runtime.CompilerServices.ValueTaskAwaiter", StringComparison.Ordinal)
            || fullName.Contains("AsyncTaskMethodBuilder", StringComparison.Ordinal)
            || fullName.Contains("AsyncVoidMethodBuilder", StringComparison.Ordinal)
            || fullName.Contains("AsyncValueTaskMethodBuilder", StringComparison.Ordinal);
    }

    public static bool IsThreadTypeName(string fullName) =>
        (fullName.StartsWith("System.Threading.", StringComparison.Ordinal)
            && !fullName.StartsWith("System.Threading.Tasks.", StringComparison.Ordinal))
        || fullName.StartsWith("System.Threading.Tasks.Parallel", StringComparison.Ordinal)
        || fullName.StartsWith("System.ComponentModel.BackgroundWorker", StringComparison.Ordinal)
        || fullName.StartsWith("System.Timers.Timer", StringComparison.Ordinal);

    public static bool IsFileIoTypeName(string fullName) =>
        fullName.StartsWith("System.IO.", StringComparison.Ordinal);

    public static bool IsSocketTypeName(string fullName) =>
        fullName.StartsWith("System.Net.Sockets.", StringComparison.Ordinal)
        || fullName.StartsWith("System.Net.WebSockets.", StringComparison.Ordinal)
        || fullName.Equals("System.Net.Dns", StringComparison.Ordinal)
        || fullName.StartsWith("System.Net.Dns.", StringComparison.Ordinal);

    public static bool IsHttpTypeName(string fullName) =>
        fullName.StartsWith("System.Net.Http.", StringComparison.Ordinal)
        || fullName is "System.Net.Http"
            or "System.Net.WebClient"
            or "System.Net.HttpWebRequest"
            or "System.Net.HttpWebResponse"
            or "System.Net.WebRequest"
            or "System.Net.WebResponse"
            or "System.Net.WebRequestMethods"
            or "System.Net.HttpVersion"
            or "System.Net.ServicePoint"
            or "System.Net.ServicePointManager";

    public static bool IsReflectionEmitAssemblyName(string name) =>
        name.Equals("System.Reflection.Emit", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("System.Reflection.Emit.", StringComparison.OrdinalIgnoreCase);

    /// <summary>An assembly that hosts runtime IL/code generation (not the ILGeneration/Primitives metadata types only).</summary>
    public static bool IsRuntimeReflectionEmitAssemblyName(string name) =>
        name.Equals("System.Reflection.Emit", StringComparison.OrdinalIgnoreCase)
        || name.Equals("System.Reflection.Emit.Lightweight", StringComparison.OrdinalIgnoreCase);

    public static bool IsReflectionEmitTypeName(string fullName) =>
        fullName.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal)
        || fullName.Equals("System.Reflection.DynamicMethod", StringComparison.Ordinal);

    /// <summary>
    /// Types from System.Reflection.Emit.ILGeneration/Primitives that transpilers reference for
    /// opcode/label metadata (OpCode, OpCodes, ILGenerator, Label, LocalBuilder) without emitting code.
    /// </summary>
    public static bool IsReflectionEmitMetadataTypeName(string fullName) =>
        fullName is "System.Reflection.Emit.OpCode"
            or "System.Reflection.Emit.OpCodes"
            or "System.Reflection.Emit.OperandType"
            or "System.Reflection.Emit.ILGenerator"
            or "System.Reflection.Emit.Label"
            or "System.Reflection.Emit.LocalBuilder";

    /// <summary>A Reflection.Emit type that can only exist for runtime code generation (DynamicMethod, TypeBuilder, MethodBuilder, ...).</summary>
    public static bool IsRuntimeReflectionEmitTypeName(string fullName) =>
        IsDynamicMethodTypeName(fullName)
        || (fullName.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal)
            && !IsReflectionEmitMetadataTypeName(fullName));

    public static bool IsDynamicMethodTypeName(string fullName) =>
        fullName is "System.Reflection.Emit.DynamicMethod" or "System.Reflection.DynamicMethod";

    public static bool IsTypeBuilderTypeName(string fullName) =>
        fullName.Equals("System.Reflection.Emit.TypeBuilder", StringComparison.Ordinal);

    public static bool IsAssemblyBuilderTypeName(string fullName) =>
        fullName.Equals("System.Reflection.Emit.AssemblyBuilder", StringComparison.Ordinal)
        || fullName.StartsWith("System.Reflection.Emit.AssemblyBuilder.", StringComparison.Ordinal);

    public static bool IsRuntimeReflectionEmitCall(MethodReference method)
    {
        if (method.DeclaringType is null)
        {
            return false;
        }

        var declaringType = CecilHelpers.GetTypeFullName(method.DeclaringType);
        if (!declaringType.Equals("System.Reflection.Emit.ILGenerator", StringComparison.Ordinal))
        {
            return false;
        }

        return method.Name is "Emit" or "EmitCall" or "EmitCalli" or "EmitWriteLine";
    }

    private static readonly HashSet<string> UnsupportedHarmonyAccessToolsMembers = new(StringComparer.Ordinal)
    {
        "FieldRefAccess",
        "StructFieldRefAccess",
        "StaticFieldRefAccess",
        "MethodDelegate",
        "MakeDeepCopy",
    };

    public static bool IsUnsupportedHarmonyFacadeMember(MethodReference method)
    {
        if (method.DeclaringType is null || !UnsupportedHarmonyAccessToolsMembers.Contains(method.Name))
        {
            return false;
        }

        return CecilHelpers.GetTypeFullName(method.DeclaringType).Equals("HarmonyLib.AccessTools", StringComparison.Ordinal);
    }

    public static bool IsHarmonyDynamicPatchCall(MethodReference method)
    {
        if (method.DeclaringType is null || !DynamicHarmonyMethods.Contains(method.Name))
        {
            return false;
        }

        var declaringType = CecilHelpers.GetTypeFullName(method.DeclaringType);
        return declaringType.Equals("HarmonyLib.Harmony", StringComparison.Ordinal);
    }

    public static bool IsProcessStartCall(MethodReference method)
    {
        if (method.DeclaringType is null
            || !method.Name.Equals("Start", StringComparison.Ordinal))
        {
            return false;
        }

        return CecilHelpers.GetTypeFullName(method.DeclaringType)
            .Equals("System.Diagnostics.Process", StringComparison.Ordinal);
    }

    public static bool IsDynamicRuntimeTypeName(string fullName) =>
        fullName.Equals("Microsoft.CSharp", StringComparison.Ordinal)
        || fullName.StartsWith("Microsoft.CSharp.", StringComparison.Ordinal);

    public static bool IsDlrTypeName(string fullName) =>
        fullName.Equals("System.Dynamic", StringComparison.Ordinal)
        || fullName.StartsWith("System.Dynamic.", StringComparison.Ordinal)
        || fullName.StartsWith("System.Runtime.CompilerServices.CallSite", StringComparison.Ordinal);

    public static bool IsSkiaSharpAssemblyName(string name) =>
        name.Equals("SkiaSharp", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("SkiaSharp.", StringComparison.OrdinalIgnoreCase);

    public static bool IsSkiaSharpTypeName(string fullName) =>
        fullName.Equals("SkiaSharp", StringComparison.Ordinal)
        || fullName.StartsWith("SkiaSharp.", StringComparison.Ordinal);

    public static bool IsMonoModAssemblyName(string name) =>
        name.Equals("MonoMod", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("MonoMod.", StringComparison.OrdinalIgnoreCase);

    public static bool IsExpressionCompileCall(MethodReference method)
    {
        if (method.DeclaringType is null
            || method.Name is not ("Compile" or "CompileToMethod" or "CompileDynamic"))
        {
            return false;
        }

        var declaringType = CecilHelpers.GetTypeFullName(method.DeclaringType);
        return declaringType is "System.Linq.Expressions.Expression" or "System.Linq.Expressions.LambdaExpression"
            || declaringType.StartsWith("System.Linq.Expressions.Expression`1", StringComparison.Ordinal);
    }

    public static bool IsCreateDelegateCall(MethodReference method)
    {
        if (method.DeclaringType is null || !method.Name.Equals("CreateDelegate", StringComparison.Ordinal))
        {
            return false;
        }

        var declaringType = CecilHelpers.GetTypeFullName(method.DeclaringType);
        return declaringType is "System.Delegate"
            or "System.MulticastDelegate"
            or "System.Reflection.MethodInfo"
            or "System.Reflection.MethodBase"
            or "System.Reflection.Emit.DynamicMethod";
    }

    public static bool IsMakeGenericMethodCall(MethodReference method)
    {
        if (method.DeclaringType is null || !method.Name.Equals("MakeGenericMethod", StringComparison.Ordinal))
        {
            return false;
        }

        var declaringType = CecilHelpers.GetTypeFullName(method.DeclaringType);
        return declaringType is "System.Reflection.MethodInfo"
            or "System.Reflection.MethodBase"
            or "System.Reflection.Emit.MethodBuilder";
    }

    public static bool IsMakeGenericTypeCall(MethodReference method)
    {
        if (method.DeclaringType is null || !method.Name.Equals("MakeGenericType", StringComparison.Ordinal))
        {
            return false;
        }

        var declaringType = CecilHelpers.GetTypeFullName(method.DeclaringType);
        return declaringType is "System.Type"
            or "System.Reflection.Emit.TypeBuilder"
            or "System.Reflection.Emit.GenericTypeParameterBuilder";
    }

    public static bool IsGetApiCall(GenericInstanceMethod method)
    {
        if (method.GenericArguments.Count != 1)
        {
            return false;
        }

        var element = method.ElementMethod;
        if (!element.Name.Equals("GetApi", StringComparison.Ordinal)
            || element.Parameters.Count != 1
            || !element.Parameters[0].ParameterType.FullName.Equals("System.String", StringComparison.Ordinal)
            || element.DeclaringType is null)
        {
            return false;
        }

        var declaringNamespace = element.DeclaringType.Namespace;
        return declaringNamespace.Equals("StardewModdingAPI", StringComparison.Ordinal)
            || declaringNamespace.StartsWith("StardewModdingAPI.", StringComparison.Ordinal);
    }

    public static bool IsModContentLoadCall(MethodReference method)
    {
        if (method.DeclaringType is null || !method.Name.Equals("Load", StringComparison.Ordinal))
        {
            return false;
        }

        var declaringType = CecilHelpers.GetTypeFullName(method.DeclaringType);
        return declaringType.Equals("StardewModdingAPI.IModContentHelper", StringComparison.Ordinal)
            || declaringType.Equals("StardewModdingAPI.Framework.ModHelpers.ModContentHelper", StringComparison.Ordinal);
    }

    public static bool IsUnsupportedContentFramework(string? uniqueId)
    {
        if (string.IsNullOrWhiteSpace(uniqueId))
        {
            return false;
        }

        return ContainsContentPatcherMarker(uniqueId)
            || ContainsSpaceCoreMarker(uniqueId)
            || ContainsPyTkMarker(uniqueId);
    }

    /// <summary>Assemblies expected to be present in the baked game/SMAPI/BCL runtime set.</summary>
    public static bool IsKnownRuntimeAssemblyName(string name)
    {
        if (name is "mscorlib" or "netstandard" or "System" or "0Harmony"
            or "StardewModdingAPI" or "SwitchSMAPI"
            or "Stardew Valley" or "StardewValley.GameData"
            or "MonoGame.Framework" or "xTile" or "BmFont" or "TMXTile" or "Newtonsoft.Json")
        {
            return true;
        }

        if (name.Equals("System.Drawing.Common", StringComparison.OrdinalIgnoreCase)
            || name.Equals("System.Drawing", StringComparison.OrdinalIgnoreCase))
        {
            // Desktop GDI+ imaging assembly: not part of the Switch runtime, reported as UNSUPPORTED_SYSTEM_DRAWING.
            return false;
        }

        return name.StartsWith("System.", StringComparison.Ordinal)
            || name.StartsWith("StardewModdingAPI.", StringComparison.Ordinal)
            || name.StartsWith("SwitchSMAPI.", StringComparison.Ordinal)
            || name.StartsWith("SMAPI.Toolkit", StringComparison.Ordinal)
            || name.StartsWith("StardewValley.GameData.", StringComparison.Ordinal)
            || name.StartsWith("MonoGame.Framework.", StringComparison.Ordinal)
            || name.StartsWith("Pathoschild.", StringComparison.Ordinal);
    }

    public static UnsupportedApiMatch? MatchAssembly(string assemblyName)
    {
        if (IsPrefix(assemblyName, "System.Windows.Forms"))
        {
            return new("System.Windows.Forms", "WinForms", "Windows Forms is not available on Switch.");
        }

        if (IsPrefix(assemblyName, "Microsoft.Win32.Registry"))
        {
            return new("Microsoft.Win32.Registry", "Registry", "Windows registry access is not available on Switch.");
        }

        if (IsPrefix(assemblyName, "System.Management"))
        {
            return new("System.Management", "WMI", "Windows Management Instrumentation (WMI) is not available on Switch.");
        }

        if (IsPrefix(assemblyName, "System.Drawing.Common"))
        {
            return new("System.Drawing.Common", "Graphics", "System.Drawing.Common desktop imaging (GDI+) is not available on Switch; only System.Drawing.Primitives value types (Color, Point, Rectangle, Size, ...) are supported.");
        }

        if (IsPrefix(assemblyName, "System.ServiceProcess"))
        {
            return new("System.ServiceProcess", "Windows services", "Windows service APIs are not available on Switch.");
        }

        if (IsDirectXAssemblyName(assemblyName))
        {
            return new("DirectX", "Graphics", "DirectX and DirectX wrappers are not available on the Switch Vulkan target.");
        }

        if (IsSteamworksName(assemblyName))
        {
            return new("Steamworks", "Platform", "Steamworks is not available in a Switch homebrew build.");
        }

        return null;
    }

    public static UnsupportedApiMatch? MatchType(string fullName)
    {
        if (fullName.Equals("System.Windows.Forms", StringComparison.Ordinal)
            || fullName.StartsWith("System.Windows.Forms.", StringComparison.Ordinal))
        {
            return new("System.Windows.Forms", "WinForms", "Windows Forms is not available on Switch.");
        }

        if (fullName.StartsWith("Microsoft.Win32.Registry", StringComparison.Ordinal))
        {
            return new("Microsoft.Win32.Registry", "Registry", "Windows registry access is not available on Switch.");
        }

        if (fullName.Equals("System.Management", StringComparison.Ordinal)
            || fullName.StartsWith("System.Management.", StringComparison.Ordinal))
        {
            return new("System.Management", "WMI", "Windows Management Instrumentation (WMI) is not available on Switch.");
        }

        if (fullName.Equals("System.ServiceProcess", StringComparison.Ordinal)
            || fullName.StartsWith("System.ServiceProcess.", StringComparison.Ordinal))
        {
            return new("System.ServiceProcess", "Windows services", "Windows service APIs are not available on Switch.");
        }

        foreach (var prefix in DirectXNamespacePrefixes)
        {
            if (fullName.Equals(prefix, StringComparison.Ordinal)
                || fullName.StartsWith(prefix + ".", StringComparison.Ordinal))
            {
                return new("DirectX", "Graphics", "DirectX and DirectX wrappers are not available on the Switch Vulkan target.");
            }
        }

        if (fullName.Equals("Steamworks", StringComparison.Ordinal)
            || fullName.StartsWith("Steamworks.", StringComparison.Ordinal))
        {
            return new("Steamworks", "Platform", "Steamworks is not available in a Switch homebrew build.");
        }

        if (fullName.StartsWith("System.Drawing.", StringComparison.Ordinal)
            && !SystemDrawingPrimitivesTypes.Contains(fullName))
        {
            return new("System.Drawing.Common", "Graphics", $"Desktop imaging type '{fullName}' (System.Drawing.Common/GDI+) is not available on Switch; only System.Drawing.Primitives value types (Color, Point, Rectangle, Size, ...) are supported.");
        }

        return null;
    }

    private static readonly HashSet<string> SystemDrawingPrimitivesTypes = new(StringComparer.Ordinal)
    {
        "System.Drawing.Color",
        "System.Drawing.ColorConverter",
        "System.Drawing.ColorTranslator",
        "System.Drawing.KnownColor",
        "System.Drawing.Point",
        "System.Drawing.PointF",
        "System.Drawing.Rectangle",
        "System.Drawing.RectangleF",
        "System.Drawing.Size",
        "System.Drawing.SizeF",
        "System.Drawing.SystemColors",
    };

    public static string? ClassifyNativeLibrary(string moduleName)
    {
        var normalized = NormalizeNativeModuleName(moduleName);
        if (normalized.Length == 0)
        {
            return null;
        }

        if (normalized.StartsWith("steam_api", StringComparison.Ordinal)
            || normalized.Contains("steamworks", StringComparison.Ordinal))
        {
            return "Steamworks";
        }

        if (normalized.StartsWith("libskiasharp", StringComparison.Ordinal)
            || normalized.Contains("skiasharp", StringComparison.Ordinal))
        {
            return "SkiaSharp";
        }

        foreach (var prefix in DirectXNativePrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.Ordinal))
            {
                return "DirectX";
            }
        }

        if (WindowsNativeModules.Contains(normalized)
            || normalized.StartsWith("api-ms-win-", StringComparison.Ordinal)
            || normalized.StartsWith("ext-ms-win-", StringComparison.Ordinal))
        {
            return "Win32";
        }

        return null;
    }

    public static string GetIssueCodeForUnsupportedApi(string api) => api switch
    {
        "Process.Start" => "UNSUPPORTED_PROCESS_START",
        "Win32" => "UNSUPPORTED_WIN32",
        "System.Windows.Forms" => "UNSUPPORTED_WINFORMS",
        "Microsoft.Win32.Registry" => "UNSUPPORTED_REGISTRY",
        "DirectX" => "UNSUPPORTED_DIRECTX",
        "Steamworks" => "UNSUPPORTED_STEAMWORKS",
        "SkiaSharp" => "UNSUPPORTED_SKIASHARP",
        "System.Management" => "UNSUPPORTED_SYSTEM_MANAGEMENT",
        "System.ServiceProcess" => "UNSUPPORTED_SERVICE_PROCESS",
        "System.Drawing.Common" => "UNSUPPORTED_SYSTEM_DRAWING",
        _ => "UNSUPPORTED_API",
    };

    private static bool IsPrefix(string name, string prefix) =>
        name.Equals(prefix, StringComparison.OrdinalIgnoreCase)
        || name.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase);

    private static bool IsDirectXAssemblyName(string name) =>
        name.Contains("DirectX", StringComparison.OrdinalIgnoreCase)
        || IsPrefix(name, "SharpDX")
        || IsPrefix(name, "SlimDX")
        || IsPrefix(name, "Vortice.DirectX")
        || IsPrefix(name, "Vortice.D3D")
        || IsPrefix(name, "MonoGame.Framework.WindowsDX");

    private static bool IsSteamworksName(string name) =>
        name.Contains("Steamworks", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeNativeModuleName(string moduleName)
    {
        var value = moduleName.Trim();
        var slash = value.LastIndexOfAny(['/', '\\']);
        if (slash >= 0)
        {
            value = value[(slash + 1)..];
        }

        value = value.ToLowerInvariant();
        return value.EndsWith(".dll", StringComparison.Ordinal) ? value[..^4] : value;
    }
}
