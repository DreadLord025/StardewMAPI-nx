// StardewMAPI-nx MonoGame DesktopVK (Vulkan) smoke test application.
//
// Minimal MonoGame Game subclass: opens a 1280x720 DesktopVK window/swapchain
// through mgruntime (SDL2 + Vulkan NVK VK_NN_vi_surface), clears the backbuffer
// to CornflowerBlue for 300 presented frames (~5 s at 60 Hz FIFO) and exits.
// No shaders, textures or audio are used.
using System;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MgSmoke
{
    internal static class Program
    {
        // Implemented in main.c: writes the line to svcOutputDebugString and the
        // SD log file, so the markers are visible even without stdio redirect.
        // With direct-pinvoke AOT this is a direct call to the linked symbol.
        [DllImport("__Internal", EntryPoint = "mg_smoke_log", CharSet = CharSet.Ansi)]
        private static extern void MgSmokeLog(string message);

        internal static void Log(string message)
        {
            MgSmokeLog(message);
        }

        private static int Main(string[] args)
        {
            Program.Log("mg-smoke: managed Main start (args=" + args.Length + ")");
            int rc = 0;
            try
            {
                using (var game = new SmokeGame())
                {
                    game.Run();
                }
            }
            catch (Exception ex)
            {
                Program.Log("mg-smoke: EXCEPTION " + ex);
                rc = 1;
            }
            Program.Log("mg-smoke: PASSED managed Main end rc=" + rc);
            return rc;
        }
    }

    internal sealed class SmokeGame : Game
    {
        private const int TargetFrames = 300;
        private readonly GraphicsDeviceManager _graphics;
        private int _updates;
        private int _draws;

        public SmokeGame()
        {
            _graphics = new GraphicsDeviceManager(this);
            _graphics.PreferredBackBufferWidth = 1280;
            _graphics.PreferredBackBufferHeight = 720;
            _graphics.PreferredDepthStencilFormat = DepthFormat.None;
            _graphics.SynchronizeWithVerticalRetrace = true;
            IsFixedTimeStep = true;
            TargetElapsedTime = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60);
            Window.Title = "StardewMAPI-nx mg-smoke";
            Program.Log("mg-smoke: SmokeGame constructed (SDL platform created)");
        }

        protected override void Initialize()
        {
            base.Initialize();
            PresentationParameters pp = GraphicsDevice.PresentationParameters;
            Program.Log("mg-smoke: Initialize: backbuffer " + pp.BackBufferWidth + "x" + pp.BackBufferHeight +
                " format=" + pp.BackBufferFormat + " depth=" + pp.DepthStencilFormat);
        }

        protected override void LoadContent()
        {
            Program.Log("mg-smoke: LoadContent (no assets)");
            base.LoadContent();
        }

        protected override void Update(GameTime gameTime)
        {
            _updates++;
            if (_updates == 1 || (_updates % 60) == 0)
                Program.Log("mg-smoke: update " + _updates);
            base.Update(gameTime);
        }

        protected override void Draw(GameTime gameTime)
        {
            GraphicsDevice.Clear(Color.CornflowerBlue);
            _draws++;
            if (_draws == 1)
                Program.Log("mg-smoke: first frame cleared (CornflowerBlue)");
            else if ((_draws % 60) == 0)
                Program.Log("mg-smoke: draw " + _draws + "/" + TargetFrames);
            if (_draws >= TargetFrames)
            {
                Program.Log("mg-smoke: " + TargetFrames + " frames drawn, calling Exit()");
                Exit();
            }
            base.Draw(gameTime);
        }
    }
}
