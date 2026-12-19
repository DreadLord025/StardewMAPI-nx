using System.Runtime.InteropServices;

namespace FixtureRuntime;

/// <summary>Stands in for a managed .NET runtime-pack assembly listed in a deps.json manifest.</summary>
public static class RuntimeNative
{
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint GetLastError();

    [DllImport("api-ms-win-core-libraryloader-l1-2-0.dll", EntryPoint = "GetProcAddress")]
    public static extern IntPtr GetProcAddress(IntPtr module, string name);
}
