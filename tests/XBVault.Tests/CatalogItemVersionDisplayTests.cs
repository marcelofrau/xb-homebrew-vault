using XBVault.Models;

namespace XBVault.Tests;

public class CatalogItemVersionDisplayTests
{
    [Theory]
    [InlineData("1.2.3", "v1.2.3")]
    [InlineData("1.2", "v1.2")]
    [InlineData("1", "v1")]
    [InlineData("latest", "version unknown")]
    [InlineData("08-19-2026", "version unknown")]
    [InlineData("", "version unknown")]
    public void VersionDisplay_ShowsUnknownOnlyWhenUnparseable(string version, string expected)
    {
        var item = new CatalogItem { Version = version };

        Assert.Equal(expected, item.VersionDisplay);
    }
}
