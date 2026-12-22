#!/usr/bin/env bash
# switch_display_policy_check.sh - host self-check for the Switch display/output
# policy in native/monogame-compat/patches/monogame-stardew-compat.patch
# (MonoGame.Framework/Platform/Native/SwitchDisplay.cs).
#
# Extracts the real SwitchDisplay.cs from the compat patch, compiles it against
# minimal stubs for MGP/MGG/GraphicsDevice and asserts the Dock/Handheld output
# policy:
#   * handheld + default request 1280x720  -> 1280x720 output (1:1 panel);
#   * docked + default request 1280x720    -> 1920x1080 output (1:1 TV);
#   * explicit Full HD request 1920x1080   -> 1920x1080 output in handheld too;
#   * dock/undock with a default request recreates the swapchain once with the
#     logical 1920x1080 backbuffer and the new physical output;
#   * dock/undock with a Full HD request keeps 1920x1080 and does not recreate;
#   * a request outside the two console modes (e.g. 1600x900) maps to 1280x720.
#
# Requires only a .NET 11 SDK (same as CI); no game files, Docker or hardware.
# Usage: bash tests/native/switch_display_policy_check.sh
# Env: STARDEWMAPI_NX_TEST_DIR (optional scratch dir; default mktemp -d)
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PATCH="$REPO_ROOT/native/monogame-compat/patches/monogame-stardew-compat.patch"
SCRATCH="${STARDEWMAPI_NX_TEST_DIR:-$(mktemp -d 2>/dev/null || mktemp -d -t switch-display-policy)}"
mkdir -p "$SCRATCH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

# 1. Extract SwitchDisplay.cs from the compat patch (added file: all '+' lines).
awk '
    /^\+\+\+ b\/MonoGame\.Framework\/Platform\/Native\/SwitchDisplay\.cs\r?$/ { grab = 1; next }
    grab && /^(diff --strip-trailing-cr |--- a\/)/ { grab = 0 }
    grab && /^@@/ { next }
    grab && /^\+/ { print substr($0, 2) }
' "$PATCH" | sed 's/\r$//' > "$SCRATCH/SwitchDisplay.cs"
if ! grep -q 'class SwitchDisplay' "$SCRATCH/SwitchDisplay.cs"; then
    echo "FAIL: could not extract SwitchDisplay.cs from $PATCH" >&2
    exit 1
fi

cat > "$SCRATCH/SwitchDisplayPolicyCheck.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <Nullable>disable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <DefineConstants>STARDEWMAPI_NX</DefineConstants>
    <AssemblyName>SwitchDisplayPolicyCheck</AssemblyName>
  </PropertyGroup>
</Project>
EOF

cat > "$SCRATCH/Program.cs" <<'EOF'
using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoGame.Interop;

namespace MonoGame.Interop
{
    public struct MGG_GraphicsDevice { }

    public static unsafe class MGG
    {
        public static int SetOutputCalls;
        public static int LastOutputWidth;
        public static int LastOutputHeight;
        public static int ResizeCalls;
        public static int LastResizeLogicalWidth;
        public static int LastResizeLogicalHeight;
        public static int ResizeCallsAtLastSetOutput = -1;

        public static void ResetCounters()
        {
            SetOutputCalls = 0;
            ResizeCalls = 0;
            ResizeCallsAtLastSetOutput = -1;
        }

        public static void GraphicsDevice_SetOutputResolution(MGG_GraphicsDevice* device, int width, int height)
        {
            SetOutputCalls++;
            LastOutputWidth = width;
            LastOutputHeight = height;
            ResizeCallsAtLastSetOutput = ResizeCalls;
        }

        public static byte GraphicsDevice_ResizeSwapchain(
            MGG_GraphicsDevice* device, nint nativeWindowHandle, int width, int height,
            SurfaceFormat color, DepthFormat depth, int multiSampleCount, int syncInterval)
        {
            ResizeCalls++;
            LastResizeLogicalWidth = width;
            LastResizeLogicalHeight = height;
            return 1;
        }
    }

    public static class MGP
    {
        public const int Handheld = 0;
        public const int Console = 1;
        public static int Mode = Handheld;
        public static int Platform_GetOperationMode() { return Mode; }
    }
}

namespace Microsoft.Xna.Framework.Graphics
{
    public enum SurfaceFormat { Color }
    public enum DepthFormat { None }
    public enum PresentInterval { Default, One }

    public static class PresentIntervalExtensions
    {
        public static int GetSyncInterval(this PresentInterval interval) { return 1; }
    }

    public class PresentationParameters
    {
        public int BackBufferWidth { get; set; } = 1920;
        public int BackBufferHeight { get; set; } = 1080;
        public nint DeviceWindowHandle { get; set; } = (nint)1;
        public SurfaceFormat BackBufferFormat { get; set; } = SurfaceFormat.Color;
        public DepthFormat DepthStencilFormat { get; set; } = DepthFormat.None;
        public int MultiSampleCount { get; set; }
        public PresentInterval PresentationInterval { get; set; }
    }

    public unsafe class GraphicsDevice
    {
        public MGG_GraphicsDevice* Handle;
        public PresentationParameters PresentationParameters { get; set; } = new PresentationParameters();
    }

    public class DisplayMode
    {
        public int Width;
        public int Height;
    }

    public class GraphicsAdapter
    {
        public static GraphicsAdapter DefaultAdapter { get; } = new GraphicsAdapter();
        public DisplayMode CurrentDisplayMode { get; } = new DisplayMode { Width = 1920, Height = 1080 };
    }
}

internal static class Program
{
    private static int _failures;

    private static void Check(bool condition, string what)
    {
        if (!condition)
        {
            Console.Error.WriteLine("FAIL: " + what);
            _failures++;
        }
    }

    private static void CheckSize(int width, int height, int expectedWidth, int expectedHeight, string what)
    {
        Check(width == expectedWidth && height == expectedHeight,
            what + " (got " + width + "x" + height + ", want " + expectedWidth + "x" + expectedHeight + ")");
    }

    private static int Main()
    {
        // --- pure policy table ------------------------------------------------
        SwitchDisplay.ComputeOutputSize(1280, 720, 1920, 1080, MGP.Handheld, out int w, out int h);
        CheckSize(w, h, 1280, 720, "policy handheld default request");

        SwitchDisplay.ComputeOutputSize(1280, 720, 1920, 1080, MGP.Console, out w, out h);
        CheckSize(w, h, 1920, 1080, "policy docked default request");

        SwitchDisplay.ComputeOutputSize(1920, 1080, 1920, 1080, MGP.Handheld, out w, out h);
        CheckSize(w, h, 1920, 1080, "policy handheld explicit Full HD");

        SwitchDisplay.ComputeOutputSize(1920, 1080, 1920, 1080, MGP.Console, out w, out h);
        CheckSize(w, h, 1920, 1080, "policy docked explicit Full HD");

        SwitchDisplay.ComputeOutputSize(1600, 900, 1920, 1080, MGP.Handheld, out w, out h);
        CheckSize(w, h, 1280, 720, "policy handheld other request");

        SwitchDisplay.ComputeOutputSize(3840, 2160, 1920, 1080, MGP.Handheld, out w, out h);
        CheckSize(w, h, 1920, 1080, "policy request clamped to logical");

        // --- state machine: boot handheld, dock, undock, Full HD --------------
        var device = new GraphicsDevice();
        unsafe { MGG_GraphicsDevice dummy; device.Handle = &dummy; }

        MGP.Mode = MGP.Handheld;
        SwitchDisplay.SetRequestedSize(1280, 720);
        SwitchDisplay.ApplyOutputResolution(device);
        CheckSize(SwitchDisplay.OutputWidth, SwitchDisplay.OutputHeight, 1280, 720, "handheld boot output");
        CheckSize(MGG.LastOutputWidth, MGG.LastOutputHeight, 1280, 720, "handheld boot native output");
        CheckSize(SwitchDisplay.RequestedWidth, SwitchDisplay.RequestedHeight, 1280, 720, "default request");
        Check(SwitchDisplay.LogicalWidth == 1920 && SwitchDisplay.LogicalHeight == 1080, "logical size stays 1920x1080");

        MGG.ResetCounters();
        SwitchDisplay.Poll(device);
        Check(MGG.ResizeCalls == 0, "poll without mode change does not recreate the swapchain");

        // Dock: default request 1280x720 -> 1920x1080 output, swapchain recreated.
        MGP.Mode = MGP.Console;
        SwitchDisplay.Poll(device);
        CheckSize(SwitchDisplay.OutputWidth, SwitchDisplay.OutputHeight, 1920, 1080, "docked output after poll");
        CheckSize(MGG.LastOutputWidth, MGG.LastOutputHeight, 1920, 1080, "docked native output");
        Check(MGG.ResizeCalls == 1, "dock recreates the swapchain once");
        CheckSize(MGG.LastResizeLogicalWidth, MGG.LastResizeLogicalHeight, 1920, 1080, "swapchain logical size stays 1920x1080");
        Check(MGG.ResizeCallsAtLastSetOutput == 0, "SetOutputResolution is applied before ResizeSwapchain");
        CheckSize(SwitchDisplay.RequestedWidth, SwitchDisplay.RequestedHeight, 1280, 720, "docked auto does not change the request");

        // Undock: back to 1280x720 output, swapchain recreated again.
        MGP.Mode = MGP.Handheld;
        SwitchDisplay.Poll(device);
        CheckSize(SwitchDisplay.OutputWidth, SwitchDisplay.OutputHeight, 1280, 720, "handheld output after undock");
        Check(MGG.ResizeCalls == 2, "undock recreates the swapchain once");

        // Explicit Full HD request (Stardew "1920 x 1080"): preserved in handheld.
        SwitchDisplay.SetRequestedSize(1920, 1080);
        CheckSize(SwitchDisplay.RequestedWidth, SwitchDisplay.RequestedHeight, 1920, 1080, "Full HD request recorded");
        SwitchDisplay.ApplyOutputResolution(device);
        CheckSize(SwitchDisplay.OutputWidth, SwitchDisplay.OutputHeight, 1920, 1080, "Full HD request preserved in handheld");

        // Docking with a Full HD request keeps 1920x1080: no swapchain recreate.
        MGG.ResetCounters();
        MGP.Mode = MGP.Console;
        SwitchDisplay.Poll(device);
        Check(MGG.ResizeCalls == 0, "dock with Full HD request does not recreate the swapchain");
        Check(MGG.SetOutputCalls == 0, "dock with Full HD request does not touch the native output");
        CheckSize(SwitchDisplay.OutputWidth, SwitchDisplay.OutputHeight, 1920, 1080, "Full HD output while docked");

        // Other request (1600x900) maps to 1280x720 on handheld / 1920x1080 docked.
        SwitchDisplay.SetRequestedSize(1600, 900);
        CheckSize(SwitchDisplay.RequestedWidth, SwitchDisplay.RequestedHeight, 1280, 720, "non-console request maps to 720p");
        MGP.Mode = MGP.Handheld;
        SwitchDisplay.Poll(device);
        CheckSize(SwitchDisplay.OutputWidth, SwitchDisplay.OutputHeight, 1280, 720, "handheld output for non-console request");
        Check(MGG.ResizeCalls == 1, "undock with 720p request recreates the swapchain once");

        // SDL resize events are logged once per distinct size, never acted on.
        SwitchDisplay.NoteIgnoredSdlResize(1920, 1080);
        SwitchDisplay.NoteIgnoredSdlResize(1920, 1080);
        CheckSize(SwitchDisplay.LogicalWidth, SwitchDisplay.LogicalHeight, 1920, 1080, "logical size unchanged by SDL resize events");

        if (_failures == 0)
            Console.WriteLine("PASS: SwitchDisplay dock/handheld output policy (0 failures)");
        return _failures == 0 ? 0 : 1;
    }
}
EOF

dotnet run --project "$SCRATCH/SwitchDisplayPolicyCheck.csproj" -c Release -nologo -v:q
