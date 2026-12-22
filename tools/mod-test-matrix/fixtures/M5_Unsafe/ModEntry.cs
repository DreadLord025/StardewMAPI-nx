using System;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using StardewModdingAPI;

namespace Matrix.Unsafe;

public sealed class ModEntry : Mod
{
    [DllImport("kernel32.dll")]
    private static extern uint GetTickCount();

    public override void Entry(IModHelper helper)
    {
        Monitor.Log($"tick={GetTickCount()}", LogLevel.Trace);
        var method = new DynamicMethod("MatrixEmit", typeof(int), Type.EmptyTypes);
        ILGenerator il = method.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4, 42);
        il.Emit(OpCodes.Ret);
    }
}
