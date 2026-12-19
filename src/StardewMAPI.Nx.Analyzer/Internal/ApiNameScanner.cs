using Mono.Cecil;

namespace StardewMAPI.Nx.Analyzer.Internal;

internal readonly record struct UnsupportedApiMatch(string Api, string Category, string Description);

internal static class ApiNameScanner
{
    private static readonly HashSet<string> DynamicHarmonyMethods = new(StringComparer.Ordinal)
    {
        "Patch",
        "PatchAll",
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

    public static bool IsReflectionEmitTypeName(string fullName) =>
        fullName.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal)
        || fullName.Equals("System.Reflection.DynamicMethod", StringComparison.Ordinal);

    public static bool IsDynamicMethodTypeName(string fullName) =>
        fullName is "System.Reflection.Emit.DynamicMethod" or "System.Reflection.DynamicMethod";

    public static bool IsTypeBuilderTypeName(string fullName) =>
        fullName.Equals("System.Reflection.Emit.TypeBuilder", StringComparison.Ordinal);

    public static bool IsAssemblyBuilderTypeName(string fullName) =>
        fullName.Equals("System.Reflection.Emit.AssemblyBuilder", StringComparison.Ordinal)
        || fullName.StartsWith("System.Reflection.Emit.AssemblyBuilder.", StringComparison.Ordinal);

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

        return null;
    }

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
        "System.Management" => "UNSUPPORTED_SYSTEM_MANAGEMENT",
        "System.ServiceProcess" => "UNSUPPORTED_SERVICE_PROCESS",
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
