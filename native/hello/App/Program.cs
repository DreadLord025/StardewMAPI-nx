using System.Runtime.InteropServices;

// Declared in native/hello/shared/core.c; reached directly because the AOT build
// compiles P/Invokes with direct-pinvoke (DLSHIM_DISABLE=1).
[DllImport("__Internal")] static extern void console_ensure_init();
[DllImport("__Internal")] static extern void console_update();

bool isSwitch = OperatingSystem.IsOSPlatform("libnx");

if (isSwitch)
    console_ensure_init();

Console.WriteLine("Hello from StardewMAPI-nx Mono AOT!");
Console.WriteLine("HELLO_AOT_NX_MARKER");
Console.WriteLine($"Are we on switch? {isSwitch}");
Console.WriteLine($"Runtime: {Environment.Version}");

int checksum = 0;
for (int i = 1; i <= 10; i++)
    checksum += i * i;
Console.WriteLine($"Sum of squares 1..10 = {checksum}");

if (isSwitch)
    console_update();
