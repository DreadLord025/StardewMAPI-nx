using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using StardewValley.NativeClipboard;
using StardewValley.Network.Compress;
using StardewValley.SDKs;
using StardewValley.SDKs.Steam;
using TextCopy;

namespace StardewValley
{
    /// <summary>Synthetic mirror of StardewValley.KeyboardInput (P/Invoke declarations + delegate function pointer).</summary>
    public static class KeyboardInput
    {
        private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        public static int InitializeCalls;
        public static bool Initialized;
        private static IntPtr prevWndProc;
        private static WndProc hookProcDelegate;
        private static IntPtr hIMC;

        [DllImport("Imm32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr ImmGetContext(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        public static void Initialize(GameWindow window)
        {
            InitializeCalls++;
            hookProcDelegate = HookProc;
            prevWndProc = (IntPtr)Marshal.GetFunctionPointerForDelegate(hookProcDelegate);
            if (window != null)
            {
                hIMC = window.Handle;
            }

            Initialized = true;
        }

        private static IntPtr HookProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam) => IntPtr.Zero;
    }

    /// <summary>Synthetic mirror of StardewValley.Program (get_sdk creates SteamHelper with NullSDKHelper fallback).</summary>
    public static class Program
    {
        private static SDKHelper _sdk;
        internal static INetCompression defaultCompression;
        internal static INetCompression netCompression;

        static Program()
        {
            defaultCompression = new LZ4NetCompression();
            netCompression = defaultCompression;
        }

        internal static SDKHelper sdk
        {
            get
            {
                if (_sdk == null)
                {
                    _sdk = new SteamHelper();
                    if (_sdk == null)
                    {
                        _sdk = new NullSDKHelper();
                    }
                }

                return _sdk;
            }
        }
    }

    /// <summary>Synthetic mirror of StardewValley.DesktopClipboard (SdlClipboard + TextCopy paths).</summary>
    public class DesktopClipboard
    {
        public const bool IsAvailable = true;

        public static bool GetText(ref string output)
        {
            output = SdlClipboard.GetText();
            if (output != null)
            {
                return true;
            }

            output = "";
            output = ClipboardService.GetText();
            return true;
        }

        public static bool SetText(string text)
        {
            if (text == null)
            {
                text = "";
            }

            if (SdlClipboard.SetText(text))
            {
                return true;
            }

            ClipboardService.SetText(text);
            return true;
        }
    }

    /// <summary>Synthetic mirror of StardewValley.Utility.controllerMapSourceRect.</summary>
    public static class Utility
    {
        public static Rectangle controllerMapSourceRect(Rectangle xboxSourceRect)
        {
            return xboxSourceRect;
        }
    }
}

namespace StardewValley.NativeClipboard
{
    public static class SdlClipboard
    {
        public static int GetCalls;
        public static int SetCalls;

        public static string GetText()
        {
            GetCalls++;
            return "sdl-clipboard";
        }

        public static bool SetText(string text)
        {
            SetCalls++;
            return true;
        }
    }
}

namespace StardewValley.SDKs
{
    public interface SDKHelper
    {
        string Name { get; }

        bool ConnectionFinished { get; }

        bool HasOverlay { get; }

        SDKNetHelper Networking { get; }

        void EarlyInitialize();

        void Initialize();

        void Update();

        void Shutdown();

        string FilterDirtyWords(string words);
    }

    public class SDKNetHelper
    {
    }

    public class NullSDKHelper : SDKHelper
    {
        public static int CtorCalls;

        public NullSDKHelper()
        {
            CtorCalls++;
        }

        public string Name => "?";

        public bool ConnectionFinished => true;

        public bool HasOverlay => false;

        public SDKNetHelper Networking => null;

        public void EarlyInitialize()
        {
        }

        public void Initialize()
        {
        }

        public void Update()
        {
        }

        public void Shutdown()
        {
        }

        public string FilterDirtyWords(string words) => words;
    }
}

namespace StardewValley.SDKs.Steam
{
    public class SteamHelper : SDKHelper
    {
        public static int CtorCalls;
        public static int EarlyInitializeCalls;

        public SteamHelper()
        {
            CtorCalls++;
        }

        public string Name => "Steam";

        public bool ConnectionFinished => true;

        public bool HasOverlay => false;

        public SDKNetHelper Networking => null;

        public void EarlyInitialize()
        {
            EarlyInitializeCalls++;
        }

        public void Initialize()
        {
        }

        public void Update()
        {
        }

        public void Shutdown()
        {
        }

        public string FilterDirtyWords(string words) => words;
    }
}

namespace Microsoft.Xna.Framework
{
    public static class TitleContainer
    {
        public static string Location { get; set; } = "";

        public static System.IO.Stream OpenStream(string name) => System.IO.File.OpenRead(System.IO.Path.Combine(Location, name));
    }

    public struct Rectangle
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;

        public Rectangle(int x, int y, int width, int height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public override string ToString() => $"({X},{Y},{Width},{Height})";
    }

    public enum PlayerIndex
    {
        One,
        Two,
        Three,
        Four,
    }

    public class GraphicsDeviceManager
    {
        public Graphics.GraphicsDevice GraphicsDevice => null;
    }

    public class GameTime
    {
        public TimeSpan TotalGameTime { get; set; }
        public TimeSpan ElapsedGameTime { get; set; }
        public bool IsRunningSlowly { get; set; }

        public GameTime()
        {
        }

        public GameTime(TimeSpan totalGameTime, TimeSpan elapsedGameTime)
        {
            TotalGameTime = totalGameTime;
            ElapsedGameTime = elapsedGameTime;
        }

        public GameTime(TimeSpan totalRealTime, TimeSpan elapsedRealTime, bool isRunningSlowly)
        {
            TotalGameTime = totalRealTime;
            ElapsedGameTime = elapsedRealTime;
            IsRunningSlowly = isRunningSlowly;
        }
    }
}

namespace Microsoft.Xna.Framework.Graphics
{
    public class GraphicsDevice
    {
    }
}

namespace Microsoft.Xna.Framework.Content
{
    public class ContentManager
    {
        public virtual string RootDirectory { get; set; } = "Content";
    }
}

namespace Force.DeepCloner
{
    public static class DeepClonerExtensions
    {
        public static int DeepCloneCalls;

        public static T DeepClone<T>(T original)
        {
            DeepCloneCalls++;
            if (original is StardewValley.CloneMarker marker)
            {
                return (T)(object)marker.Copy();
            }

            return original;
        }
    }
}

namespace TextCopy
{
    public static class ClipboardService
    {
        public static int GetCalls;
        public static int SetCalls;

        public static string GetText()
        {
            GetCalls++;
            return "textcopy";
        }

        public static void SetText(string text)
        {
            SetCalls++;
        }
    }
}

namespace System.Diagnostics
{
    /// <summary>
    /// Safe stand-in for System.Diagnostics.Process inside the fixture: keeps the exact
    /// Process.GetCurrentProcess().Kill() IL shape the patcher looks for without ever killing the test host.
    /// </summary>
    public sealed class Process
    {
        public static Process GetCurrentProcess() => new Process();

        public void Kill()
        {
            StardewValley.ProcessKillProbe.KillCalls++;
        }
    }
}
