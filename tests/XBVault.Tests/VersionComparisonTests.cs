using XBVault.Helpers;

namespace XBVault.Tests;

public class VersionComparisonTests
{
    [Theory]
    [InlineData("2", 2, 0, 0, 0)]
    [InlineData("1.2", 1, 2, 0, 0)]
    [InlineData("2.9.2", 2, 9, 2, 0)]
    [InlineData("2.9.0.2", 2, 9, 0, 2)]
    [InlineData("  3.4.5  ", 3, 4, 5, 0)]
    public void TryParse_ValidVersions_NormalizesMissingComponentsToZero(
        string input, int major, int minor, int build, int revision)
    {
        Assert.True(VersionComparison.TryParse(input, out var parsed));
        Assert.Equal(new Version(major, minor, build, revision), parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("latest")]
    [InlineData("2026-12-25")]
    [InlineData("v1.2.3")]
    [InlineData("1.2.3-beta")]
    public void TryParse_InvalidOrEmpty_ReturnsFalse(string? input)
    {
        Assert.False(VersionComparison.TryParse(input, out _));
    }

    [Theory]
    [InlineData("2.9.2", "2.9.0.2", true)]
    [InlineData("2.9.2", "2.9.2.0", false)]
    [InlineData("1.2", "1.2.0.0", false)]
    [InlineData("1.2.0.1", "1.2", true)]
    [InlineData("1.0.0", "2.0.0", false)]
    [InlineData("2.0", "latest", true)]       // parseable beats unparseable
    [InlineData("latest", "2.0", false)]      // unparseable never claims update
    [InlineData("latest", "nightly", false)]  // both unparseable -> false
    [InlineData(null, "1.0", false)]
    [InlineData("1.0", null, true)]
    public void IsNewer_HandlesMixedFormatsAndUnparseableStrings(
        string? candidate, string? baseline, bool expected)
    {
        Assert.Equal(expected, VersionComparison.IsNewer(candidate, baseline));
    }

    [Theory]
    [InlineData("1.2", "1.2.0.0", true)]
    [InlineData("2.0", "1.9.9", true)]
    [InlineData("1.9", "2.0", false)]
    [InlineData("latest", "1.0", false)]
    [InlineData("1.0", "latest", false)]
    public void IsAtLeast_ChecksInclusiveLowerBound(
        string? value, string? baseline, bool expected)
    {
        Assert.Equal(expected, VersionComparison.IsAtLeast(value, baseline));
    }
}
