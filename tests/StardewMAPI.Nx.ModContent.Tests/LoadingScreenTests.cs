using StardewMAPI.Nx.ModContent;
using Xunit;

namespace StardewMAPI.Nx.ModContent.Tests;

public sealed class LoadingScreenTests : IDisposable
{
    public LoadingScreenTests()
    {
        LoadingScreen.ResetForTests();
    }

    public void Dispose()
    {
        LoadingScreen.ResetForTests();
        ToastOverlay.ResetForTests();
    }

    [Fact]
    public void FirstTimeBasedTick_StartsNearZero_NotAt98Percent()
    {
        long now = 100_000;
        LoadingScreen.SetClockForTests(() => now);
        LoadingScreen.StartSessionForTests("LOADING STARDEW VALLEY");

        now += 1_000;
        LoadingScreen.Tick("LOADING MODS");
        Assert.InRange(LoadingScreen.BarForTests, 0.0, 0.05);
        Assert.True(LoadingScreen.BarForTests < 0.5, $"bar jumped to {LoadingScreen.BarForTests}");
    }

    [Fact]
    public void SecondSession_DoesNotInheritPreviousSessionPhaseStart()
    {
        long now = 500_000;
        LoadingScreen.SetClockForTests(() => now);
        LoadingScreen.StartSessionForTests("LOADING STARDEW VALLEY");
        now += 1_000;
        LoadingScreen.Tick("LOADING MODS");
        LoadingScreen.Hide();

        // Simulate a later session (e.g. farm creation after returning to the title screen).
        now += 500_000;
        LoadingScreen.StartSessionForTests("LOADING FARM");
        now += 1_000;
        LoadingScreen.Tick("LOADING FARM");
        Assert.InRange(LoadingScreen.BarForTests, 0.0, 0.05);
    }

    [Fact]
    public void Stage_ResetsExplicitCounters()
    {
        LoadingScreen.SetClockForTests(() => 1_000);
        LoadingScreen.StartSessionForTests("LOADING STARDEW VALLEY");
        LoadingScreen.Progress("MODS", 3, 10, 0.1, 0.3);
        Assert.Equal(10, LoadingScreen.ExplicitTotalForTests);
        Assert.Equal(3, LoadingScreen.ExplicitDoneForTests);

        LoadingScreen.Stage("LOADING STARDEW VALLEY", "LOADING CONTENT");
        Assert.Equal(0, LoadingScreen.ExplicitTotalForTests);
        Assert.Equal(0, LoadingScreen.ExplicitDoneForTests);
    }

    [Fact]
    public void Tick_TransliteratesNonAsciiLabelsInsteadOfBlankingThem()
    {
        LoadingScreen.SetClockForTests(() => 1_000);
        LoadingScreen.StartSessionForTests("LOADING STARDEW VALLEY");
        LoadingScreen.Tick("Ошибка: загрузка модов — тест");
        string label = LoadingScreen.LabelForTests;
        Assert.StartsWith("OSHIBKA: ZAGRUZKA MODOV - TEST", label);
        Assert.All(label, c => Assert.InRange((int)c, 0x20, 0x7E));

        LoadingScreen.Tick(new string('x', 200));
        Assert.EndsWith("...", LoadingScreen.LabelForTests);
        Assert.True(LoadingScreen.LabelForTests.Length <= 72);
    }
}
