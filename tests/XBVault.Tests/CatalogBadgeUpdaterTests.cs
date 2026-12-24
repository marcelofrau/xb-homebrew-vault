using XBVault.Helpers;
using XBVault.Models;

namespace XBVault.Tests;

public class CatalogBadgeUpdaterTests
{
    [Fact]
    public void Apply_SetsInstalledOutdatedAndClearsUnmatchedItems()
    {
        var installedItem = new CatalogItem { Id = "retroarch", Name = "RetroArch" };
        var outdatedItem = new CatalogItem { Id = "dolphin", Name = "Dolphin" };
        var removedItem = new CatalogItem
        {
            Id = "scummvm",
            Name = "ScummVM",
            IsInstalledOnXbox = true,
            IsOutdatedOnXbox = true,
            MatchedInstalledPackage = new InstalledPackage { Name = "ScummVM" }
        };

        var retroPkg = new InstalledPackage { Name = "RetroArch", Version = "1.22.0.0" };
        var dolphinPkg = new InstalledPackage { Name = "Dolphin", Version = "1.1.0.0" };
        var resolved = new Dictionary<string, (InstalledPackage Package, bool IsOutdated)>
        {
            ["retroarch"] = (retroPkg, false),
            ["dolphin"] = (dolphinPkg, true)
        };

        var summary = CatalogBadgeUpdater.Apply([installedItem, outdatedItem, removedItem], resolved);

        Assert.Equal(2, summary.Matched);
        Assert.Equal(1, summary.Outdated);

        Assert.True(installedItem.IsInstalledOnXbox);
        Assert.False(installedItem.IsOutdatedOnXbox);
        Assert.Same(retroPkg, installedItem.MatchedInstalledPackage);

        Assert.True(outdatedItem.IsInstalledOnXbox);
        Assert.True(outdatedItem.IsOutdatedOnXbox);
        Assert.Same(dolphinPkg, outdatedItem.MatchedInstalledPackage);

        Assert.False(removedItem.IsInstalledOnXbox);
        Assert.False(removedItem.IsOutdatedOnXbox);
        Assert.Null(removedItem.MatchedInstalledPackage);
    }
}
