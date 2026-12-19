using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Microsoft.Win32;
using Pathoschild.ContentPatcher;
using PyTK;
using SharpDX;
using SpaceCore;
using StardewModdingAPI;
using Steamworks;
using System.Windows.Forms;

namespace TestModFixture;

public sealed class ModEntry : Mod
{
    static ModEntry()
    {
    }

    public override void Entry(IModHelper helper)
    {
        _ = helper;
        var harmony = new Harmony("TestModFixture");
        harmony.PatchAll();
        harmony.Patch(typeof(ModEntry).GetMethod(nameof(Entry))!, new HarmonyMethod(typeof(ModEntry)));
        harmony.UnpatchAll();
        _ = ExerciseApisAsync();
        ExerciseUnsupportedApis();
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(GameStub), nameof(GameStub.DoSomething))]
    private static void AfterDoSomething()
    {
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(GameStub), nameof(GameStub.Other), new[] { typeof(int) })]
    private static void BeforeOther(int value)
    {
        _ = value;
    }

    [CustomHarmonyTranspiler]
    [HarmonyPatch(typeof(GameStub), "Other")]
    private static void TranspileOther()
    {
    }

    private static async Task ExerciseApisAsync()
    {
        await Task.Yield();
        _ = File.Exists("config.json");

        using var client = new HttpClient();
        _ = client;

        using var tcp = new System.Net.Sockets.TcpClient();
        _ = tcp;

        var thread = new Thread(() => { });
        _ = thread;
    }

    private static void ExerciseUnsupportedApis()
    {
        var dynamicMethod = new DynamicMethod("TestDynamic", typeof(void), Type.EmptyTypes);
        _ = dynamicMethod;
        AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("TestDynamicAssembly"), AssemblyBuilderAccess.Run);
        GC.KeepAlive(typeof(TypeBuilder));

        Process.Start(new ProcessStartInfo("cmd.exe"));
        NativeSleep(1);
        _ = NativeCustom();

        MessageBox.Show("test");
        Registry.SetValue("HKEY_CURRENT_USER\\Software\\Test", "name", 1);
        SteamAPI.Init();
        Direct3D.Initialize();
        PyTKPatching.Patch();
        GC.KeepAlive(typeof(IContentPatcherAPI));
        GC.KeepAlive(typeof(ISpaceCoreApi));
        GC.KeepAlive("Pathoschild.ContentPatcher SpaceCore PyTK");
    }

    [DllImport("kernel32.dll", EntryPoint = "Sleep")]
    private static extern void NativeSleep(uint milliseconds);

    [DllImport("customnative")]
    private static extern int NativeCustom();
}

public sealed class GameStub
{
    public void DoSomething()
    {
    }

    public void Other(int value)
    {
        _ = value;
    }
}

[HarmonyPatch(typeof(GameStub))]
[HarmonyPatch(nameof(GameStub.Other))]
internal static class SplitTargetPatch
{
    [HarmonyFinalizer]
    private static void Finalizer()
    {
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class CustomHarmonyTranspilerAttribute : HarmonyTranspiler
{
}
