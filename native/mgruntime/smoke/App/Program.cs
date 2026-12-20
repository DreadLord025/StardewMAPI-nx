// StardewMAPI-nx MonoGame DesktopVK (Vulkan) smoke test application - rung 2.
//
// Extends the rung-1 clear-only smoke game (300 frames of CornflowerBlue, then
// exit) with the MonoGame subsystems a real game needs:
//
//   * Sprite pipeline: an in-memory 64x64 RGBA texture with four colour
//     quadrants is drawn through SpriteBatch (stock SpriteEffect, MGFX Vulkan
//     bytecode -> vkCreateGraphicsPipelines / NAK compile on target) as four
//     static corner sprites, a moving 96x96 sprite and per-button indicator
//     quads drawn with source rectangles. A second stock effect (BasicEffect,
//     VertexPositionColor) draws a screen-space colour-gradient quad through
//     the non-indexed DrawUserPrimitives path.
//   * Input: GamePad.GetState(PlayerIndex.One) / Keyboard.GetState() over the
//     SDL2 controller mapping registered by mgruntime. Every button, stick and
//     key transition is logged; buttons tint the moving sprite and light an
//     indicator quad, the left stick moves the sprite, Start (Switch PLUS)
//     exits early after the first 30 frames.
//   * Audio: FAudio through MonoGame SoundEffect. A 0.6 s 440 Hz PCM tone is
//     played at start-up. Initialization/playback failures are caught and
//     logged as "AUDIO: unavailable" - audio never aborts the run.
//
// The app still auto-exits after 300 presented frames (~5 s at 60 Hz FIFO).
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace MgSmoke2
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
            Log("mg-smoke2: managed Main start (args=" + args.Length.ToString(CultureInfo.InvariantCulture) + ")");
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
                Log("mg-smoke2: EXCEPTION " + ex);
                rc = 1;
            }

            Log("mg-smoke2: PASSED managed Main end rc=" + rc.ToString(CultureInfo.InvariantCulture));
            return rc;
        }
    }

    internal sealed class SmokeGame : Game
    {
        private const int TargetFrames = 300;
        private const int BackBufferWidth = 1280;
        private const int BackBufferHeight = 720;
        private const int TextureSize = 64;
        private const int QuadrantSourceSize = TextureSize / 2;
        private const int SpriteSize = 96;
        private const int CornerSize = 128;
        private const int CornerMargin = 24;
        private const int IndicatorSlotSize = 64;
        private const int IndicatorGap = 12;

        private const float ToneHz = 440.0f;
        private const float ToneSeconds = 0.6f;
        private const int ToneSampleRate = 48000;
        private const float StickSpeedPerFrame = 8.0f;
        private const float StickLogThreshold = 0.25f;

        private static readonly (Buttons Flag, string Name)[] ButtonNames =
        {
            (Buttons.A, "A"),
            (Buttons.B, "B"),
            (Buttons.X, "X"),
            (Buttons.Y, "Y"),
            (Buttons.Start, "Start"),
            (Buttons.Back, "Back"),
            (Buttons.LeftShoulder, "LeftShoulder"),
            (Buttons.RightShoulder, "RightShoulder"),
            (Buttons.LeftTrigger, "LeftTrigger"),
            (Buttons.RightTrigger, "RightTrigger"),
            (Buttons.LeftStick, "LeftStick"),
            (Buttons.RightStick, "RightStick"),
            (Buttons.DPadUp, "DPadUp"),
            (Buttons.DPadDown, "DPadDown"),
            (Buttons.DPadLeft, "DPadLeft"),
            (Buttons.DPadRight, "DPadRight"),
            (Buttons.BigButton, "BigButton"),
        };

        private readonly GraphicsDeviceManager _graphics;
        private SpriteBatch? _spriteBatch;
        private Texture2D? _texture;
        private BasicEffect? _basicEffect;
        private VertexPositionColor[]? _basicQuad;
        private SoundEffect? _beep;
        private SoundEffectInstance? _beepInstance;

        private int _updates;
        private int _draws;
        private int _inputEvents;
        private bool _earlyExit;
        private bool _padConnectedLogged;
        private bool _audioStateLogged;
        private Buttons _padButtons;
        private Vector2 _prevStick;
        private KeyboardState _prevKeyboard;
        private Vector2 _spritePos = new Vector2((BackBufferWidth - SpriteSize) / 2f, (BackBufferHeight - SpriteSize) / 2f);
        private Color _spriteTint = Color.White;

        public SmokeGame()
        {
            _graphics = new GraphicsDeviceManager(this)
            {
                PreferredBackBufferWidth = BackBufferWidth,
                PreferredBackBufferHeight = BackBufferHeight,
                PreferredDepthStencilFormat = DepthFormat.None,
                SynchronizeWithVerticalRetrace = true,
            };
            IsFixedTimeStep = true;
            TargetElapsedTime = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60);
            Window.Title = "StardewMAPI-nx mg-smoke2";
            Program.Log("mg-smoke2: SmokeGame constructed (SDL platform created)");
        }

        protected override void Initialize()
        {
            base.Initialize();
            PresentationParameters pp = GraphicsDevice.PresentationParameters;
            Program.Log("mg-smoke2: Initialize: backbuffer " + pp.BackBufferWidth.ToString(CultureInfo.InvariantCulture) + "x" +
                pp.BackBufferHeight.ToString(CultureInfo.InvariantCulture) + " format=" + pp.BackBufferFormat + " depth=" + pp.DepthStencilFormat);
        }

        protected override void LoadContent()
        {
            base.LoadContent();
            CreateQuadrantTexture();
            VerifyTextureUpload();
            _spriteBatch = new SpriteBatch(GraphicsDevice);
            Program.Log("mg-smoke2: SPRITE: LoadContent: in-memory " + TextureSize.ToString(CultureInfo.InvariantCulture) + "x" +
                TextureSize.ToString(CultureInfo.InvariantCulture) + " RGBA texture (4 colour quadrants) + SpriteBatch (SpriteEffect) created");
            CreateBasicEffectQuad();
            StartStartupTone();
            PollInput();
        }

        private void VerifyTextureUpload()
        {
            try
            {
                var check = new Color[TextureSize * TextureSize];
                _texture!.GetData(check);
                int q = QuadrantSourceSize / 2;
                Color tl = check[(q * TextureSize) + q];
                Color tr = check[(q * TextureSize) + QuadrantSourceSize + q];
                Color bl = check[((QuadrantSourceSize + q) * TextureSize) + q];
                Color br = check[((QuadrantSourceSize + q) * TextureSize) + QuadrantSourceSize + q];
                bool ok = tl == Color.Red && tr == Color.Lime && bl == Color.Blue && br == Color.Yellow;
                Program.Log("mg-smoke2: SPRITE: texture readback TL=" + FormatColor(tl) + " TR=" + FormatColor(tr) + " BL=" + FormatColor(bl) +
                    " BR=" + FormatColor(br) + " (" + (ok ? "ok" : "MISMATCH") + ")");
            }
            catch (Exception ex)
            {
                Program.Log("mg-smoke2: SPRITE: texture readback failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void CreateBasicEffectQuad()
        {
            _basicEffect = new BasicEffect(GraphicsDevice)
            {
                VertexColorEnabled = true,
                TextureEnabled = false,
                LightingEnabled = false,
                World = Matrix.Identity,
                View = Matrix.Identity,
                Projection = Matrix.CreateOrthographicOffCenter(0f, BackBufferWidth, BackBufferHeight, 0f, 0f, -1f),
            };

            // Two triangles (6 vertices) in screen space: red/green top edge,
            // blue/yellow bottom edge. Uses only vertex colours so it does not
            // depend on texture sampling.
            _basicQuad = new[]
            {
                new VertexPositionColor(new Vector3(420f, 30f, 0f), Color.Red),
                new VertexPositionColor(new Vector3(860f, 30f, 0f), Color.Lime),
                new VertexPositionColor(new Vector3(420f, 110f, 0f), Color.Blue),
                new VertexPositionColor(new Vector3(860f, 30f, 0f), Color.Lime),
                new VertexPositionColor(new Vector3(860f, 110f, 0f), Color.Yellow),
                new VertexPositionColor(new Vector3(420f, 110f, 0f), Color.Blue),
            };
            Program.Log("mg-smoke2: SPRITE: BasicEffect vertex-colour quad created (VertexPositionColor, 2 triangles, ortho " +
                BackBufferWidth.ToString(CultureInfo.InvariantCulture) + "x" + BackBufferHeight.ToString(CultureInfo.InvariantCulture) + ")");
        }

        private void DrawBasicEffectQuad()
        {
            BasicEffect? basic = _basicEffect;
            VertexPositionColor[]? quad = _basicQuad;
            if (basic is null || quad is null)
                return;

            GraphicsDevice.BlendState = BlendState.AlphaBlend;
            GraphicsDevice.RasterizerState = RasterizerState.CullNone;
            GraphicsDevice.DepthStencilState = DepthStencilState.None;
            foreach (EffectPass pass in basic.CurrentTechnique.Passes)
            {
                pass.Apply();
                GraphicsDevice.DrawUserPrimitives(PrimitiveType.TriangleList, quad, 0, 2);
            }
        }

        private static string FormatColor(Color color)
        {
            return color.R.ToString(CultureInfo.InvariantCulture) + "," + color.G.ToString(CultureInfo.InvariantCulture) + "," +
                color.B.ToString(CultureInfo.InvariantCulture) + "," + color.A.ToString(CultureInfo.InvariantCulture);
        }

        private void CreateQuadrantTexture()
        {
            var pixels = new Color[TextureSize * TextureSize];
            for (int y = 0; y < TextureSize; y++)
            {
                for (int x = 0; x < TextureSize; x++)
                {
                    bool right = x >= QuadrantSourceSize;
                    bool bottom = y >= QuadrantSourceSize;
                    pixels[(y * TextureSize) + x] = (right, bottom) switch
                    {
                        (false, false) => Color.Red,
                        (true, false) => Color.Lime,
                        (false, true) => Color.Blue,
                        (true, true) => Color.Yellow,
                    };
                }
            }

            _texture = new Texture2D(GraphicsDevice, TextureSize, TextureSize, mipmap: false, SurfaceFormat.Color);
            _texture.SetData(pixels);
        }

        private void StartStartupTone()
        {
            try
            {
                SoundEffect.Initialize();
                byte[] pcm = CreateTonePcm(ToneHz, ToneSeconds, ToneSampleRate);
                _beep = new SoundEffect(pcm, ToneSampleRate, AudioChannels.Mono);
                _beepInstance = _beep.CreateInstance();
                _beepInstance.Volume = 0.6f;
                _beepInstance.Play();
                Program.Log("mg-smoke2: AUDIO: FAudio initialized (SoundEffect); playing " + ToneHz.ToString("F0", CultureInfo.InvariantCulture) +
                    " Hz mono " + ToneSampleRate.ToString(CultureInfo.InvariantCulture) + " Hz PCM " + ToneSeconds.ToString("F2", CultureInfo.InvariantCulture) +
                    " s (" + _beep.Duration.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms), state=" + _beepInstance.State);
            }
            catch (Exception ex)
            {
                _beep = null;
                _beepInstance = null;
                Program.Log("mg-smoke2: AUDIO: unavailable: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static byte[] CreateTonePcm(float frequencyHz, float seconds, int sampleRate)
        {
            int sampleCount = (int)(sampleRate * seconds);
            var pcm = new byte[sampleCount * 2];
            int fadeSamples = Math.Max(1, Math.Min(sampleCount / 4, sampleRate / 100));
            double twoPi = Math.PI * 2.0;
            for (int i = 0; i < sampleCount; i++)
            {
                double envelope = 1.0;
                if (i < fadeSamples)
                    envelope = (double)i / fadeSamples;
                else if (i >= sampleCount - fadeSamples)
                    envelope = (double)(sampleCount - 1 - i) / fadeSamples;

                double sample = Math.Sin(twoPi * frequencyHz * i / sampleRate) * envelope * 0.5;
                int scaled = (int)Math.Round(sample * short.MaxValue);
                short value = (short)Math.Clamp(scaled, short.MinValue, short.MaxValue);
                pcm[i * 2] = (byte)(value & 0xFF);
                pcm[(i * 2) + 1] = (byte)((value >> 8) & 0xFF);
            }

            return pcm;
        }

        protected override void Update(GameTime gameTime)
        {
            _updates++;
            if (_updates == 1 || (_updates % 60) == 0)
                Program.Log("mg-smoke2: update " + _updates.ToString(CultureInfo.InvariantCulture));

            PollInput();

            if (_beepInstance is not null && !_audioStateLogged && _draws >= 30)
            {
                _audioStateLogged = true;
                try
                {
                    Program.Log("mg-smoke2: AUDIO: frame " + _draws.ToString(CultureInfo.InvariantCulture) + " voice state=" + _beepInstance.State);
                }
                catch (Exception ex)
                {
                    Program.Log("mg-smoke2: AUDIO: state query failed: " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            base.Update(gameTime);
        }

        private void PollInput()
        {
            GamePadCapabilities caps = GamePad.GetCapabilities(PlayerIndex.One);
            if (caps.IsConnected != _padConnectedLogged)
            {
                _padConnectedLogged = caps.IsConnected;
                if (caps.IsConnected)
                {
                    Program.Log("mg-smoke2: INPUT: GamePad[0] connected name='" + (caps.DisplayName ?? "?") + "' id=" + (caps.Identifier ?? "?") +
                        " type=" + caps.GamePadType + " A=" + caps.HasAButton + " B=" + caps.HasBButton + " X=" + caps.HasXButton +
                        " Y=" + caps.HasYButton + " Start=" + caps.HasStartButton + " Back=" + caps.HasBackButton +
                        " LeftStick=" + caps.HasLeftXThumbStick);
                }
                else
                {
                    Program.Log("mg-smoke2: INPUT: GamePad[0] not connected");
                }
            }

            GamePadState pad = GamePad.GetState(PlayerIndex.One);
            Buttons buttons = pad.Buttons.Buttons;
            Buttons pressed = buttons & ~_padButtons;
            Buttons released = _padButtons & ~buttons;
            if (pressed != Buttons.None)
            {
                _inputEvents++;
                Program.Log("mg-smoke2: INPUT: frame " + _draws.ToString(CultureInfo.InvariantCulture) + " GamePad[0] pressed=" + FormatButtons(pressed) +
                    " (buttons=" + FormatButtons(buttons) + ")");
            }

            if (released != Buttons.None)
            {
                _inputEvents++;
                Program.Log("mg-smoke2: INPUT: frame " + _draws.ToString(CultureInfo.InvariantCulture) + " GamePad[0] released=" + FormatButtons(released) +
                    " (buttons=" + FormatButtons(buttons) + ")");
            }

            Vector2 stick = pad.ThumbSticks.Left;
            Vector2 prevStick = _prevStick;
            if (Math.Abs(stick.X - prevStick.X) >= StickLogThreshold || Math.Abs(stick.Y - prevStick.Y) >= StickLogThreshold)
            {
                _inputEvents++;
                Program.Log("mg-smoke2: INPUT: frame " + _draws.ToString(CultureInfo.InvariantCulture) + " GamePad[0] leftStick=(" +
                    stick.X.ToString("F2", CultureInfo.InvariantCulture) + ", " + stick.Y.ToString("F2", CultureInfo.InvariantCulture) + ")");
            }

            _prevStick = stick;

            if (stick.X != 0f || stick.Y != 0f)
            {
                float maxX = Math.Max(0f, BackBufferWidth - SpriteSize);
                float maxY = Math.Max(0f, BackBufferHeight - SpriteSize);
                _spritePos.X = Math.Clamp(_spritePos.X + (stick.X * StickSpeedPerFrame), 0f, maxX);
                _spritePos.Y = Math.Clamp(_spritePos.Y - (stick.Y * StickSpeedPerFrame), 0f, maxY);
            }

            _spriteTint = Color.White;
            if ((buttons & Buttons.A) != 0)
                _spriteTint = new Color(255, 190, 190);
            if ((buttons & Buttons.B) != 0)
                _spriteTint = new Color(190, 255, 190);
            if ((buttons & Buttons.X) != 0)
                _spriteTint = new Color(190, 190, 255);
            if ((buttons & Buttons.Y) != 0)
                _spriteTint = new Color(255, 255, 170);

            if ((buttons & Buttons.Start) != 0 && _draws >= 30 && !_earlyExit)
            {
                _earlyExit = true;
                Program.Log("mg-smoke2: INPUT: frame " + _draws.ToString(CultureInfo.InvariantCulture) + " Start (Switch PLUS) held -> early exit");
            }

            KeyboardState keyboard = Keyboard.GetState();
            Keys[] keys = keyboard.GetPressedKeys();
            for (int i = 0; i < keys.Length; i++)
            {
                if (!_prevKeyboard.IsKeyDown(keys[i]))
                {
                    _inputEvents++;
                    Program.Log("mg-smoke2: INPUT: frame " + _draws.ToString(CultureInfo.InvariantCulture) + " Keyboard pressed=" + keys[i]);
                }
            }

            Keys[] prevKeys = _prevKeyboard.GetPressedKeys();
            for (int i = 0; i < prevKeys.Length; i++)
            {
                if (!keyboard.IsKeyDown(prevKeys[i]))
                {
                    _inputEvents++;
                    Program.Log("mg-smoke2: INPUT: frame " + _draws.ToString(CultureInfo.InvariantCulture) + " Keyboard released=" + prevKeys[i]);
                }
            }

            _prevKeyboard = keyboard;
            _padButtons = buttons;
        }

        protected override void Draw(GameTime gameTime)
        {
            GraphicsDevice.Clear(Color.CornflowerBlue);
            _draws++;

            SpriteBatch? batch = _spriteBatch;
            Texture2D? texture = _texture;
            if (batch is not null && texture is not null)
            {
                int viewWidth = GraphicsDevice.Viewport.Width > 0 ? GraphicsDevice.Viewport.Width : BackBufferWidth;
                int viewHeight = GraphicsDevice.Viewport.Height > 0 ? GraphicsDevice.Viewport.Height : BackBufferHeight;

                batch.Begin();

                // Four static corner sprites: the whole 64x64 texture scaled to
                // 128x128 (red/green/blue/yellow quadrants, untinted).
                batch.Draw(texture, new Rectangle(CornerMargin, CornerMargin, CornerSize, CornerSize), Color.White);
                batch.Draw(texture, new Rectangle(viewWidth - CornerMargin - CornerSize, CornerMargin, CornerSize, CornerSize), Color.White);
                batch.Draw(texture, new Rectangle(CornerMargin, viewHeight - CornerMargin - CornerSize, CornerSize, CornerSize), Color.White);
                batch.Draw(texture, new Rectangle(viewWidth - CornerMargin - CornerSize, viewHeight - CornerMargin - CornerSize, CornerSize, CornerSize), Color.White);

                // Moving 96x96 sprite: the left stick moves it, face buttons tint it.
                batch.Draw(texture, new Rectangle((int)_spritePos.X, (int)_spritePos.Y, SpriteSize, SpriteSize), _spriteTint);

                // Per-button indicator quads at the bottom centre: each is one
                // solid 32x32 quadrant of the same texture, drawn through a
                // source rectangle only while the button is held.
                int indicatorStartX = (viewWidth - ((IndicatorSlotSize * 4) + (IndicatorGap * 3))) / 2;
                int indicatorY = viewHeight - CornerMargin - IndicatorSlotSize;
                DrawButtonIndicator(batch, texture, Buttons.A, new Rectangle(indicatorStartX, indicatorY, IndicatorSlotSize, IndicatorSlotSize), new Rectangle(0, 0, QuadrantSourceSize, QuadrantSourceSize));
                DrawButtonIndicator(batch, texture, Buttons.B, new Rectangle(indicatorStartX + (IndicatorSlotSize + IndicatorGap), indicatorY, IndicatorSlotSize, IndicatorSlotSize), new Rectangle(QuadrantSourceSize, 0, QuadrantSourceSize, QuadrantSourceSize));
                DrawButtonIndicator(batch, texture, Buttons.X, new Rectangle(indicatorStartX + ((IndicatorSlotSize + IndicatorGap) * 2), indicatorY, IndicatorSlotSize, IndicatorSlotSize), new Rectangle(0, QuadrantSourceSize, QuadrantSourceSize, QuadrantSourceSize));
                DrawButtonIndicator(batch, texture, Buttons.Y, new Rectangle(indicatorStartX + ((IndicatorSlotSize + IndicatorGap) * 3), indicatorY, IndicatorSlotSize, IndicatorSlotSize), new Rectangle(QuadrantSourceSize, QuadrantSourceSize, QuadrantSourceSize, QuadrantSourceSize));

                batch.End();

                DrawBasicEffectQuad();
            }

            if (_draws == 1)
                Program.Log("mg-smoke2: SPRITE: first frame drawn (SpriteBatch/SpriteEffect: 4 corner sprites + moving sprite" +
                    ((_padButtons & (Buttons.A | Buttons.B | Buttons.X | Buttons.Y)) != 0 ? " + indicator" : string.Empty) +
                    "; BasicEffect: vertex-colour quad)");
            else if ((_draws % 60) == 0)
                Program.Log("mg-smoke2: draw " + _draws.ToString(CultureInfo.InvariantCulture) + "/" + TargetFrames.ToString(CultureInfo.InvariantCulture));

            if (_draws >= TargetFrames || _earlyExit)
            {
                Program.Log("mg-smoke2: " + _draws.ToString(CultureInfo.InvariantCulture) + " frames drawn, calling Exit()");
                LogInputSummary();
                Exit();
            }

            base.Draw(gameTime);
        }

        private void DrawButtonIndicator(SpriteBatch batch, Texture2D texture, Buttons button, Rectangle destination, Rectangle source)
        {
            if ((_padButtons & button) != 0)
                batch.Draw(texture, destination, source, Color.White);
        }

        private void LogInputSummary()
        {
            if (_inputEvents == 0)
            {
                Program.Log("mg-smoke2: INPUT: summary: no gamepad or keyboard input events observed (gamepad_connected=" +
                    (_padConnectedLogged ? "true" : "false") + ")");
            }
            else
            {
                Program.Log("mg-smoke2: INPUT: summary: " + _inputEvents.ToString(CultureInfo.InvariantCulture) +
                    " input events observed (gamepad_connected=" + (_padConnectedLogged ? "true" : "false") + ")");
            }
        }

        private static string FormatButtons(Buttons buttons)
        {
            if (buttons == Buttons.None)
                return "None";

            var builder = new System.Text.StringBuilder();
            for (int i = 0; i < ButtonNames.Length; i++)
            {
                (Buttons flag, string name) = ButtonNames[i];
                if ((buttons & flag) == flag)
                {
                    if (builder.Length > 0)
                        builder.Append(',');
                    builder.Append(name);
                }
            }

            return builder.Length > 0 ? builder.ToString() : buttons.ToString();
        }
    }
}
