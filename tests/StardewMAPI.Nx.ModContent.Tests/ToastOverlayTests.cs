using System.Text;
using StardewMAPI.Nx.ModContent;
using Xunit;

namespace StardewMAPI.Nx.ModContent.Tests;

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
}
