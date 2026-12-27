using Xunit;

namespace StardewMAPI.Nx.ModContent.Tests;

public sealed class TilesheetLookupTests
{
    private const string EnvVar = "STARDEWMAPI_SMAPI_LAZY_TILESHEETS";

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("FALSE", false)]
    [InlineData("off", false)]
    [InlineData("Off", false)]
    public void LazyExistsEnabled_ReadsEnvironmentKillSwitch(string? value, bool expected)
    {
        string? previous = Environment.GetEnvironmentVariable(EnvVar);
        try
        {
            Environment.SetEnvironmentVariable(EnvVar, value);
            Assert.Equal(expected, TilesheetLookup.LazyExistsEnabled());
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvVar, previous);
        }
    }
}
