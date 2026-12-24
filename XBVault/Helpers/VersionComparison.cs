#nullable enable
using System;

namespace XBVault.Helpers;

/// <summary>
/// Compares app versions that come from different schemes: the catalog uses
/// semver-ish strings ("2.9.2") while Xbox manifests use four-part versions
/// ("2.9.0.2"). Missing components count as zero, so "1.2" equals "1.2.0.0"
/// instead of comparing against a -1 revision. Values that still cannot be
/// parsed (dates, "latest") stay unknown: callers must not claim an update.
/// </summary>
public static class VersionComparison
{
    public static bool TryParse(string? value, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(value)) return false;

        var text = value.Trim();
        // System.Version needs at least major.minor.
        if (!text.Contains('.')) text += ".0";
        if (!Version.TryParse(text, out var parsed)) return false;

        version = new Version(
            parsed.Major,
            parsed.Minor,
            parsed.Build < 0 ? 0 : parsed.Build,
            parsed.Revision < 0 ? 0 : parsed.Revision);
        return true;
    }

    /// <summary>True when <paramref name="candidate"/> is a strictly higher version. A parseable version beats an unparseable one.</summary>
    public static bool IsNewer(string? candidate, string? baseline)
    {
        var candidateOk = TryParse(candidate, out var c);
        var baselineOk = TryParse(baseline, out var b);
        if (!candidateOk) return false;
        if (!baselineOk) return true;
        return c > b;
    }

    public static bool IsAtLeast(string? value, string? baseline)
        => TryParse(value, out var v) && TryParse(baseline, out var b) && v >= b;
}
