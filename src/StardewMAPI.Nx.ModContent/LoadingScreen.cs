using System.Globalization;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace StardewMAPI.Nx.ModContent;

/// <summary>
/// In-game loading status screen shown while the game blocks in long startup/farm
/// creation loads (patched into <c>Game1.LoadContent</c>, <c>Game1.loadForNewGame</c>
/// and <c>Game1.Draw</c> by the GamePatcher <c>loading-screen</c> pass). Draws a
/// black background, a title/subtitle, a progress bar and a status line with a small
/// built-in 5x7 pixel font, then presents it. Progress is refreshed by
/// <see cref="Progress"/>/<see cref="Tick"/>/<see cref="AssetLoading"/> calls from
/// SMAPI and the content manager (throttled redraws on the main thread); the bar
/// combines explicit done/total fractions with an elapsed-time estimate persisted
/// in <c>/switch/StardewMAPI-nx/loading-stats.txt</c> between runs. Never throws:
/// any failure is swallowed and the game continues as if nothing happened.
/// </summary>
public static class LoadingScreen
{
    private static readonly Color BackgroundColor = new(12, 12, 18);
    private static readonly Color TitleColor = new(242, 238, 222);
    private static readonly Color SubtitleColor = new(142, 186, 232);
    private static readonly Color AccentColor = new(96, 150, 210);
    private static readonly Color TrackColor = new(40, 44, 58);
    private static readonly Color StatusColor = new(196, 198, 206);

    private const int MinRedrawMs = 300;
    private const double DefaultStartupSeconds = 300.0;
    private const double DefaultFarmSeconds = 120.0;
    private const string DefaultStatsPath = "/switch/StardewMAPI-nx/loading-stats.txt";

    private static Texture2D? _pixel;
    private static SpriteBatch? _batch;
    private static GraphicsDevice? _device;

    private static bool _active;
    private static bool _drawFailed;
    private static string _title = "";
    private static string _subtitle = "";
    private static string _label = "";
    private static double _bar;
    private static double _barFloor;
    private static long _phaseStartMs;
    private static double _expectedSec = DefaultStartupSeconds;
    private static long _sessionStartMs;
    private static long _lastDrawMs;
    private static long _lastLogMs;
    private static int _assetCount;
    private static int _explicitDone;
    private static int _explicitTotal;

    /// <summary>Whether a loading session is active (between Show and Hide).</summary>
    public static bool IsActive => _active;

    /// <summary>Draws a full-screen loading message using a Game's graphics device (legacy path).</summary>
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

        BeginSession(device, title, subtitle);
    }

    /// <summary>Starts a loading session and draws the first frame using an explicit GraphicsDevice.</summary>
    public static void Show(GraphicsDevice? device, string? title, string? subtitle)
    {
        BeginSession(device, title, subtitle);
    }

    /// <summary>Updates the stage title/subtitle and redraws (e.g. switching from mod loading to content loading).</summary>
    public static void Stage(string? title, string? subtitle)
    {
        if (!_active)
        {
            return;
        }

        if (!string.IsNullOrEmpty(title))
        {
            _title = title!;
        }

        if (subtitle is not null)
        {
            _subtitle = subtitle;
        }

        _label = "";
        // New stage: the next progress/time range starts from the current bar value.
        _barFloor = Math.Min(_bar, 0.90);
        _phaseStartMs = Now();
        Log($"stage title='{_title}' subtitle='{_subtitle}' elapsed={ElapsedSeconds():F1}s managedMB={ManagedMb()}");
        RequestDraw(force: true);
    }

    /// <summary>Reports done/total progress for the current stage mapped onto a bar range [min,max] (0..1).</summary>
    public static void Progress(string label, int done, int total, double min, double max)
    {
        if (!_active)
        {
            return;
        }

        _label = Sanitize(label);
        _explicitDone = done;
        _explicitTotal = total;
        if (total > 0)
        {
            double fraction = Math.Clamp((double)done / total, 0.0, 1.0);
            double floor = Math.Clamp(min, _barFloor, 0.97);
            double ceiling = Math.Clamp(max, floor, 0.985);
            _bar = Math.Max(_bar, floor + (ceiling - floor) * fraction);
        }
        else
        {
            TimeTick();
        }

        LogTransition($"progress '{_label}' {done}/{total} bar={(int)(_bar * 100)}% elapsed={ElapsedSeconds():F1}s");
        RequestDraw(force: false);
    }

    /// <summary>Reports an activity label without a known total; the bar advances with the elapsed-time estimate.</summary>
    public static void Tick(string label)
    {
        if (!_active)
        {
            return;
        }

        _label = Sanitize(label);
        _explicitTotal = 0;
        TimeTick();
        LogTransition($"tick '{_label}' bar={(int)(_bar * 100)}% elapsed={ElapsedSeconds():F1}s");
        RequestDraw(force: false);
    }

    /// <summary>Reports that SMAPI is about to load an asset from the content pipeline.</summary>
    public static void AssetLoading(string? assetName)
    {
        if (!_active)
        {
            return;
        }

        _assetCount++;
        _explicitTotal = 0;
        _label = Sanitize("LOADING " + (string.IsNullOrEmpty(assetName) ? "CONTENT" : assetName));
        TimeTick();
        LogTransition($"asset #{_assetCount} '{_label}' bar={(int)(_bar * 100)}% elapsed={ElapsedSeconds():F1}s");
        RequestDraw(force: false);
    }

    /// <summary>Ends the loading session and stores the measured duration for future progress estimates.</summary>
    public static void Hide()
    {
        if (!_active)
        {
            return;
        }

        double elapsed = ElapsedSeconds();
        Log($"hide title='{_title}' elapsed={elapsed:F1}s assets={_assetCount} finalBar={(int)(_bar * 100)}% managedMB={ManagedMb()}");
        _active = false;
        _label = "";
        if (elapsed >= 3.0 && elapsed < 3600.0 && _title.Length > 0)
        {
            SaveExpectedSeconds(_title, elapsed);
        }
    }

    private static void BeginSession(GraphicsDevice? device, string? title, string? subtitle)
    {
        try
        {
            Log($"enter device={(device is null ? "null" : "ok")} title={title}");
            _title = title ?? "";
            _subtitle = subtitle ?? "";
            _label = "";
            _bar = 0.0;
            _barFloor = 0.0;
            _phaseStartMs = _sessionStartMs;
            _assetCount = 0;
            _explicitDone = 0;
            _explicitTotal = 0;
            _drawFailed = false;
            _sessionStartMs = Now();
            _lastDrawMs = 0;
            _lastLogMs = Now();
            _expectedSec = LoadExpectedSeconds(_title);
            _active = device is not null;
            if (device is null)
            {
                return;
            }

            Log($"session '{_title}' expected={_expectedSec:F0}s managedMB={ManagedMb()}");
            DrawCore(device, force: true);
        }
        catch (Exception ex)
        {
            Log("begin failed: " + ex.Message);
        }
    }

    private static void TimeTick()
    {
        // Advance from the current bar floor towards 98% over the phase's expected duration
        // (session expectation minus the time already spent before this stage started).
        double phaseElapsed = Math.Max(0.0, (Now() - _phaseStartMs) / 1000.0);
        double elapsedBeforePhase = Math.Max(0.0, (_phaseStartMs - _sessionStartMs) / 1000.0);
        double expectedPhase = Math.Max(15.0, _expectedSec - Math.Min(elapsedBeforePhase, _expectedSec * 0.85));
        double fraction = Math.Min(1.0, phaseElapsed / expectedPhase);
        double floor = Math.Clamp(_barFloor, 0.0, 0.90);
        _bar = Math.Max(_bar, floor + (0.985 - floor) * fraction);
    }

    private static void RequestDraw(bool force)
    {
        if (!_active || _device is null || _drawFailed)
        {
            return;
        }

        long now = Now();
        if (!force && now - _lastDrawMs < MinRedrawMs)
        {
            return;
        }

        DrawCore(_device, force);
    }

    private static void DrawCore(GraphicsDevice? device, bool force)
    {
        try
        {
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
            if (width <= 0 || height <= 0)
            {
                return;
            }

            _lastDrawMs = Now();
            if (force)
            {
                Log($"viewport={width}x{height} managedMB={ManagedMb()} title={_title}");
            }

            int titleScale = Math.Clamp(width / 135, 3, 9);
            int subtitleScale = Math.Max(2, titleScale / 2);
            int statusScale = Math.Max(2, titleScale / 3);
            int titleY = height / 2 - titleScale * 16;
            int subtitleY = titleY + titleScale * 9 + subtitleScale * 7;

            _batch.Begin();
            _batch.Draw(_pixel!, new Rectangle(0, 0, width, height), BackgroundColor);
            if (_title.Length > 0)
            {
                DrawCentered(_batch!, _pixel!, _title, width, titleY, titleScale, TitleColor);
            }

            // Accent rule under the title.
            int ruleWidth = Math.Min(width - 80, Math.Max(160, width / 3));
            int ruleHeight = Math.Max(2, titleScale / 2);
            int ruleX = (width - ruleWidth) / 2;
            int ruleY = titleY + titleScale * 8;
            _batch!.Draw(_pixel!, new Rectangle(ruleX, ruleY, ruleWidth, ruleHeight), AccentColor);

            if (_subtitle.Length > 0)
            {
                DrawCentered(_batch, _pixel!, _subtitle, width, subtitleY, subtitleScale, SubtitleColor);
            }

            // Progress bar.
            int barWidth = Math.Min(width - 240, Math.Max(420, width / 2));
            int barHeight = Math.Max(6, titleScale);
            int barX = (width - barWidth) / 2;
            int barY = subtitleY + subtitleScale * 7 + titleScale * 4;
            _batch.Draw(_pixel!, new Rectangle(barX - 4, barY - 4, barWidth + 8, barHeight + 8), TrackColor);
            int fillWidth = (int)(barWidth * Math.Clamp(_bar, 0.0, 1.0));
            if (fillWidth > 0)
            {
                _batch.Draw(_pixel!, new Rectangle(barX, barY, fillWidth, barHeight), AccentColor);
            }

            // Status line: label + percent + elapsed / estimated remaining.
            string status = BuildStatus(width, statusScale);
            if (status.Length > 0)
            {
                DrawCentered(_batch, _pixel!, status, width, barY + barHeight + titleScale * 4, statusScale, StatusColor);
            }

            _batch.End();
            if (force)
            {
                Log("draw done; presenting");
            }

            device.Present();
        }
        catch (Exception ex)
        {
            // Cosmetic only: never break the game because the loading screen failed, and
            // do not retry a broken device on every asset load.
            _drawFailed = true;
            Log("failed: " + ex.Message);
        }
    }

    private static string BuildStatus(int width, int statusScale)
    {
        int elapsedSec = (int)ElapsedSeconds();
        int remainingSec = Math.Max(0, (int)Math.Ceiling(_expectedSec - ElapsedSeconds()));
        int percent = (int)(Math.Clamp(_bar, 0.0, 1.0) * 100.0);
        string percentText = percent.ToString(CultureInfo.InvariantCulture) + "%";
        string timeText = FormatTime(elapsedSec) + " +" + FormatTime(remainingSec);
        string tail = _explicitTotal > 0
            ? _explicitDone.ToString(CultureInfo.InvariantCulture) + "/" + _explicitTotal.ToString(CultureInfo.InvariantCulture) + "  " + percentText
            : percentText + "  " + timeText;

        // Reserve room for the tail; trim the label to fit one status line.
        int maxChars = Math.Max(16, (width - 120) / (6 * statusScale));
        int labelChars = Math.Max(0, maxChars - tail.Length - 4);
        string label = _label;
        if (labelChars == 0)
        {
            label = "";
        }
        else if (label.Length > labelChars)
        {
            label = label.Substring(0, Math.Max(1, labelChars - 3)).TrimEnd() + "...";
        }

        return label.Length > 0 ? label + "  " + tail : tail;
    }

    private static string FormatTime(int seconds)
    {
        if (seconds < 0)
        {
            seconds = 0;
        }

        if (seconds >= 3600)
        {
            return (seconds / 3600).ToString(CultureInfo.InvariantCulture) + "h" + ((seconds / 60) % 60).ToString("00", CultureInfo.InvariantCulture) + "m";
        }

        return (seconds / 60).ToString(CultureInfo.InvariantCulture) + ":" + (seconds % 60).ToString("00", CultureInfo.InvariantCulture);
    }

    private static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var sb = new StringBuilder(text!.Length);
        foreach (char raw in text)
        {
            char c = char.ToUpperInvariant(raw);
            bool allowed = (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == ' ' || c == '/' || c == '-' || c == '_' || c == '.' || c == ':' || c == '+' || c == '%' || c == '(' || c == ')' || c == '!';
            sb.Append(allowed ? c : ' ');
        }

        string result = sb.ToString().Trim();
        return result.Length > 72 ? result.Substring(0, 72) : result;
    }

    private static double ElapsedSeconds()
    {
        return Math.Max(0.0, (Now() - _sessionStartMs) / 1000.0);
    }

    private static long Now()
    {
        return Environment.TickCount64;
    }

    private static int ManagedMb()
    {
        return (int)(GC.GetTotalMemory(false) / (1024 * 1024));
    }

    private static void LogTransition(string message)
    {
        long now = Now();
        if (now - _lastLogMs < 2000)
        {
            return;
        }

        _lastLogMs = now;
        Log(message);
    }

    // --- timing estimate cache (plain key=seconds lines on the SD card) ---

    private static string StatsPath()
    {
        try
        {
            string? env = Environment.GetEnvironmentVariable("STARDEWMAPI_NX_LOADING_STATS");
            if (!string.IsNullOrEmpty(env))
            {
                return env!;
            }
        }
        catch
        {
            // ignore
        }

        return DefaultStatsPath;
    }

    private static double LoadExpectedSeconds(string title)
    {
        double fallback = title.Contains("FARM", StringComparison.OrdinalIgnoreCase) ? DefaultFarmSeconds : DefaultStartupSeconds;
        try
        {
            string path = StatsPath();
            if (File.Exists(path))
            {
                foreach (string line in File.ReadAllLines(path))
                {
                    int eq = line.LastIndexOf('=');
                    if (eq <= 0)
                    {
                        continue;
                    }

                    if (string.Equals(line.Substring(0, eq).Trim(), title, StringComparison.OrdinalIgnoreCase) &&
                        double.TryParse(line.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) &&
                        seconds >= 3.0 && seconds <= 3600.0)
                    {
                        return seconds;
                    }
                }
            }
        }
        catch
        {
            // ignore cache read failures
        }

        return fallback;
    }

    private static void SaveExpectedSeconds(string title, double seconds)
    {
        try
        {
            string path = StatsPath();
            var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(path))
            {
                foreach (string line in File.ReadAllLines(path))
                {
                    int eq = line.LastIndexOf('=');
                    if (eq > 0)
                    {
                        entries[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
                }
            }

            // Keep the previous value mostly (smooth over runs) so a one-off slow run
            // does not wreck the estimate; 0.5 * old + 0.5 * new.
            double value = seconds;
            if (entries.TryGetValue(title, out string? oldText) &&
                double.TryParse(oldText, NumberStyles.Float, CultureInfo.InvariantCulture, out double oldVal) &&
                oldVal >= 3.0 && oldVal <= 3600.0)
            {
                value = (oldVal + seconds) * 0.5;
            }

            entries[title] = value.ToString("F1", CultureInfo.InvariantCulture);
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir!);
            }

            var lines = new List<string>();
            foreach (KeyValuePair<string, string> entry in entries)
            {
                lines.Add(entry.Key + "=" + entry.Value);
            }

            File.WriteAllLines(path, lines);
        }
        catch
        {
            // ignore cache write failures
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
        '+' => "....." + "..#.." + "..#.." + "#####" + "..#.." + "..#.." + ".....",
        '%' => "##..." + "##..#" + "...#." + "..#.." + ".#..." + "#..##" + "...##",
        '!' => "..#....#....#....#....#.........#..",
        '/' => "....#...#....#...#...#....#...#....",
        '(' => "...#...#....#....#....#....#.....#.",
        ')' => ".#.....#....#....#....#....#...#...",
        '_' => "....." + "....." + "....." + "....." + "....." + "....." + "#####",
        _ => "...................................",
    };
}
