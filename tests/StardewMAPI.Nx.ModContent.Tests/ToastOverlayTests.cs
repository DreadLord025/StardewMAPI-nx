using System.Text;
using Microsoft.Xna.Framework;
using StardewMAPI.Nx.ModContent;
using Xunit;

namespace StardewMAPI.Nx.ModContent.Tests;

[Collection("ModContent.OverlayStaticState")]
public sealed class ToastOverlayTests : IDisposable
{
    public ToastOverlayTests()
    {
        ToastOverlay.ResetForTests();
    }

    public void Dispose()
    {
        ToastOverlay.ResetForTests();
    }

    [Fact]
    public void Notify_IsVisibleThenFadesAndExpiresAfterTenSeconds()
    {
        long now = 10_000;
        ToastOverlay.SetClockForTests(() => now);
        ToastOverlay.Notify("Mod load failed", "1 mod failed to load - see log");

        var snapshot = Assert.Single(ToastOverlay.SnapshotForTests());
        Assert.Equal("Mod load failed", snapshot.Title);
        Assert.Equal("1 mod failed to load - see log", snapshot.Message);
        Assert.True(snapshot.IsError);
        Assert.Equal(1f, snapshot.Alpha);

        now += 7_999;
        snapshot = Assert.Single(ToastOverlay.SnapshotForTests());
        Assert.Equal(1f, snapshot.Alpha, 3);

        now += 1_001; // 9.0 s elapsed: halfway through the 2 s fade-out
        snapshot = Assert.Single(ToastOverlay.SnapshotForTests());
        Assert.InRange(snapshot.Alpha, 0.45f, 0.55f);

        now += 1_000; // 10.0 s elapsed: gone
        Assert.Empty(ToastOverlay.SnapshotForTests());
        Assert.Equal(0, ToastOverlay.ActiveCount);
    }

    [Fact]
    public void Notify_DedupesIdenticalTextAndCountsRepeats()
    {
        long now = 5_000;
        ToastOverlay.SetClockForTests(() => now);
        ToastOverlay.Notify("Save failed", "Progress was NOT saved", isError: true);
        now += 3_000;
        ToastOverlay.Notify("Save failed", "Progress was NOT saved", isError: true);
        now += 7_999; // 9.99 s after the repeat: still fully visible although 11 s passed since the first toast

        var snapshot = Assert.Single(ToastOverlay.SnapshotForTests());
        Assert.Equal(2, snapshot.Count);
        Assert.Equal(1f, snapshot.Alpha);
    }

    [Fact]
    public void Notify_KeepsNewestThreeVisibleAndCountsTheRest()
    {
        long now = 1_000;
        ToastOverlay.SetClockForTests(() => now);
        for (int i = 1; i <= 5; i++)
        {
            ToastOverlay.Notify("Mod " + i, "failed");
            now += 1;
        }

        var snapshot = ToastOverlay.SnapshotForTests();
        Assert.Equal(5, snapshot.Length);
        Assert.All(snapshot, item => Assert.Equal(2, item.HiddenActive));
        Assert.Equal("Mod 5", snapshot[0].Title);
        Assert.Equal("Mod 4", snapshot[1].Title);
    }

    [Fact]
    public void Notify_IsSafeFromConcurrentThreadsAndNeverThrows()
    {
        ToastOverlay.SetClockForTests(() => 1_000);
        Parallel.For(0, 8, _ =>
        {
            for (int i = 0; i < 100; i++)
            {
                ToastOverlay.Notify("Concurrent", "same error");
                ToastOverlay.Notify(null, null);
            }
        });

        var snapshot = ToastOverlay.SnapshotForTests();
        var concurrent = snapshot.Single(item => item.Title == "Concurrent");
        Assert.Equal(800, concurrent.Count);
        var fallback = snapshot.Single(item => item.Title == "Error");
        Assert.Equal(800, fallback.Count);
    }

    [Fact]
    public void DismissAll_ClearsQueue()
    {
        ToastOverlay.SetClockForTests(() => 1_000);
        ToastOverlay.Notify("A", "B");
        ToastOverlay.DismissAll();
        Assert.Equal(0, ToastOverlay.ActiveCount);
        Assert.Empty(ToastOverlay.SnapshotForTests());
    }

    [Theory]
    [InlineData("Ошибка мода: тест", "Oshibka moda: test")]
    [InlineData("Привет, мир!", "Privet, mir!")]
    [InlineData("测试 😀", "?? ?")]
    [InlineData("line1\r\nline2\t#3", "line1 line2 #3")]
    public void ToAscii_TransliteratesOrReplacesNonAscii(string input, string expected)
    {
        Assert.Equal(expected, OverlayText.ToAscii(input));
        Assert.All(OverlayText.ToAscii(input), c => Assert.InRange((int)c, 0x20, 0x7E));
    }

    [Fact]
    public void Sanitize_TruncatesWithEllipsisAndKeepsLongMessagesReadable()
    {
        string text = new('a', 500);
        string sanitized = OverlayText.Sanitize(text, 56, uppercase: false);
        Assert.True(sanitized.Length <= 56);
        Assert.EndsWith("...", sanitized);

        ToastOverlay.Notify("Ошибка", text);
        var snapshot = Assert.Single(ToastOverlay.SnapshotForTests());
        Assert.Equal("Oshibka", snapshot.Title);
        Assert.True(snapshot.Message.Length <= 180);
        Assert.EndsWith("...", snapshot.Message);
        Assert.All(snapshot.Message, c => Assert.InRange((int)c, 0x20, 0x7E));
    }

    [Fact]
    public void Glyphs_AllHaveValidSizeAndPunctuationIsReadable()
    {
        foreach (char c in "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,:-+%!/()_?'\"#=&*;@<>| ")
        {
            Assert.Equal(35, ToastOverlay.GlyphForTests(c).Length);
        }

        Assert.Contains('#', ToastOverlay.GlyphForTests('?'));
        Assert.Contains('#', ToastOverlay.GlyphForTests('&'));
        Assert.Contains('#', ToastOverlay.GlyphForTests('#'));
        Assert.Contains('#', ToastOverlay.GlyphForTests('='));
    }

    [Fact]
    public void Glyphs_EveryPrintableAsciiCharacterRenders()
    {
        for (char c = (char)0x20; c <= 0x7E; c++)
        {
            string glyph = ToastOverlay.GlyphForTests(c);
            Assert.Equal(35, glyph.Length);
            if (c == ' ')
                Assert.DoesNotContain('#', glyph);
            else
                Assert.Contains('#', glyph);
        }
    }

    [Fact]
    public void WithAlpha_PremultipliesRgbForDefaultAlphaBlend()
    {
        Color color = new(200, 100, 50, 255);
        Color half = ToastOverlay.WithAlphaForTests(color, 0.5f);
        Assert.InRange(half.R, (byte)99, (byte)101);
        Assert.InRange(half.G, (byte)49, (byte)51);
        Assert.InRange(half.B, (byte)24, (byte)26);
        Assert.InRange(half.A, (byte)126, (byte)129);

        Color faint = ToastOverlay.WithAlphaForTests(color, 0f);
        Assert.Equal((byte)0, faint.A);
        Assert.Equal(0, faint.R + faint.G + faint.B);

        Color opaque = ToastOverlay.WithAlphaForTests(color, 1f);
        Assert.Equal((byte)200, opaque.R);
        Assert.Equal((byte)100, opaque.G);
        Assert.Equal((byte)50, opaque.B);
        Assert.Equal((byte)255, opaque.A);
    }

    [Fact]
    public void DrawOrder_NewestToastIsDrawnFirstAtTheTop()
    {
        long now = 1_000;
        ToastOverlay.SetClockForTests(() => now);
        ToastOverlay.Notify("Oldest", "1");
        now += 10;
        ToastOverlay.Notify("Middle", "2");
        now += 10;
        ToastOverlay.Notify("Newest", "3");

        Assert.Equal(["Newest", "Middle", "Oldest"], ToastOverlay.DrawOrderTitlesForTests());
    }

    [Theory]
    [InlineData(640, 360)]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    public void Layout_WrappedTextAlwaysFitsInsideThePanel(int width, int height)
    {
        var layout = ToastOverlay.LayoutMetricsForTests(width, height);
        int maxTextWidth = (layout.MaxChars * 6 * layout.Scale) - layout.Scale;
        Assert.True(layout.MaxChars >= 8);
        Assert.True(maxTextWidth + (2 * layout.Padding) + layout.AccentWidth <= layout.MaxPanelWidth,
            $"{width}x{height}: text {maxTextWidth} + padding {2 * layout.Padding} + accent {layout.AccentWidth} > panel {layout.MaxPanelWidth}");
    }

    [Fact]
    public void OverflowLabel_ReflectsHiddenWarningSeverity()
    {
        long now = 1_000;
        ToastOverlay.SetClockForTests(() => now);
        for (int i = 1; i <= 4; i++)
        {
            ToastOverlay.Notify("Warning " + i, "w", isError: false);
            now += 1;
        }

        Assert.Equal("+1 MORE WARNING(S) - SEE LOG", ToastOverlay.OverflowLabelForTests());

        // Hidden entries include an error (older than the 3 visible warnings): label must say ERROR.
        ToastOverlay.DismissAll();
        now += 1;
        ToastOverlay.Notify("Error 1", "e", isError: true);
        for (int i = 1; i <= 4; i++)
        {
            now += 1;
            ToastOverlay.Notify("Warning " + i, "w", isError: false);
        }

        Assert.Equal("+2 MORE ERROR(S) - SEE LOG", ToastOverlay.OverflowLabelForTests());
    }

    [Fact]
    public void Eviction_DropsLeastRecentlyUpdatedEntryAndKeepsRefreshedOne()
    {
        long now = 1_000;
        ToastOverlay.SetClockForTests(() => now);
        for (int i = 1; i <= 32; i++)
        {
            ToastOverlay.Notify("T" + i, "m");
            now += 10;
        }

        // Refresh T1 (dedupe) so it becomes the most recently updated entry; T2 is now the oldest update.
        now += 10;
        ToastOverlay.Notify("T1", "m");
        now += 10;
        ToastOverlay.Notify("T33", "m");

        var snapshot = ToastOverlay.SnapshotForTests();
        var refreshed = snapshot.Single(item => item.Title == "T1");
        Assert.Equal(2, refreshed.Count);
        Assert.Contains(snapshot, item => item.Title == "T33");
        Assert.DoesNotContain(snapshot, item => item.Title == "T2");
    }

    [Fact]
    public void DrawFailureGuard_RetriesSameDeviceAfterIntervalAndResetsOnNewDevice()
    {
        var guard = new ToastDrawFailureGuard(5_000);
        var deviceA = new object();
        var deviceB = new object();

        guard.RecordFailure(deviceA, 1_000);
        Assert.True(guard.ShouldSkip(deviceA, 1_000));
        Assert.True(guard.ShouldSkip(deviceA, 5_999));
        Assert.False(guard.ShouldSkip(deviceA, 6_000)); // retry after 5 s

        guard.RecordFailure(deviceA, 6_000);
        Assert.False(guard.ShouldSkip(deviceB, 6_001)); // a new device resets the failure state
        Assert.False(guard.ShouldSkip(deviceA, 6_002)); // and the old failure was cleared
    }
}
