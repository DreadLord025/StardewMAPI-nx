using System.Runtime.InteropServices;

namespace FixtureNativeGame;

/// <summary>Synthetic Steamworks.NET-style imports for scanner/generator tests.</summary>
public static class SteamNative
{
    [DllImport("steam_api64", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern bool SteamAPI_Init();

    [DllImport("steam_api64", CallingConvention = CallingConvention.Cdecl, EntryPoint = "SteamAPI_RunCallbacks")]
    public static extern void RunCallbacks();

    [DllImport("steam_api64", CallingConvention = CallingConvention.Cdecl, EntryPoint = "SteamAPI_ISteamFriends_GetPersonaName")]
    public static extern IntPtr GetPersonaName(IntPtr self);

    [DllImport("steam_api64", CallingConvention = CallingConvention.Cdecl, EntryPoint = "SteamAPI_ISteamUser_GetSteamID")]
    public static extern ulong GetSteamID(IntPtr self);
}

/// <summary>Synthetic SkiaSharp-style imports, including non-identifier and reserved entry points.</summary>
public static class SkiaNative
{
    [DllImport("libSkiaSharp", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr sk_test_surface_new(int width, int height);

    [DllImport("libSkiaSharp", CallingConvention = CallingConvention.Cdecl)]
    public static extern void sk_test_surface_delete(IntPtr surface);

    [DllImport("libSkiaSharp", CallingConvention = CallingConvention.Cdecl)]
    public static extern float sk_test_surface_get_width(IntPtr surface);

    [DllImport("libSkiaSharp", CallingConvention = CallingConvention.Cdecl, EntryPoint = "foo.bar")]
    public static extern int DottedEntry(int value);

    [DllImport("libSkiaSharp", CallingConvention = CallingConvention.Cdecl, EntryPoint = "int")]
    public static extern int KeywordEntry(int value);

    [DllImport("libSkiaSharp", EntryPoint = "?Foo@Bar@@")]
    public static extern int MsvcMangledEntry(int value);

    [DllImport("libSkiaSharp", EntryPoint = "_sk_private_entry")]
    public static extern void PrivateEntry();

    [DllImport("libSkiaSharp", EntryPoint = "main")]
    public static extern int ReservedMainEntry(int argc, IntPtr argv);
}

/// <summary>Synthetic Win32 imports.</summary>
public static class Win32Native
{
    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    public static extern IntPtr GetClipboardData(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool OpenClipboard(IntPtr hwnd);

    [DllImport("Kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi, ExactSpelling = true)]
    public static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr LoadLibraryW(string path);
}

/// <summary>Second importers for the same library/entry pairs plus a duplicate-module-alias declaration.</summary>
public static class MoreWin32Native
{
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetClipboardData(uint format);

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32", SetLastError = true, ExactSpelling = true)]
    public static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("kernel32", EntryPoint = "GlobalLock")]
    public static extern IntPtr LockGlobal(IntPtr handle);
}

/// <summary>Synthetic platform, real-linked, macOS and duplicate-symbol imports.</summary>
public static class PlatformNative
{
    [DllImport("__Internal")]
    public static extern void mono_internal_thing(int value);

    [DllImport("nx")]
    public static extern int nx_thing();

    [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr SDL_GetClipboardText();

    [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int SDL_SetClipboardText(IntPtr text);

    [DllImport("c", EntryPoint = "gnu_get_libc_version")]
    public static extern IntPtr gnu_get_libc_version();

    [DllImport("libc")]
    public static extern int uname(IntPtr buffer);

    [DllImport("libEGL.dll")]
    public static extern IntPtr eglGetProcAddress(string name);

    [DllImport("liblwjgl_lz4", CallingConvention = CallingConvention.Cdecl, EntryPoint = "Java_org_lwjgl_util_lz4_LZ4_LZ4_1compressBound")]
    public static extern int lz4_compressBound(IntPtr source, int sourceSize);

    [DllImport("libdl.so.2", CallingConvention = CallingConvention.Cdecl, EntryPoint = "dlopen")]
    public static extern IntPtr dlopen(string path, int mode);

    [DllImport("libdl.so.2", CallingConvention = CallingConvention.Cdecl, EntryPoint = "dlsym")]
    public static extern IntPtr dlsym(IntPtr handle, string name);

    [DllImport("/usr/lib/libSystem.dylib", CallingConvention = CallingConvention.Cdecl, EntryPoint = "dlopen")]
    public static extern IntPtr MacDlopen(string path, int mode);

    [DllImport("/usr/lib/libSystem.dylib", CallingConvention = CallingConvention.Cdecl, EntryPoint = "dlsym")]
    public static extern IntPtr MacDlsym(IntPtr handle, string name);

    [DllImport("/System/Library/Frameworks/AppKit.framework/AppKit")]
    public static extern IntPtr objc_getClass(string name);
}
