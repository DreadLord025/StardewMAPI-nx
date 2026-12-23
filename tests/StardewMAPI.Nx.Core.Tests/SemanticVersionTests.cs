using Xunit;

namespace StardewMAPI.Nx.Core.Tests;

public class SemanticVersionTests
{
    [Theory]
    [InlineData("0.0.0", 0, 0, 0)]
    [InlineData("1.2.3", 1, 2, 3)]
    [InlineData("10.20.30", 10, 20, 30)]
    public void Parse_StandardVersion(string text, int major, int minor, int patch)
    {
        var version = SemanticVersion.Parse(text);

        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(patch, version.Patch);
        Assert.Equal(0, version.Revision);
        Assert.Null(version.Prerelease);
        Assert.Null(version.BuildMetadata);
        Assert.Equal(text, version.ToString());
    }

    [Theory]
    [InlineData("7.3", 7, 3, 0)]
    [InlineData("4.1", 4, 1, 0)]
    [InlineData("1.2.3", 1, 2, 3)]
    public void Parse_SmapiTwoPartVersion_AcceptsMissingPatch(string text, int major, int minor, int patch)
    {
        // SMAPI's SemanticVersionReader accepts major.minor (patch optional); real manifests use e.g. "7.3" / "4.1".
        Assert.True(SemanticVersion.TryParse(text, out var version, out var warning));

        Assert.Null(warning);
        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(patch, version.Patch);
        Assert.Equal(0, version.Revision);
        Assert.Equal(SemanticVersion.Parse($"{major}.{minor}.{patch}"), version);
    }

    [Fact]
    public void Parse_PrereleaseAndBuildMetadata()
    {
        var version = SemanticVersion.Parse("1.2.3-beta.1+build.2026");

        Assert.Equal("1.2.3", $"{version.Major}.{version.Minor}.{version.Patch}");
        Assert.Equal("beta.1", version.Prerelease);
        Assert.Equal("build.2026", version.BuildMetadata);
        Assert.Equal("1.2.3-beta.1+build.2026", version.ToString());
    }

    [Fact]
    public void Compare_FollowsSemVerPrecedence()
    {
        var ordered = new[]
        {
            "1.0.0-alpha",
            "1.0.0-alpha.1",
            "1.0.0-alpha.beta",
            "1.0.0-beta",
            "1.0.0-beta.2",
            "1.0.0-beta.11",
            "1.0.0-rc.1",
            "1.0.0",
        }.Select(SemanticVersion.Parse).ToArray();

        for (var i = 0; i < ordered.Length; i++)
        {
            for (var j = 0; j < ordered.Length; j++)
            {
                var expected = i.CompareTo(j);
                var actual = ordered[i].CompareTo(ordered[j]);
                Assert.Equal(Math.Sign(expected), Math.Sign(actual));

                if (i < j)
                {
                    Assert.True(ordered[i] < ordered[j]);
                    Assert.True(ordered[i] <= ordered[j]);
                    Assert.True(ordered[j] > ordered[i]);
                    Assert.True(ordered[j] >= ordered[i]);
                    Assert.False(ordered[i] == ordered[j]);
                }
                else if (i == j)
                {
                    Assert.True(ordered[i] == ordered[j]);
                    Assert.Equal(ordered[i].GetHashCode(), ordered[j].GetHashCode());
                }
            }
        }
    }

    [Fact]
    public void BuildMetadata_IsIgnoredForOrderingAndEquality()
    {
        var withBuild = SemanticVersion.Parse("1.0.0+build.1");
        var otherBuild = SemanticVersion.Parse("1.0.0+build.2");
        var plain = SemanticVersion.Parse("1.0.0");

        Assert.Equal(0, withBuild.CompareTo(otherBuild));
        Assert.Equal(0, withBuild.CompareTo(plain));
        Assert.True(withBuild == otherBuild);
        Assert.True(withBuild == plain);
        Assert.Equal(withBuild.GetHashCode(), otherBuild.GetHashCode());
        Assert.Equal("1.0.0+build.1", withBuild.ToString());
    }

    [Fact]
    public void NumericPrereleaseIdentifiers_CompareNumerically()
    {
        var beta2 = SemanticVersion.Parse("1.0.0-beta.2");
        var beta11 = SemanticVersion.Parse("1.0.0-beta.11");

        Assert.True(beta2 < beta11);
        Assert.True(SemanticVersion.Parse("1.0.0-1") < SemanticVersion.Parse("1.0.0-alpha"));
    }

    [Fact]
    public void FourPartVersion_IsToleratedWithWarning()
    {
        Assert.True(SemanticVersion.TryParse("1.2.3.4", out var version, out var warning));

        Assert.Equal(4, version.Revision);
        Assert.NotNull(warning);
        Assert.Contains("4 numeric parts", warning);
        Assert.Equal("1.2.3.4", version.ToString());
        Assert.True(version > SemanticVersion.Parse("1.2.3"));
        Assert.True(version < SemanticVersion.Parse("1.2.4"));
    }

    [Fact]
    public void FourPartVersionWithZeroRevision_EqualsThreePartVersion()
    {
        Assert.True(SemanticVersion.TryParse("1.2.3.0", out var fourPart, out var warning));

        Assert.NotNull(warning);
        Assert.Equal(SemanticVersion.Parse("1.2.3"), fourPart);
        Assert.Equal("1.2.3", fourPart.ToString());
    }

    [Fact]
    public void LeadingV_IsToleratedWithWarning()
    {
        Assert.True(SemanticVersion.TryParse("v1.4.0", out var version, out var warning));

        Assert.Equal(SemanticVersion.Parse("1.4.0"), version);
        Assert.NotNull(warning);
        Assert.Contains("leading 'v'", warning);
    }

    [Theory]
    [InlineData("4.1", 4, 1)]
    [InlineData("7.3", 7, 3)]
    [InlineData("1.19", 1, 19)]
    public void TwoPartVersion_IsParsedWithZeroPatchForSmapiCompatibility(string text, int major, int minor)
    {
        Assert.True(SemanticVersion.TryParse(text, out var version, out var warning));

        Assert.Null(warning);
        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(0, version.Patch);
        Assert.Equal(SemanticVersion.Parse($"{text}.0"), version);
        Assert.Equal($"{text}.0", version.ToString());
    }

    [Fact]
    public void TwoPartVersion_WithPrerelease_IsAccepted()
    {
        var version = SemanticVersion.Parse("1.2-beta");

        Assert.Equal(1, version.Major);
        Assert.Equal(2, version.Minor);
        Assert.Equal(0, version.Patch);
        Assert.Equal("beta", version.Prerelease);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.2.x")]
    [InlineData("-1.2.3")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3+")]
    [InlineData("1.2.3-01")]
    [InlineData("01.2.3")]
    [InlineData("1.2.3-alpha..1")]
    [InlineData("1.2.3+build..x")]
    [InlineData("1.2.3_beta")]
    public void TryParse_InvalidVersions_ReturnFalse(string? text)
    {
        Assert.False(SemanticVersion.TryParse(text, out _, out var warning));
        Assert.Null(warning);
    }

    [Fact]
    public void Parse_InvalidVersion_ThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => SemanticVersion.Parse("not-a-version"));
    }

    [Fact]
    public void SemanticVersionComparer_ComparesParsedStrings()
    {
        var comparer = SemanticVersionComparer.Instance;

        Assert.True(comparer.Compare("1.0.0-beta", "1.0.0") < 0);
        Assert.Equal(0, comparer.Compare("1.0.0+build1", "1.0.0+build2"));
        Assert.True(comparer.Compare("invalid", "1.0.0") < 0);
        Assert.True(comparer.Compare("1.0.0", "invalid") > 0);
        Assert.True(comparer.Compare("b", "a") > 0);
    }
}
