using System.Globalization;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace StardewMAPI.Nx.ModContent;

/// <summary>
/// Non-blocking in-game error/warning toasts drawn in the top-left corner of the screen.
/// <para>
/// <see cref="Notify"/> is thread-safe and never throws: it queues a short ASCII-safe summary
/// (full details stay in the log written by the caller and mirrored to stderr), dedupes identical
/// messages, keeps at most 3 toasts visible (the rest are aggregated in a "+N more" line), and
/// fades each toast out after ~10 seconds. <see cref="DrawOverlay"/> is called at the end of
/// <c>Game1.Draw(GameTime)</c> by the loading-screen patch (and from the loading screen itself
/// while a blocking load is running); all draw failures are swallowed.
/// </para>
/// </summary>
public static class ToastOverlay
{
    private const int MaxStoredEntries = 32;
    private const int MaxVisibleEntries = 3;
    private const int DefaultDurationMs = 10_000;
    private const int DefaultFadeMs = 2_000;
    private const int MaxTitleChars = 56;
    private const int MaxMessageChars = 180;
    private const long DrawRetryIntervalMs = 5_000;

    private static readonly object Sync = new();
    private static readonly List<Entry> Entries = new();
    private static Func<long>? ClockOverride;
    private static long LastClockMs;
    private static long NextSequence;

    private static Texture2D? _pixel;
    private static SpriteBatch? _batch;
    private static GraphicsDevice? _device;
    private static readonly ToastDrawFailureGuard DrawGuard = new(DrawRetryIntervalMs);

    private sealed class Entry
    {
        public string Title = "";
        public string Message = "";
        public bool IsError;
        public long FirstMs;
        public long LastMs;
        public long Sequence;
        public int DurationMs = DefaultDurationMs;
        public int Count = 1;
    }

    /// <summary>Queue a non-blocking toast. Safe from any thread; never throws.</summary>
    /// <param name="title">Short ASCII-safe title (e.g. "Mod load failed").</param>
    /// <param name="message">Short summary; non-ASCII text is transliterated or replaced with '?' (write full details to the log).</param>
    /// <param name="isError"><see langword="true"/> for red error styling, <see langword="false"/> for amber warning styling.</param>
    /// <param name="durationMs">Total lifetime including fade-out (clamped to 1-60 seconds; default 10 s).</param>
    public static void Notify(string? title, string? message, bool isError = true, int durationMs = DefaultDurationMs)
    {
        try
        {
            string cleanTitle = OverlayText.Sanitize(title, MaxTitleChars, uppercase: false);
            if (cleanTitle.Length == 0)
            {
                cleanTitle = isError ? "Error" : "Warning";
            }

            string cleanMessage = OverlayText.Sanitize(message, MaxMessageChars, uppercase: false);
            int duration = Math.Clamp(durationMs, 1000, 60_000);
            long now = Now();
            bool added = false;

            lock (Sync)
            {
                Entry? existing = null;
                for (int i = 0; i < Entries.Count; i++)
                {
                    Entry candidate = Entries[i];
                    if (candidate.IsError == isError &&
                        string.Equals(candidate.Title, cleanTitle, StringComparison.Ordinal) &&
                        string.Equals(candidate.Message, cleanMessage, StringComparison.Ordinal))
                    {
                        existing = candidate;
                        break;
                    }
                }

                if (existing is not null)
                {
                    existing.Count++;
                    existing.LastMs = now;
                    existing.DurationMs = Math.Max(existing.DurationMs, duration);
                }
                else
                {
                    if (Entries.Count >= MaxStoredEntries)
                    {
                        // Evict the least-recently-updated entry (same order as display: LastMs, then insertion sequence).
                        int oldestIndex = 0;
                        for (int i = 1; i < Entries.Count; i++)
                        {
                            Entry candidate = Entries[i];
                            Entry current = Entries[oldestIndex];
                            if (candidate.LastMs < current.LastMs || (candidate.LastMs == current.LastMs && candidate.Sequence < current.Sequence))
                            {
                                oldestIndex = i;
                            }
                        }

                        Entries.RemoveAt(oldestIndex);
                    }

                    Entries.Add(new Entry
                    {
                        Title = cleanTitle,
                        Message = cleanMessage,
                        IsError = isError,
                        FirstMs = now,
                        LastMs = now,
                        Sequence = ++NextSequence,
                        DurationMs = duration,
                    });
                    added = true;
                }

                PruneExpiredLocked(now);
            }

            if (added)
            {
                Log($"toast {(isError ? "ERROR" : "WARN")} '{cleanTitle}': {cleanMessage} (shown for {duration / 1000}s)");
            }
        }
        catch
        {
            // never break game code because a toast failed
        }
    }

    /// <summary>Remove all queued toasts (e.g. when returning to the title screen or starting a new game).</summary>
    public static void DismissAll()
    {
        try
        {
            lock (Sync)
            {
                Entries.Clear();
            }
        }
        catch
        {
            // cosmetic only
        }
    }

    /// <summary>Draw the active toasts in the top-left corner using <paramref name="device"/>; never throws.</summary>
    /// <param name="device">The game's graphics device, or <see langword="null"/> to do nothing.</param>
    public static void DrawOverlay(GraphicsDevice? device)
    {
        if (device is null)
        {
            return;
        }

        try
        {
            if (!HasActiveToasts())
            {
                return;
            }

            if (DrawGuard.ShouldSkip(device, Now()))
            {
                return; // transient failure: skip while the same device is still failing, retry after the interval
            }

            if (_pixel is null || _batch is null || !ReferenceEquals(_device, device) || _pixel.IsDisposed || _batch.IsDisposed)
            {
                DrawGuard.Clear();
                if (!EnsureResources(device))
                {
                    DrawGuard.RecordFailure(device, Now());
                    return;
                }
            }

            int width = device.Viewport.Width;
            int height = device.Viewport.Height;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            _batch!.Begin();
            try
            {
                DrawInto(_batch, _pixel!, width, height);
            }
            finally
            {
                _batch.End();
            }
        }
        catch (Exception ex)
        {
            DrawGuard.RecordFailure(device, Now());
            DisposeResources();
            Log("toast draw failed: " + ex.Message);
        }
    }

    /// <summary>Draw active toasts into an already-open <paramref name="batch"/> (used by the loading screen); never throws.</summary>
    internal static void DrawInto(SpriteBatch batch, Texture2D pixel, int width, int height)
    {
        try
        {
            if (width <= 0 || height <= 0)
            {
                return;
            }

            long now = Now();
            lock (Sync)
            {
                PruneExpiredLocked(now);
                Entry[] visible = ActiveOrderedLocked(now);
                if (visible.Length == 0)
                {
                    return;
                }

                // ActiveOrderedLocked returns newest first; draw in that order so the newest sits at the top.
                var items = new List<Entry>();
                int take = Math.Min(MaxVisibleEntries, visible.Length);
                for (int i = 0; i < take; i++)
                {
                    items.Add(visible[i]);
                }

                DrawItems(batch, pixel, width, height, items, now, BuildOverflowLabel(visible, take));
            }
        }
        catch
        {
            // cosmetic only
        }
    }

    private readonly record struct ToastLayout(int Scale, int MarginX, int MarginY, int MaxPanelWidth, int MaxChars, int Padding, int LineHeight, int AccentWidth, int Gap);

    private static ToastLayout ComputeLayout(int width, int height)
    {
        int scale = Math.Clamp(width / 400, 2, 5);
        int marginX = Math.Max(16, width / 48);
        int marginY = Math.Max(12, height / 36);
        int maxPanelWidth = Math.Max(160, Math.Min(width - (2 * marginX), (int)(width * 0.42)));
        int padding = 5 * scale;
        int lineHeight = 8 * scale;
        int accentWidth = Math.Max(3, 2 * scale);
        int gap = 3 * scale;
        // Reserve the accent strip and both paddings so wrapped text always fits inside the panel.
        int availableTextWidth = Math.Max(0, maxPanelWidth - accentWidth - (2 * padding) + scale);
        int maxChars = Math.Max(8, availableTextWidth / (6 * scale));
        return new ToastLayout(scale, marginX, marginY, maxPanelWidth, maxChars, padding, lineHeight, accentWidth, gap);
    }

    private static string BuildOverflowLabel(Entry[] ordered, int visibleCount)
    {
        int hidden = ordered.Length - visibleCount;
        if (hidden <= 0)
        {
            return "";
        }

        bool anyError = false;
        for (int i = visibleCount; i < ordered.Length; i++)
        {
            if (ordered[i].IsError)
            {
                anyError = true;
                break;
            }
        }

        return "+" + hidden.ToString(CultureInfo.InvariantCulture) + (anyError ? " MORE ERROR(S) - SEE LOG" : " MORE WARNING(S) - SEE LOG");
    }

    private static void DrawItems(SpriteBatch batch, Texture2D pixel, int width, int height, List<Entry> items, long now, string overflowLabel)
    {
        ToastLayout layout = ComputeLayout(width, height);
        int scale = layout.Scale;
        int marginX = layout.MarginX;
        int marginY = layout.MarginY;
        int maxPanelWidth = layout.MaxPanelWidth;
        int maxChars = layout.MaxChars;
        int padding = layout.Padding;
        int lineHeight = layout.LineHeight;
        int accentWidth = layout.AccentWidth;
        int gap = layout.Gap;
        int y = marginY;

        Color errorAccent = new(232, 92, 84);
        Color warningAccent = new(236, 178, 72);
        Color titleColor = new(246, 244, 236);
        Color bodyColor = new(208, 210, 218);
        Color panelColor = new(16, 16, 24);

        foreach (Entry entry in items)
        {
            float alpha = ComputeAlpha(entry, now);
            if (alpha <= 0f)
            {
                continue;
            }

            string title = OverlayText.ToAsciiUpper(entry.Title);
            if (entry.Count > 1)
            {
                title += " X" + entry.Count.ToString(CultureInfo.InvariantCulture);
            }

            List<string> titleLines = Wrap(title, maxChars, 2);
            List<string> messageLines = entry.Message.Length > 0 ? Wrap(OverlayText.ToAsciiUpper(entry.Message), maxChars, 3) : new List<string>();
            int textWidth = 0;
            foreach (string line in titleLines)
            {
                textWidth = Math.Max(textWidth, line.Length * 6 * scale - scale);
            }

            foreach (string line in messageLines)
            {
                textWidth = Math.Max(textWidth, line.Length * 6 * scale - scale);
            }

            int panelWidth = Math.Min(maxPanelWidth, Math.Max(80, textWidth + (2 * padding) + accentWidth));
            int panelHeight = (2 * padding) + ((titleLines.Count + messageLines.Count) * lineHeight) - (2 * scale);
            int panelX = marginX;
            int panelY = y;
            if (panelY + panelHeight > height - marginY)
            {
                break; // no room left on screen
            }

            Color accent = entry.IsError ? errorAccent : warningAccent;
            batch.Draw(pixel, new Rectangle(panelX, panelY, panelWidth, panelHeight), WithAlpha(panelColor, 0.82f * alpha));
            batch.Draw(pixel, new Rectangle(panelX, panelY, accentWidth, panelHeight), WithAlpha(accent, alpha));

            int textX = panelX + accentWidth + padding;
            int textY = panelY + padding;
            foreach (string line in titleLines)
            {
                DrawLeft(batch, pixel, line, textX, textY, scale, WithAlpha(titleColor, alpha));
                textY += lineHeight;
            }

            foreach (string line in messageLines)
            {
                DrawLeft(batch, pixel, line, textX, textY, scale, WithAlpha(bodyColor, alpha));
                textY += lineHeight;
            }

            y += panelHeight + gap;
        }

        if (overflowLabel.Length > 0)
        {
            string more = overflowLabel;
            int textWidth = Math.Min(maxPanelWidth, more.Length * 6 * scale - scale);
            int panelWidth = textWidth + (2 * padding);
            int panelHeight = (2 * padding) + lineHeight - (2 * scale);
            if (y + panelHeight <= height - marginY)
            {
                batch.Draw(pixel, new Rectangle(marginX, y, panelWidth, panelHeight), WithAlpha(panelColor, 0.82f));
                DrawLeft(batch, pixel, more, marginX + padding, y + padding, scale, WithAlpha(bodyColor, 0.95f));
            }
        }
    }

    /// <summary>Get whether any toast is currently alive (safe from any thread).</summary>
    internal static bool HasActiveToasts()
    {
        try
        {
            lock (Sync)
            {
                long now = Now();
                PruneExpiredLocked(now);
                return Entries.Count > 0;
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Number of distinct active toasts (tests).</summary>
    internal static int ActiveCount
    {
        get
        {
            lock (Sync)
            {
                long now = Now();
                PruneExpiredLocked(now);
                return Entries.Count;
            }
        }
    }

    /// <summary>Snapshot of active toasts ordered newest first (tests).</summary>
    internal static (string Title, string Message, bool IsError, int Count, float Alpha, int HiddenActive)[] SnapshotForTests()
    {
        lock (Sync)
        {
            long now = Now();
            PruneExpiredLocked(now);
            Entry[] ordered = ActiveOrderedLocked(now);
            int hidden = Math.Max(0, ordered.Length - MaxVisibleEntries);
            var result = new (string, string, bool, int, float, int)[ordered.Length];
            for (int i = 0; i < ordered.Length; i++)
            {
                Entry e = ordered[i];
                result[i] = (e.Title, e.Message, e.IsError, e.Count, ComputeAlpha(e, now), hidden);
            }

            return result;
        }
    }

    /// <summary>Reset the queue and clock override (tests).</summary>
    internal static void ResetForTests()
    {
        lock (Sync)
        {
            Entries.Clear();
            ClockOverride = null;
            LastClockMs = 0;
            NextSequence = 0;
            DrawGuard.Clear();
        }
    }

    /// <summary>Override the clock for deterministic expiration tests.</summary>
    internal static void SetClockForTests(Func<long>? clock)
    {
        lock (Sync)
        {
            ClockOverride = clock;
        }
    }

    private static Entry[] ActiveOrderedLocked(long now)
    {
        var active = new List<Entry>();
        foreach (Entry entry in Entries)
        {
            if (now - entry.LastMs < entry.DurationMs)
            {
                active.Add(entry);
            }
        }

        active.Sort(static (a, b) =>
        {
            int byTime = b.LastMs.CompareTo(a.LastMs);
            return byTime != 0 ? byTime : b.Sequence.CompareTo(a.Sequence);
        });
        return active.ToArray();
    }

    private static void PruneExpiredLocked(long now)
    {
        for (int i = Entries.Count - 1; i >= 0; i--)
        {
            if (now - Entries[i].LastMs >= Entries[i].DurationMs)
            {
                Entries.RemoveAt(i);
            }
        }
    }

    private static float ComputeAlpha(Entry entry, long now)
    {
        long elapsed = now - entry.LastMs;
        if (elapsed < 0)
        {
            elapsed = 0;
        }

        if (elapsed >= entry.DurationMs)
        {
            return 0f;
        }

        int fade = Math.Min(DefaultFadeMs, entry.DurationMs / 2);
        long holdUntil = entry.DurationMs - fade;
        if (elapsed <= holdUntil)
        {
            return 1f;
        }

        float fadeProgress = (float)(elapsed - holdUntil) / fade;
        return Math.Clamp(1f - fadeProgress, 0f, 1f);
    }

    private static List<string> Wrap(string text, int maxChars, int maxLines)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return lines;
        }

        maxChars = Math.Max(4, maxChars);
        string remaining = text.Trim();
        while (remaining.Length > 0 && lines.Count < maxLines)
        {
            if (remaining.Length <= maxChars)
            {
                lines.Add(remaining);
                remaining = "";
                break;
            }

            int cut = remaining.LastIndexOf(' ', maxChars - 1);
            if (cut < maxChars / 2)
            {
                cut = maxChars;
            }

            if (lines.Count == maxLines - 1)
            {
                // Last allowed line: keep an ellipsis if there is more text.
                if (remaining.Length > maxChars)
                {
                    lines.Add(remaining.Substring(0, Math.Max(1, maxChars - 3)).TrimEnd() + "...");
                }
                else
                {
                    lines.Add(remaining);
                }

                remaining = "";
                break;
            }

            lines.Add(remaining.Substring(0, cut).TrimEnd());
            remaining = remaining.Substring(cut).TrimStart();
        }

        return lines;
    }

    private static void DrawLeft(SpriteBatch batch, Texture2D pixel, string text, int x, int y, int scale, Color color)
    {
        int advance = 6 * scale;
        foreach (char c in text)
        {
            string glyph = OverlayFont.Glyph(c);
            int rowOffset = 0;
            for (int row = 0; row < 7; row++, rowOffset += 5)
            {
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

    /// <summary>Apply fade alpha for MonoGame's default premultiplied <c>BlendState.AlphaBlend</c> (scales RGB and A together).</summary>
    private static Color WithAlpha(Color color, float alpha)
    {
        float a = Math.Clamp(alpha, 0f, 1f) * (color.A / 255f);
        byte r = (byte)Math.Clamp((int)Math.Round(color.R * a), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round(color.G * a), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round(color.B * a), 0, 255);
        byte aa = (byte)Math.Clamp((int)Math.Round(255f * a), 0, 255);
        return new Color(r, g, b, aa);
    }

    private static bool EnsureResources(GraphicsDevice device)
    {
        Texture2D? newPixel = null;
        SpriteBatch? newBatch = null;
        try
        {
            newPixel = new Texture2D(device, 1, 1);
            newPixel.SetData(new[] { Color.White });
            newBatch = new SpriteBatch(device);
            DisposeResources();
            _device = device;
            _pixel = newPixel;
            _batch = newBatch;
            return true;
        }
        catch
        {
            try { newBatch?.Dispose(); } catch { /* ignore */ }
            try { newPixel?.Dispose(); } catch { /* ignore */ }
            DisposeResources();
            return false;
        }
    }

    private static void DisposeResources()
    {
        try { _batch?.Dispose(); } catch { /* ignore */ }
        try { _pixel?.Dispose(); } catch { /* ignore */ }
        _batch = null;
        _pixel = null;
        _device = null;
    }

    private static long Now()
    {
        Func<long>? clock = ClockOverride;
        try
        {
            long value = clock is not null ? clock() : Environment.TickCount64;
            LastClockMs = value;
            return value;
        }
        catch
        {
            return LastClockMs;
        }
    }

    private static void Log(string message)
    {
        try
        {
            Console.Error.WriteLine("[toast] " + message);
        }
        catch
        {
            // ignore logging failures
        }
    }

    internal static string GlyphForTests(char c) => OverlayFont.Glyph(c);

    internal static Color WithAlphaForTests(Color color, float alpha) => WithAlpha(color, alpha);

    /// <summary>Titles in top-to-bottom draw order (tests).</summary>
    internal static string[] DrawOrderTitlesForTests()
    {
        lock (Sync)
        {
            long now = Now();
            PruneExpiredLocked(now);
            Entry[] visible = ActiveOrderedLocked(now);
            int take = Math.Min(MaxVisibleEntries, visible.Length);
            var result = new string[take];
            for (int i = 0; i < take; i++)
                result[i] = visible[i].Title;
            return result;
        }
    }

    /// <summary>Overflow label that the next draw would render (tests).</summary>
    internal static string OverflowLabelForTests()
    {
        lock (Sync)
        {
            long now = Now();
            PruneExpiredLocked(now);
            Entry[] visible = ActiveOrderedLocked(now);
            return BuildOverflowLabel(visible, Math.Min(MaxVisibleEntries, visible.Length));
        }
    }

    /// <summary>Layout metrics used by DrawItems for the given viewport (tests).</summary>
    internal static (int Scale, int MarginX, int MarginY, int MaxPanelWidth, int MaxChars, int Padding, int LineHeight, int AccentWidth, int Gap) LayoutMetricsForTests(int width, int height)
    {
        ToastLayout layout = ComputeLayout(width, height);
        return (layout.Scale, layout.MarginX, layout.MarginY, layout.MaxPanelWidth, layout.MaxChars, layout.Padding, layout.LineHeight, layout.AccentWidth, layout.Gap);
    }
}

/// <summary>Tracks a transient toast draw failure per graphics device and allows retrying after a backoff instead of disabling the overlay forever.</summary>
internal sealed class ToastDrawFailureGuard
{
    private readonly long RetryIntervalMs;
    private object? FailedDevice;
    private long FailedAtMs;

    public ToastDrawFailureGuard(long retryIntervalMs)
    {
        this.RetryIntervalMs = Math.Max(0, retryIntervalMs);
    }

    /// <summary>Get whether drawing for <paramref name="device"/> should be skipped at <paramref name="nowMs"/>.</summary>
    public bool ShouldSkip(object device, long nowMs)
    {
        if (this.FailedDevice is null)
            return false;

        if (!ReferenceEquals(this.FailedDevice, device))
        {
            this.Clear();
            return false;
        }

        if (nowMs - this.FailedAtMs >= this.RetryIntervalMs)
        {
            this.Clear(); // retry allowed
            return false;
        }

        return true;
    }

    public void RecordFailure(object device, long nowMs)
    {
        this.FailedDevice = device;
        this.FailedAtMs = nowMs;
    }

    public void Clear()
    {
        this.FailedDevice = null;
        this.FailedAtMs = 0;
    }
}

/// <summary>Shared ASCII text cleanup for the loading screen and error toasts.</summary>
internal static class OverlayText
{
    private static readonly (char From, string To)[] Transliterations =
    [
        // Cyrillic (Russian/Ukrainian) lower-case; upper-case is handled by upper-casing before lookup in ToAsciiUpper.
        ('а', "a"), ('б', "b"), ('в', "v"), ('г', "g"), ('ґ', "g"), ('д', "d"), ('е', "e"), ('ё', "e"), ('є', "ye"),
        ('ж', "zh"), ('з', "z"), ('и', "i"), ('і', "i"), ('ї', "yi"), ('й', "y"), ('к', "k"), ('л', "l"), ('м', "m"),
        ('н', "n"), ('о', "o"), ('п', "p"), ('р', "r"), ('с', "s"), ('т', "t"), ('у', "u"), ('ф', "f"), ('х', "kh"),
        ('ц', "ts"), ('ч', "ch"), ('ш', "sh"), ('щ', "shch"), ('ъ', ""), ('ы', "y"), ('ь', ""), ('э', "e"), ('ю', "yu"), ('я', "ya"),
        // Typographic punctuation
        ('«', "\""), ('»', "\""), ('„', "\""), ('“', "\""), ('”', "\""), ('‘', "'"), ('’', "'"),
        ('–', "-"), ('—', "-"), ('−', "-"), ('…', "..."), ('•', "*"), ('№', "N"), ('×', "x"), ('→', "->"), ('←', "<-"),
    ];

    private static readonly Dictionary<char, string> TransliterationMap = BuildMap();

    private static Dictionary<char, string> BuildMap()
    {
        var map = new Dictionary<char, string>();
        foreach ((char from, string to) in Transliterations)
        {
            map[from] = to;
        }

        return map;
    }

    /// <summary>Convert arbitrary text to printable ASCII: common Cyrillic/punctuation transliteration, other non-ASCII replaced with '?'; newlines/tabs collapsed to spaces.</summary>
    public static string ToAscii(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var sb = new StringBuilder(text!.Length);
        bool lastWasSpace = false;
        for (int index = 0; index < text.Length; index++)
        {
            char c = text[index];
            if (c == '\r' || c == '\n' || c == '\t' || c == '\0')
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            if (c > 0x7F)
            {
                if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
                {
                    // A surrogate pair (emoji etc.) is one character: emit a single '?' placeholder.
                    sb.Append('?');
                    lastWasSpace = false;
                    index++;
                    continue;
                }

                char lower = char.ToLowerInvariant(c);
                if (TransliterationMap.TryGetValue(lower, out string? mapped))
                {
                    string replacement = char.IsUpper(c) && mapped.Length > 0 ? char.ToUpperInvariant(mapped[0]) + mapped.Substring(1) : mapped;
                    foreach (char m in replacement)
                    {
                        if (!lastWasSpace || m != ' ')
                        {
                            sb.Append(m);
                        }

                        lastWasSpace = m == ' ';
                    }
                }
                else
                {
                    sb.Append('?');
                    lastWasSpace = false;
                }

                continue;
            }

            if (c < 0x20 || c == 0x7F)
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            sb.Append(c);
            lastWasSpace = c == ' ';
        }

        return sb.ToString().Trim();
    }

    /// <summary>ASCII-folded upper-case text for the pixel font (non-ASCII chars outside the map become '?').</summary>
    public static string ToAsciiUpper(string? text)
    {
        return ToAscii(text).ToUpperInvariant();
    }

    /// <summary>Sanitize text for the pixel font: printable ASCII, trimmed, truncated with an ellipsis when longer than <paramref name="maxChars"/>.</summary>
    public static string Sanitize(string? text, int maxChars, bool uppercase)
    {
        if (maxChars <= 0)
        {
            return "";
        }

        string ascii = uppercase ? ToAsciiUpper(text) : ToAscii(text);
        if (ascii.Length == 0)
        {
            return "";
        }

        if (ascii.Length <= maxChars)
        {
            return ascii;
        }

        if (maxChars <= 3)
        {
            return ascii.Substring(0, maxChars);
        }

        return ascii.Substring(0, maxChars - 3).TrimEnd() + "...";
    }
}

/// <summary>Built-in 5x7 pixel font glyphs shared by the loading screen and toast overlay.</summary>
internal static class OverlayFont
{
    public static string Glyph(char c) => c switch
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
        '?' => ".###." + "#...#" + "....#" + "...#." + "..#.." + "....." + "..#..",
        '\'' => "..#.." + "..#.." + "..#.." + "....." + "....." + "....." + ".....",
        '"' => ".#.#." + ".#.#." + ".#.#." + "....." + "....." + "....." + ".....",
        '#' => ".#.#." + ".#.#." + "#####" + ".#.#." + "#####" + ".#.#." + ".#.#.",
        '=' => "....." + "....." + "#####" + "....." + "#####" + "....." + ".....",
        '&' => ".##.." + "#..#." + "#.#.." + ".#..." + "#.#.#" + "#..#." + ".##.#",
        '*' => "....." + "..#.." + "#.#.#" + ".###." + "#.#.#" + "..#.." + ".....",
        ';' => "....." + "..#.." + "..#.." + "....." + "....." + "..#.." + ".#...",
        '@' => ".###." + "#...#" + "#.###" + "#.#.#" + "#.###" + "#...." + ".###.",
        '<' => "....." + "...#." + "..#.." + ".#..." + "..#.." + "...#." + ".....",
        '>' => "....." + ".#..." + "..#.." + "...#." + "..#.." + ".#..." + ".....",
        '|' => "..#.." + "..#.." + "..#.." + "..#.." + "..#.." + "..#.." + "..#..",
        '$' => "..#.." + ".####" + "#.#.." + ".###." + "..#.#" + "####." + "..#..",
        '[' => "..###" + "..#.." + "..#.." + "..#.." + "..#.." + "..#.." + "..###",
        '\\' => "#...." + "#...." + ".#..." + "..#.." + "...#." + "....#" + "....#",
        ']' => "###.." + "..#.." + "..#.." + "..#.." + "..#.." + "..#.." + "###..",
        '^' => "..#.." + ".#.#." + "#...#" + "....." + "....." + "....." + ".....",
        '`' => ".#..." + "..#.." + "...#." + "....." + "....." + "....." + ".....",
        '{' => "...#." + "..#.." + "..#.." + ".#..." + "..#.." + "..#.." + "...#.",
        '}' => ".#..." + "..#.." + "..#.." + "...#." + "..#.." + "..#.." + ".#...",
        '~' => "....." + "....." + ".##.#" + "#..#." + "....." + "....." + ".....",
        ' ' => "...................................",
        _ => c >= 0x21 && c <= 0x7E ? ".###." + "#...#" + "....#" + "...#." + "..#.." + "....." + "..#.." : "...................................",
    };
}
