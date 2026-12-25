using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace StardewMAPI.Nx.ModContent;

/// <summary>
/// In-game loading status screen shown while the game blocks in long startup/farm
/// creation loads (patched into <c>Game1.LoadContent</c> and <c>Game1.loadForNewGame</c>
/// by the GamePatcher <c>loading-screen</c> pass). Draws one frame with a black
/// background and a small built-in 5x7 pixel font, then presents it so the player
/// sees a status message instead of a black/frozen screen. Never throws: any
/// failure is swallowed and the game continues as if nothing happened.
/// </summary>
public static class LoadingScreen
{
    private static readonly Color BackgroundColor = new(12, 12, 18);
    private static readonly Color TitleColor = new(242, 238, 222);
    private static readonly Color SubtitleColor = new(142, 186, 232);
    private static readonly Color AccentColor = new(96, 150, 210);

    private static Texture2D? _pixel;
    private static SpriteBatch? _batch;
    private static GraphicsDevice? _device;

    /// <summary>Draws a full-screen loading message (title + subtitle) and presents it once.</summary>
    public static void Show(Game? game, string? title, string? subtitle)
    {
        GraphicsDevice? device = null;
        try
        {
            if (game?.Services is { } services && services.GetService(typeof(IGraphicsDeviceService)) is IGraphicsDeviceService service)
            {
                device = service.GraphicsDevice;
            }
        }
        catch (Exception ex)
        {
            Log("service lookup failed: " + ex.Message);
        }

        if (device is null)
        {
            try
            {
                device = game?.GraphicsDevice;
            }
            catch (Exception ex)
            {
                Log("Game.GraphicsDevice failed: " + ex.Message);
            }
        }

        ShowCore(device, title, subtitle);
    }

    /// <summary>Draws a full-screen loading message using an explicit GraphicsDevice (injected hook path).</summary>
    public static void Show(GraphicsDevice? device, string? title, string? subtitle)
    {
        ShowCore(device, title, subtitle);
    }

    private static void ShowCore(GraphicsDevice? device, string? title, string? subtitle)
    {
        try
        {
            Log($"enter device={(device is null ? "null" : "ok")}");
            if (device is null)
            {
                return;
            }

            if (_pixel is null || _batch is null || !ReferenceEquals(_device, device) || _pixel.IsDisposed || _batch.IsDisposed)
            {
                _device = device;
                _pixel = new Texture2D(device, 1, 1);
                _pixel.SetData(new[] { Color.White });
                _batch = new SpriteBatch(device);
            }

            int width = device.Viewport.Width;
            int height = device.Viewport.Height;
            Log($"viewport={width}x{height} managedMB={GC.GetTotalMemory(false) / (1024 * 1024)} title={title}");
            if (width <= 0 || height <= 0)
            {
                return;
            }

            int titleScale = Math.Clamp(width / 135, 3, 9);
            int subtitleScale = Math.Max(2, titleScale / 2);
            int titleY = height / 2 - titleScale * 9;
            int subtitleY = height / 2 + titleScale * 5;

            _batch.Begin();
            _batch.Draw(_pixel, new Rectangle(0, 0, width, height), BackgroundColor);
            if (!string.IsNullOrEmpty(title))
            {
                DrawCentered(_batch, _pixel, title!, width, titleY, titleScale, TitleColor);
            }

            if (!string.IsNullOrEmpty(subtitle))
            {
                DrawCentered(_batch, _pixel, subtitle!, width, subtitleY, subtitleScale, SubtitleColor);
            }

            // Small accent rule under the title.
            int ruleWidth = Math.Min(width - 80, Math.Max(160, width / 3));
            int ruleHeight = Math.Max(2, titleScale / 2);
            int ruleX = (width - ruleWidth) / 2;
            int ruleY = subtitleY - titleScale * 3;
            if (ruleY > 0)
            {
                _batch.Draw(_pixel, new Rectangle(ruleX, ruleY, ruleWidth, ruleHeight), AccentColor);
            }

            _batch.End();
            Log("draw done; presenting");
            device.Present();
            Log("presented");
        }
        catch (Exception ex)
        {
            // Cosmetic only: never break the game because the loading screen failed.
            Log("failed: " + ex);
        }
    }

    private static void Log(string message)
    {
        try
        {
            Console.Error.WriteLine("[loading-screen] " + message);
        }
        catch
        {
            // ignore logging failures
        }
    }

    private static void DrawCentered(SpriteBatch batch, Texture2D pixel, string text, int screenWidth, int y, int scale, Color color)
    {
        text = text.ToUpperInvariant();
        int advance = 6 * scale;
        int totalWidth = (text.Length * advance) - scale;
        int x = (screenWidth - totalWidth) / 2;
        foreach (char c in text)
        {
            string glyph = Glyph(c);
            for (int row = 0; row < 7; row++)
            {
                int rowOffset = row * 5;
                for (int col = 0; col < 5; col++)
                {
                    if (glyph[rowOffset + col] == '#')
                    {
                        batch.Draw(pixel, new Rectangle(x + (col * scale), y + (row * scale), scale, scale), color);
                    }
                }
            }

            x += advance;
        }
    }

    private static string Glyph(char c) => c switch
    {
        'A' => ".###.#...##...#######...##...##...#",
        'B' => "####.#...##...#####.#...##...#####.",
        'C' => ".###.#...##....#....#....#...#.###.",
        'D' => "###..#..#.#...##...##...##..#.###..",
        'E' => "######....#....####.#....#....#####",
        'F' => "######....#....####.#....#....#....",
        'G' => ".###.#...##....#.####...##...#.###.",
        'H' => "#...##...##...#######...##...##...#",
        'I' => ".###...#....#....#....#....#...###.",
        'J' => "..###...#....#....#....#.#..#..##..",
        'K' => "#...##..#.#.#..##...#.#..#..#.#...#",
        'L' => "#....#....#....#....#....#....#####",
        'M' => "#...###.###.#.##.#.##...##...##...#",
        'N' => "#...###..##.#.##..###...##...##...#",
        'O' => ".###.#...##...##...##...##...#.###.",
        'P' => "####.#...##...#####.#....#....#....",
        'Q' => ".###.#...##...##...##.#.##..#..##.#",
        'R' => "####.#...##...#####.#.#..#..#.#...#",
        'S' => ".#####....#.....###.....#....#####.",
        'T' => "#####..#....#....#....#....#....#..",
        'U' => "#...##...##...##...##...##...#.###.",
        'V' => "#...##...##...##...##...#.#.#...#..",
        'W' => "#...##...##...##.#.##.#.###.###...#",
        'X' => "#...##...#.#.#...#...#.#.#...##...#",
        'Y' => "#...##...#.#.#...#....#....#....#..",
        'Z' => "#####....#...#...#...#...#....#####",
        '0' => ".###.#...##..###.#.###..##...#.###.",
        '1' => "..#...##....#....#....#....#...###.",
        '2' => ".###.#...#....#...#...#...#...#####",
        '3' => "####.....#....#.###.....#....#####.",
        '4' => "...#...##..#.#.#..#.#####...#....#.",
        '5' => "######....####.....#....##...#.###.",
        '6' => ".###.#....#....####.#...##...#.###.",
        '7' => "#####....#...#...#...#....#....#...",
        '8' => ".###.#...##...#.###.#...##...#.###.",
        '9' => ".###.#...##...#.####....#....#.###.",
        '.' => "..........................##...##..",
        ',' => ".....................##...##...#...",
        ':' => "......##...##........##...##.......",
        '-' => "...............#####...............",
        '!' => "..#....#....#....#....#.........#..",
        '/' => "....#...#....#...#...#....#...#....",
        '(' => "...#...#....#....#....#....#.....#.",
        ')' => ".#.....#....#....#....#....#...#...",
        _ => "...................................",
    };
}
