#nullable enable
using System.Collections.Generic;
using XBVault.Models;

namespace XBVault.Helpers;

public readonly record struct CatalogBadgeSummary(int Matched, int Outdated);

/// <summary>
/// Applies resolved installed-package state onto catalog items for UI badges.
/// </summary>
public static class CatalogBadgeUpdater
{
    public static CatalogBadgeSummary Apply(
        IEnumerable<CatalogItem> catalogItems,
        IReadOnlyDictionary<string, (InstalledPackage Package, bool IsOutdated)> resolved)
    {
        var matched = 0;
        var outdated = 0;

        foreach (var item in catalogItems)
        {
            if (resolved.TryGetValue(item.Id, out var best))
            {
                item.IsInstalledOnXbox = true;
                item.IsOutdatedOnXbox = best.IsOutdated;
                item.MatchedInstalledPackage = best.Package;
                matched++;
                if (best.IsOutdated) outdated++;
            }
            else
            {
                item.IsInstalledOnXbox = false;
                item.IsOutdatedOnXbox = false;
                item.MatchedInstalledPackage = null;
            }
        }

        return new(matched, outdated);
    }
}
