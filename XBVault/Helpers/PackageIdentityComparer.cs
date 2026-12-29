#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.Helpers;

public enum InstallCompatibilityOutcome
{
    /// <summary>No matching or colliding package is installed.</summary>
    FreshInstall,

    /// <summary>Same identity and same catalog app (safe in-place update).</summary>
    InPlaceUpdate,

    /// <summary>Same catalog app is installed under a different identity (requires migration).</summary>
    IdentityMigration,

    /// <summary>Same package identity is already owned by a different app or Store/System package (must block).</summary>
    IdentityCollision,

    /// <summary>Manifest identity was unavailable; a heuristic match was detected (warn only, no uninstall).</summary>
    HeuristicOverlap
}

public sealed record InstallCompatibilityCheck(
    InstallCompatibilityOutcome Outcome,
    InstalledPackage? InstalledPackage = null,
    CatalogItem? ConflictingCatalogItem = null,
    string? Reason = null);

/// <summary>
/// Compares MSIX manifest identities against installed Xbox packages, detects
/// identity migrations, and guards against same-PFN collisions between distinct
/// apps without reimplementing the Windows PublisherId hash.
/// </summary>
public static class PackageIdentityComparer
{
    /// <summary>
    /// True when <paramref name="manifest"/> and <paramref name="installed"/>
    /// represent the same Windows package identity (<c>Name</c> + <c>Publisher</c>).
    /// When either side omits <c>Publisher</c>, falls back to <c>Name</c> equality.
    /// </summary>
    public static bool IsSameIdentity(PackageManifestIdentity manifest, InstalledPackage installed)
    {
        if (string.IsNullOrWhiteSpace(manifest.Name))
            return false;

        var installedName = GetInstalledIdentityName(installed);
        if (string.IsNullOrWhiteSpace(installedName) ||
            !manifest.Name.Trim().Equals(installedName, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrWhiteSpace(manifest.Publisher) &&
            !string.IsNullOrWhiteSpace(installed.Publisher))
        {
            return NormalizePublisher(manifest.Publisher)
                .Equals(NormalizePublisher(installed.Publisher), StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    /// <summary>
    /// True when <paramref name="installed"/> matches the expected identity
    /// advertised by an alias entry (by exact PFN or identity name).
    /// </summary>
    public static bool MatchesAlias(PackageIdentityAlias alias, InstalledPackage installed)
    {
        if (!string.IsNullOrWhiteSpace(alias.PackageFamilyName) &&
            !string.IsNullOrWhiteSpace(installed.PackageFamilyName) &&
            alias.PackageFamilyName.Trim().Equals(installed.PackageFamilyName.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        var installedName = GetInstalledIdentityName(installed);
        return !string.IsNullOrWhiteSpace(alias.PackageName) &&
               !string.IsNullOrWhiteSpace(installedName) &&
               alias.PackageName.Trim().Equals(installedName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Detects whether updating <paramref name="installed"/> to <paramref name="item"/>
    /// requires a migration update: true ONLY when the catalog version is newer
    /// AND the target identity differs from the installed package's identity.
    /// </summary>
    public static bool NeedsIdentityMigration(
        CatalogItem item,
        InstalledPackage installed,
        VersionCheckerService? versionChecker = null,
        PackageManifestIdentity? artifactIdentity = null)
    {
        var hasUpdate = versionChecker is not null
            ? versionChecker.HasUpdate(item, installed)
            : VersionComparison.IsNewer(item.Version, installed.Version);
        if (!hasUpdate)
            return false;

        // 1. Authoritative check: downloaded artifact manifest identity
        if (artifactIdentity is not null)
            return !IsSameIdentity(artifactIdentity, installed);

        // 2. Catalog-declared current package identity
        if (!string.IsNullOrWhiteSpace(item.PackageIdentity?.Name))
        {
            var expected = new PackageManifestIdentity(
                item.PackageIdentity.Name,
                item.PackageIdentity.Publisher);
            return !IsSameIdentity(expected, installed);
        }

        // 3. Override alias metadata: explicit legacy alias (current == false)
        //    or a current == true alias that doesn't match the installed package
        if (versionChecker is not null)
        {
            var match = versionChecker.ResolveCatalogMatch(installed);
            if (match is { IsLegacyIdentityAlias: true } &&
                match.Value.Item.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase))
                return true;

            if (versionChecker.TryGetCurrentIdentityAlias(item.Id, out var currentAlias) &&
                currentAlias is not null)
                return !MatchesAlias(currentAlias, installed);
        }

        return false;
    }

    /// <summary>
    /// Evaluates whether installing <paramref name="targetItem"/> (whose artifact
    /// manifest is <paramref name="manifestIdentity"/>) is a fresh install, an
    /// in-place update, an identity migration, or a blocked collision with a
    /// different installed app.
    /// </summary>
    public static InstallCompatibilityCheck EvaluateInstallCompatibility(
        CatalogItem targetItem,
        PackageManifestIdentity? manifestIdentity,
        IReadOnlyList<InstalledPackage> installedPackages,
        VersionCheckerService? versionChecker = null)
    {
        // Step 1: Same-identity check against every installed package using the real manifest.
        if (manifestIdentity is not null)
        {
            var sameIdentityPkg = installedPackages.FirstOrDefault(p => IsSameIdentity(manifestIdentity, p));
            if (sameIdentityPkg is not null)
            {
                if (sameIdentityPkg.IsSystemOrStoreOrigin)
                {
                    var otherName = sameIdentityPkg.DisplayName ?? sameIdentityPkg.Name;
                    return new InstallCompatibilityCheck(
                        InstallCompatibilityOutcome.IdentityCollision,
                        sameIdentityPkg,
                        ConflictingCatalogItem: null,
                        Reason: $"Package identity '{manifestIdentity.Name}' collides with installed {sameIdentityPkg.DisplayOrigin} app '{otherName}'. Two apps cannot share one package identity on Xbox; use a distinct identity or uninstall the conflicting app first.");
                }

                var resolved = versionChecker?.ResolveCatalogMatch(sameIdentityPkg);
                if (resolved is not null &&
                    !resolved.Value.Item.Id.Equals(targetItem.Id, StringComparison.OrdinalIgnoreCase))
                {
                    var otherApp = resolved.Value.Item;
                    return new InstallCompatibilityCheck(
                        InstallCompatibilityOutcome.IdentityCollision,
                        sameIdentityPkg,
                        ConflictingCatalogItem: otherApp,
                        Reason: $"Package identity '{manifestIdentity.Name}' is already used by '{otherApp.Name}'. Two apps cannot share one package identity on Xbox; uninstall '{otherApp.Name}' first or use a distinct package identity.");
                }

                // If versionChecker is unavailable (no catalog loaded), still catch
                // obvious collisions where the existing package does not match targetItem.
                if (versionChecker is null && !VersionCheckerService.IsPackageMatchBasic(targetItem, sameIdentityPkg))
                {
                    var otherName = sameIdentityPkg.DisplayName ?? sameIdentityPkg.Name;
                    return new InstallCompatibilityCheck(
                        InstallCompatibilityOutcome.IdentityCollision,
                        sameIdentityPkg,
                        ConflictingCatalogItem: null,
                        Reason: $"Package identity '{manifestIdentity.Name}' is already installed as '{otherName}'. Two apps cannot share one package identity on Xbox; uninstall '{otherName}' first or use a distinct package identity.");
                }

                return new InstallCompatibilityCheck(
                    InstallCompatibilityOutcome.InPlaceUpdate,
                    sameIdentityPkg,
                    Reason: $"Same package identity ({manifestIdentity.Name}) — in-place update, no conflict");
            }
        }

        // Step 2: Check whether this catalog item is already installed under a different identity.
        var existingSameApp = FindInstalledPackageForCatalogItem(targetItem, installedPackages, versionChecker);
        if (existingSameApp is not null)
        {
            if (manifestIdentity is not null)
            {
                var installedId = existingSameApp.PackageFamilyName ?? existingSameApp.Name;
                return new InstallCompatibilityCheck(
                    InstallCompatibilityOutcome.IdentityMigration,
                    existingSameApp,
                    Reason: $"Installed package '{existingSameApp.Name}' ({installedId}) has a different identity from new manifest '{manifestIdentity.Name}'");
            }

            // Fallback when manifest could not be read: compare stripped PFN / AppId / Id
            var installedPfn = existingSameApp.PackageFamilyName ?? "unknown";
            var catalogKey = targetItem.AppId ?? targetItem.Id ?? "unknown";
            if (string.Equals(installedPfn, catalogKey, StringComparison.OrdinalIgnoreCase))
            {
                return new InstallCompatibilityCheck(
                    InstallCompatibilityOutcome.InPlaceUpdate,
                    existingSameApp,
                    Reason: $"Same PFN ({installedPfn}) — in-place update, no conflict");
            }

            return new InstallCompatibilityCheck(
                InstallCompatibilityOutcome.HeuristicOverlap,
                existingSameApp,
                Reason: $"Overlap detected: '{existingSameApp.Name}' (PFN: {installedPfn}) may overlap with '{targetItem.Name}'");
        }

        return new InstallCompatibilityCheck(InstallCompatibilityOutcome.FreshInstall);
    }

    public static string GetInstalledIdentityName(InstalledPackage pkg)
    {
        if (!string.IsNullOrWhiteSpace(pkg.PackageFamilyName))
            return VersionCheckerService.StripPackageFamilyName(pkg.PackageFamilyName).Trim();

        if (!string.IsNullOrWhiteSpace(pkg.FullName))
            return pkg.FullName.Split('_', 2)[0].Trim();

        return pkg.Name?.Trim() ?? string.Empty;
    }

    public static string NormalizePublisher(string publisher)
    {
        var parts = publisher.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var eq = parts[i].IndexOf('=');
            if (eq > 0)
            {
                var key = parts[i][..eq].Trim();
                var val = parts[i][(eq + 1)..].Trim();
                parts[i] = $"{key}={val}";
            }
        }
        return string.Join(", ", parts);
    }

    private static InstalledPackage? FindInstalledPackageForCatalogItem(
        CatalogItem targetItem,
        IReadOnlyList<InstalledPackage> installedPackages,
        VersionCheckerService? versionChecker)
    {
        if (versionChecker is not null && versionChecker.HasCatalog)
        {
            foreach (var pkg in installedPackages)
            {
                var match = versionChecker.ResolveCatalogMatch(pkg);
                if (match is not null &&
                    match.Value.Item.Id.Equals(targetItem.Id, StringComparison.OrdinalIgnoreCase))
                    return pkg;
            }
        }

        return installedPackages.FirstOrDefault(p => VersionCheckerService.IsPackageMatchBasic(targetItem, p));
    }
}
