#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using XBVault.Helpers;
using XBVault.Models;

namespace XBVault.Services;

public class VersionCheckerService
{
    private readonly PackageOverrideService _overrideService;
    private readonly LocalOverrideService? _localOverrideService;
    private readonly UpdateVersionCache _cache;
    private IReadOnlyList<CatalogItem> _catalog = [];
    private string? _justUpdatedItemName;

    public VersionCheckerService(PackageOverrideService overrideService, UpdateVersionCache? cache = null, LocalOverrideService? localOverrideService = null)
    {
        _overrideService = overrideService;
        _cache = cache ?? new UpdateVersionCache();
        _localOverrideService = localOverrideService;
    }

    public bool HasCatalog => _catalog.Count > 0;

    public void SetCatalog(IReadOnlyList<CatalogItem> catalog) => _catalog = catalog;

    public void MarkJustUpdated(string name) => _justUpdatedItemName = name;

    public OutdatedPackage? FindOutdated(InstalledPackage pkg, bool ignoreSuppression = false)
    {
        var (match, isOutdated) = FindCatalogMatch(pkg, ignoreSuppression);
        if (match is null || !isOutdated)
            return null;

        var effectiveVer = GetEffectiveVersion(match, match.Version ?? string.Empty);
        return new OutdatedPackage
        {
            Installed = pkg,
            Catalog = match,
            InstalledVersion = VersionComparison.TryParse(pkg.Version, out var iv) ? iv : null,
            AvailableVersion = VersionComparison.TryParse(effectiveVer, out var cv) ? cv : null,
            IsCompatible = true
        };
    }

    public (CatalogItem? match, bool isOutdated) FindCatalogMatch(InstalledPackage pkg, bool ignoreSuppression = false)
    {
        var match = FindInstalledCatalogItem(pkg);
        if (match is null)
            return (null, false);

        if (!ignoreSuppression && IsJustUpdated(match) && !IsIgnoredForUpdates(pkg, match))
        {
            _justUpdatedItemName = null;
            RecordUpdate(match, pkg);
            return (match, false);
        }

        return (match, HasUpdate(match, pkg, ignoreSuppression));
    }

    public CatalogMatchResult? ResolveCatalogMatch(InstalledPackage pkg)
    {
        // 1. Exact catalog Name match wins over aliases (unless a local override
        //    explicitly remapped the package name, handled below when no exact name matches).
        var exactNameMatch = FindExactCatalogNameMatch(pkg);
        if (exactNameMatch is not null)
            return new CatalogMatchResult(exactNameMatch, MatchedAlias: null, IsAliasMatch: false);

        // 2. Explicit identity aliases (local before shipped) — only for non-Store/System packages.
        var aliasMatch = FindAliasMatch(pkg);
        if (aliasMatch is not null)
            return aliasMatch;

        // 3. Legacy local/shipped overrides.
        var overrideMatch = FindOverrideMatch(pkg);
        if (overrideMatch is not null)
            return new CatalogMatchResult(overrideMatch, MatchedAlias: null, IsAliasMatch: false);

        // 4. Algorithmic heuristics.
        var heuristicMatch = FindHeuristicMatch(pkg);
        if (heuristicMatch is not null)
            return new CatalogMatchResult(heuristicMatch, MatchedAlias: null, IsAliasMatch: false);

        return null;
    }

    private CatalogItem? FindInstalledCatalogItem(InstalledPackage pkg)
        => ResolveCatalogMatch(pkg)?.Item;

    private CatalogItem? FindExactCatalogNameMatch(InstalledPackage pkg)
    {
        if (string.IsNullOrWhiteSpace(pkg.Name))
            return null;

        return _catalog.FirstOrDefault(c => c.Name.Equals(pkg.Name, StringComparison.OrdinalIgnoreCase));
    }

    private CatalogMatchResult? FindAliasMatch(InstalledPackage pkg)
    {
        // Reject Inbox (2) and Store (3) origins so spoofed identities like
        // Microsoft.MicrosoftEdge_8wekyb3d8bbwe never claim a genuine Store/OS app.
        if (pkg.IsSystemOrStoreOrigin)
            return null;

        if (_localOverrideService is not null &&
            _localOverrideService.TryGetIdentityAlias(pkg.PackageFamilyName, pkg.Name, out var localAlias) &&
            localAlias is not null)
        {
            var localItem = FindCatalogItemById(localAlias.CatalogId);
            if (localItem is not null)
                return new CatalogMatchResult(localItem, localAlias, IsAliasMatch: true);
        }

        if (_overrideService.TryGetIdentityAlias(pkg.PackageFamilyName, pkg.Name, out var shippedAlias) &&
            shippedAlias is not null)
        {
            var shippedItem = FindCatalogItemById(shippedAlias.CatalogId);
            if (shippedItem is not null)
                return new CatalogMatchResult(shippedItem, shippedAlias, IsAliasMatch: true);
        }

        return null;
    }

    private CatalogItem? FindCatalogItemById(string catalogId)
        => _catalog.FirstOrDefault(c => c.Id.Equals(catalogId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Returns the identity alias explicitly marked <c>current: true</c> for
    /// <paramref name="catalogId"/> (local aliases take priority over shipped).
    /// </summary>
    public bool TryGetCurrentIdentityAlias(string catalogId, out PackageIdentityAlias? alias)
    {
        if (string.IsNullOrWhiteSpace(catalogId))
        {
            alias = null;
            return false;
        }

        if (_localOverrideService is not null)
        {
            var local = _localOverrideService.Aliases.FirstOrDefault(a =>
                a.Current == true && a.CatalogId.Equals(catalogId, StringComparison.OrdinalIgnoreCase));
            if (local is not null)
            {
                alias = local;
                return true;
            }
        }

        var shipped = _overrideService.GetAliasesForCatalog(catalogId)
            .FirstOrDefault(a => a.Current == true);
        if (shipped is not null)
        {
            alias = shipped;
            return true;
        }

        alias = null;
        return false;
    }

    private bool IsJustUpdated(CatalogItem item)
        => !string.IsNullOrEmpty(_justUpdatedItemName) &&
           (item.Name.Equals(_justUpdatedItemName, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(item.Id) && item.Id.Equals(_justUpdatedItemName, StringComparison.OrdinalIgnoreCase)));

    internal bool HasUpdate(CatalogItem item, InstalledPackage pkg, bool ignoreSuppression = false)
    {
        if (IsIgnoredForUpdates(pkg, item) || (!ignoreSuppression && IsJustUpdated(item)))
            return false;

        var installedVersion = pkg.Version ?? string.Empty;
        var availableVersion = GetEffectiveVersion(item, item.Version ?? string.Empty);
        if (!ignoreSuppression && IsSuppressedInCache(item, availableVersion, installedVersion))
            return false;

        return VersionComparison.TryParse(installedVersion, out var installed) &&
               VersionComparison.TryParse(availableVersion, out var available) &&
               available > installed;
    }

    private bool IsSuppressedInCache(CatalogItem item, string availableVersion, string installedVersion)
    {
        if (!string.IsNullOrWhiteSpace(item.Id) &&
            _cache.TryGetSuppressed(item.Id, availableVersion, installedVersion))
            return true;

        return _cache.TryGetSuppressed(item.Name, availableVersion, installedVersion);
    }

    /// <summary>
    /// Resolves installed packages to catalog items with the same override-first
    /// pipeline used everywhere else, keeping the highest installed version when
    /// the same app is installed more than once (old + new build). Keyed by
    /// catalog item id.
    /// </summary>
    public Dictionary<string, (InstalledPackage Package, bool IsOutdated)> ResolveInstalledPackages(
        IEnumerable<InstalledPackage> packages, bool ignoreSuppression = true)
    {
        var best = new Dictionary<string, (InstalledPackage Package, bool IsOutdated)>(StringComparer.OrdinalIgnoreCase);
        foreach (var pkg in packages)
        {
            var match = FindInstalledCatalogItem(pkg);
            if (match is null) continue;

            if (!best.TryGetValue(match.Id, out var current) ||
                VersionComparison.IsNewer(pkg.Version, current.Package.Version))
                best[match.Id] = (pkg, HasUpdate(match, pkg, ignoreSuppression));
        }
        return best;
    }

    public void RecordUpdate(CatalogItem catalog, InstalledPackage installed)
    {
        var catalogVer = catalog.Version ?? string.Empty;
        var effectiveVer = GetEffectiveVersion(catalog, catalogVer);
        var key = !string.IsNullOrWhiteSpace(catalog.Id) ? catalog.Id : catalog.Name;
        _cache.RecordUpdate(key, effectiveVer, installed.Version ?? string.Empty);
    }

    private string GetEffectiveVersion(CatalogItem catalog, string catalogVersion)
    {
        if (_localOverrideService is not null &&
            _localOverrideService.TryGetPackageVersion(catalog.Id, catalogVersion, out var localVer) &&
            !string.IsNullOrWhiteSpace(localVer))
        {
            return localVer;
        }

        if (_overrideService.TryGetPackageVersion(catalog.Id, catalogVersion, out var overrideVer) &&
            !string.IsNullOrWhiteSpace(overrideVer))
        {
            return overrideVer;
        }
        return catalogVersion;
    }

    /// <summary>
    /// First heuristic match, but an exact identity match (name/display name/
    /// PFN/FullName base) always wins over a looser prefix or URL match. Without
    /// this, catalog order decided: e.g. "RetroArch" could resolve to the
    /// "Retroarch 3DS" entry if it came first.
    /// </summary>
    private CatalogItem? FindHeuristicMatch(InstalledPackage pkg)
    {
        CatalogItem? first = null;
        foreach (var item in _catalog)
        {
            if (!IsPackageMatch(item, pkg)) continue;
            if (IsExactIdentityMatch(item, pkg)) return item;
            first ??= item;
        }
        return first;
    }

    private static bool IsExactIdentityMatch(CatalogItem catalog, InstalledPackage pkg)
    {
        if (catalog.Name.Equals(pkg.Name, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(pkg.DisplayName) &&
            catalog.Name.Equals(pkg.DisplayName, StringComparison.OrdinalIgnoreCase))
            return true;

        var pfn = !string.IsNullOrEmpty(pkg.PackageFamilyName) ? StripPackageFamilyName(pkg.PackageFamilyName) : null;
        if (pfn is not null && catalog.Name.Equals(pfn, StringComparison.OrdinalIgnoreCase))
            return true;

        var fullNameBase = !string.IsNullOrEmpty(pkg.FullName) ? pkg.FullName.Split('_', 2)[0] : null;
        return !string.IsNullOrEmpty(fullNameBase) &&
               catalog.Name.Equals(fullNameBase, StringComparison.OrdinalIgnoreCase);
    }

    private CatalogItem? FindOverrideMatch(InstalledPackage pkg)
    {
        // Local (user-authored) overrides take priority over shipped ones.
        if (_localOverrideService is not null)
        {
            var localMatch = ResolveOverride(pkg.Name, isPfn: false);
            if (localMatch is not null) return localMatch;
        }

        var pfn = !string.IsNullOrEmpty(pkg.PackageFamilyName) ? StripPackageFamilyName(pkg.PackageFamilyName) : null;

        if (pfn is not null && _overrideService.TryGetCatalogId(pfn, out var overrideId))
        {
            var match = _catalog.FirstOrDefault(c => c.Id.Equals(overrideId, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        if (_overrideService.TryGetCatalogIdByName(pkg.Name, out var overrideIdByName))
        {
            var match = _catalog.FirstOrDefault(c => c.Id.Equals(overrideIdByName, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        return null;
    }

    private CatalogItem? ResolveOverride(string name, bool isPfn)
    {
        if (_localOverrideService is null || string.IsNullOrWhiteSpace(name))
            return null;

        if (_localOverrideService.TryGetCatalogIdByName(name, out var localId))
        {
            var match = _catalog.FirstOrDefault(c => c.Id.Equals(localId, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        return null;
    }

    public bool IsPackageMatch(CatalogItem catalog, InstalledPackage pkg)
    {
        // E0: Exact matches (highest confidence)
        if (catalog.Name.Equals(pkg.Name, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(pkg.DisplayName) && catalog.Name.Equals(pkg.DisplayName, StringComparison.OrdinalIgnoreCase))
            return true;

        var pfn = !string.IsNullOrEmpty(pkg.PackageFamilyName) ? StripPackageFamilyName(pkg.PackageFamilyName) : null;

        if (pfn is not null && catalog.Name.Equals(pfn, StringComparison.OrdinalIgnoreCase))
            return true;

        // E0c: FullName contains catalog name (FullName format: "Name_Version_Arch__hash")
        var fullNameBase = !string.IsNullOrEmpty(pkg.FullName) ? pkg.FullName.Split('_', 2)[0] : null;
        if (!string.IsNullOrEmpty(fullNameBase) && catalog.Name.Equals(fullNameBase, StringComparison.OrdinalIgnoreCase))
            return true;

        // E0d: AppId/Id word-contains — require Id shorter than pkg name AND at least half its length
        // Prevents "doom" (4) matching "Doom64EXClassicUWP" (18) via substring word boundary
        if (!string.IsNullOrEmpty(catalog.AppId) && catalog.AppId.Length < pkg.Name.Length &&
            catalog.AppId.Length * 2 >= pkg.Name.Length && ContainsAsWord(pkg.Name, catalog.AppId))
            return true;

        if (!string.IsNullOrEmpty(catalog.Id) && catalog.Id.Length < pkg.Name.Length &&
            catalog.Id.Length * 2 >= pkg.Name.Length && ContainsAsWord(pkg.Name, catalog.Id))
            return true;

        // E1: Alphanumeric normalization — strip non-alnum, lowercase
        // Handles "Super Mario Bros Remastered" vs "SuperMarioBrosRemastered" (spaces)
        var catNorm = NormalizeAlnum(catalog.Name);
        var pkgNameNorm = NormalizeAlnum(pkg.Name);
        var pkgDisplayNorm = !string.IsNullOrEmpty(pkg.DisplayName) ? NormalizeAlnum(pkg.DisplayName) : null;

        if (catNorm.Equals(pkgNameNorm, StringComparison.OrdinalIgnoreCase))
            return true;

        if (pkgDisplayNorm is not null && catNorm.Equals(pkgDisplayNorm, StringComparison.OrdinalIgnoreCase))
            return true;

        if (pfn is not null && catNorm.Equals(NormalizeAlnum(pfn), StringComparison.OrdinalIgnoreCase))
            return true;

        // E1.1: Normalized prefix/containment for Name/DisplayName
        // SAFE direction only: pkgNameNorm startsWith catNorm (pkg has extra generic text like "Emulator", "UWP")
        // e.g. "DolphinEmulator" startsWith "Dolphin", "ScummVMUWPFrontend" startsWith "ScummVM"
        // REJECTED: catNorm startsWith pkgNameNorm — "CastlevaniaRevamped" startsWith "Castlevania" is a different app
        // Require catNorm >= 6 chars to prevent short names like "DOOM" (4) and "HeXen" (5) from matching unrelated packages
        var pfnNorm = pfn is not null ? NormalizeAlnum(pfn) : null;

        if (catNorm.Length >= 6 && pkgNameNorm.Length >= 6)
        {
            if (StartsWithNorm(pkgNameNorm, catNorm))
                return true;
        }

        if (pkgDisplayNorm is not null && catNorm.Length >= 6 && pkgDisplayNorm.Length >= 6)
        {
            if (StartsWithNorm(pkgDisplayNorm, catNorm))
                return true;
            // Also allow containment when DisplayName is longer (e.g. "SpaceCadetPinballUWP" contains "SpaceCadetPinball")
            if (ContainsWithRatio(pkgDisplayNorm, catNorm, 0.55))
                return true;
        }

        // E1.1c: the catalog title extends the installed name with a subtitle
        // ("Daytona USA 2" -> "Daytona USA 2: Power Edition",
        //  "Sega Rally Championship" -> "Sega Rally Championship (1995)").
        // Only ':' and " (" count as separators: a plain space would match
        // unrelated franchises ("Castlevania Revamped" starting with "Castlevania").
        if (pkg.Name.Length >= 6 && HasSubtitleSuffix(catalog.Name, pkg.Name))
            return true;

        // E1.1p: PFN prefix — bidirectional, PFN is authoritative system identifier
        // "Sonic1" prefix of "Sonic1Decompilation" (catalog has extra "Decompilation")
        // "ScummVMFrontend" startsWith "ScummVM" (catalog is core name)
        // NOTE: ContainsWithRatio removed — substring containment causes false positives
        // (e.g. PFN "recomp" inside catalog "gen1recomp"). StartsWithNorm handles all
        // legitimate prefix cases; E1 handles exact normalized matches.
        if (pfnNorm is not null && catNorm.Length >= 6 && pfnNorm.Length >= 6)
        {
            if (StartsWithNorm(catNorm, pfnNorm) || StartsWithNorm(pfnNorm, catNorm))
                return true;
        }

        // E1.1f: FullName base prefix — safe direction only (pkg has extra text)
        if (!string.IsNullOrEmpty(fullNameBase))
        {
            var fullNameBaseNorm = NormalizeAlnum(fullNameBase);
            if (fullNameBaseNorm.Length >= 4 && StartsWithNorm(fullNameBaseNorm, catNorm))
                return true;
        }

        // E1.2: Strip common suffixes (UWP, Frontend, PC) then recheck E1
        // Handles "dxx_rebirth_uwp" vs "DXX Rebirth", "Space Cadet Pinball UWP" vs "SpaceCadetPinball"
        var pkgNameStripped = StripCommonSuffixes(pkg.Name);
        var pkgDisplayStripped = !string.IsNullOrEmpty(pkg.DisplayName) ? StripCommonSuffixes(pkg.DisplayName) : null;
        var pfnStripped = pfn is not null ? StripCommonSuffixes(pfn) : null;

        if (!ReferenceEquals(pkgNameStripped, pkg.Name))
        {
            var stripped = NormalizeAlnum(pkgNameStripped);
            if (catNorm.Equals(stripped, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (pkgDisplayStripped is not null && !ReferenceEquals(pkgDisplayStripped, pkg.DisplayName))
        {
            var stripped = NormalizeAlnum(pkgDisplayStripped);
            if (catNorm.Equals(stripped, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (pfnStripped is not null && !ReferenceEquals(pfnStripped, pfn))
        {
            var stripped = NormalizeAlnum(pfnStripped);
            if (catNorm.Equals(stripped, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // E2: Download URL filename contains package Name or DisplayName
        // Handles SMBR: downloadUrl "SMBR_1.2.zip" contains Name "SMBR"
        // DisplayName requires >=5 chars to avoid "UWP" matching unrelated URLs (e.g. CVR-UWP-1.0.0.0.zip)
        if (DownloadUrlContains(pkg.Name, catalog) ||
            (!string.IsNullOrEmpty(pkg.DisplayName) && pkg.DisplayName.Length >= 5 && DownloadUrlContains(pkg.DisplayName, catalog)))
            return true;

        // E2.1: Download URL filename first-token starts with package Name (prefix match)
        // Handles SRB2: URL token "SRB2SDL2" startsWith "SRB2"
        if (DownloadFilenameTokenStartsWith(pkg.Name, catalog))
            return true;

        // E3: Reverse — catalog.AppId word-contains PFN
        // Handles cases where PFN is abbreviation embedded in appId (e.g. "sm64ex" in "sm64ex.uwp")
        // Uses word-boundary + ratio guard to prevent "recomp" matching "gen1recomp"
        if (!string.IsNullOrEmpty(catalog.AppId) && pfn is not null &&
            pfn.Length * 2 >= catalog.AppId.Length && ContainsAsWord(catalog.AppId, pfn))
            return true;

        // E4: Download URL filename first-token prefix of PFN (or vice versa), minimum 4 chars
        // Handles SMWRP: url firstToken "SMWR" is prefix of PFN "SMWRP"
        if (pfn is not null && DownloadTokenPrefixMatch(pfn, catalog))
            return true;

        // E5: Manual override table (final fallback — zero false positives)
        if (!string.IsNullOrEmpty(pfn) && _overrideService.TryGetCatalogId(pfn, out var overrideId))
        {
            if (catalog.Id.Equals(overrideId, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (_overrideService.TryGetCatalogIdByName(pkg.Name, out var overrideIdByName))
        {
            if (catalog.Id.Equals(overrideIdByName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static bool IsPackageMatchBasic(CatalogItem catalog, InstalledPackage pkg)
    {
        // E0: Exact matches (highest confidence)
        if (catalog.Name.Equals(pkg.Name, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(pkg.DisplayName) && catalog.Name.Equals(pkg.DisplayName, StringComparison.OrdinalIgnoreCase))
            return true;

        var pfn = !string.IsNullOrEmpty(pkg.PackageFamilyName) ? StripPackageFamilyName(pkg.PackageFamilyName) : null;

        if (pfn is not null && catalog.Name.Equals(pfn, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(catalog.AppId) && catalog.AppId.Length < pkg.Name.Length &&
            catalog.AppId.Length * 2 >= pkg.Name.Length && ContainsAsWord(pkg.Name, catalog.AppId))
            return true;

        if (!string.IsNullOrEmpty(catalog.Id) && catalog.Id.Length < pkg.Name.Length &&
            catalog.Id.Length * 2 >= pkg.Name.Length && ContainsAsWord(pkg.Name, catalog.Id))
            return true;

        // E1: Alphanumeric normalization
        var catNorm = NormalizeAlnum(catalog.Name);
        if (pfn is not null && catNorm.Equals(NormalizeAlnum(pfn), StringComparison.OrdinalIgnoreCase))
            return true;

        // E2: Download URL filename contains package Name or DisplayName
        if (DownloadUrlContains(pkg.Name, catalog) ||
            (!string.IsNullOrEmpty(pkg.DisplayName) && DownloadUrlContains(pkg.DisplayName, catalog)))
            return true;

        // E3: Reverse — catalog.AppId word-contains PFN
        if (!string.IsNullOrEmpty(catalog.AppId) && pfn is not null &&
            pfn.Length * 2 >= catalog.AppId.Length && ContainsAsWord(catalog.AppId, pfn))
            return true;

        // E4: Download URL filename first-token prefix of PFN (or vice versa), minimum 4 chars
        if (pfn is not null && DownloadTokenPrefixMatch(pfn, catalog))
            return true;

        return false;
    }

    public static string StripPackageFamilyName(string familyName)
    {
        var idx = familyName.LastIndexOf('_');
        return idx > 0 ? familyName[..idx] : familyName;
    }

    private static string StripCommonSuffixes(string value)
    {
        const string UWP = "UWP";
        const string Frontend = "Frontend";
        const string PC = "PC";
        var result = value;
        if (result.EndsWith(UWP, StringComparison.OrdinalIgnoreCase) && result.Length > UWP.Length + 2)
            result = result[..^UWP.Length].TrimEnd();
        else if (result.EndsWith(Frontend, StringComparison.OrdinalIgnoreCase) && result.Length > Frontend.Length + 2)
            result = result[..^Frontend.Length].TrimEnd();
        else if (result.EndsWith(PC, StringComparison.OrdinalIgnoreCase) && result.Length > PC.Length + 2)
            result = result[..^PC.Length].TrimEnd();
        return result;
    }

    private static bool IsIgnoredForUpdates(InstalledPackage pkg, CatalogItem? match = null)
    {
        var settings = SettingsService.Current;
        if (settings is null)
            return false;

        var catalogId = match?.Id ?? pkg.MatchedCatalogId;
        if (!string.IsNullOrWhiteSpace(catalogId) &&
            settings.IgnoredUpdateCatalogIds is { Count: > 0 } ignoredIds &&
            ignoredIds.Contains(catalogId, StringComparer.OrdinalIgnoreCase))
            return true;

        var pfn = pkg.PackageFamilyName;
        if (string.IsNullOrEmpty(pfn))
            return false;

        var ignoredPfns = settings.IgnoredUpdatePackageFamilies;
        return ignoredPfns is { Count: > 0 } && ignoredPfns.Contains(pfn, StringComparer.OrdinalIgnoreCase);
    }

    private static string NormalizeAlnum(string value)
    {
        return System.Text.RegularExpressions.Regex.Replace(value, "[^a-zA-Z0-9]", "");
    }

    private static bool StartsWithNorm(string text, string prefix)
    {
        return text.Length >= prefix.Length &&
               text.AsSpan(0, prefix.Length).Equals(prefix.AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsWithRatio(string text, string contained, double minRatio)
    {
        if (!text.Contains(contained, StringComparison.OrdinalIgnoreCase))
            return false;
        return contained.Length >= text.Length * minRatio;
    }

    private static bool HasSubtitleSuffix(string catalogName, string packageName)
    {
        if (catalogName.Length <= packageName.Length) return false;
        if (!catalogName.StartsWith(packageName, StringComparison.OrdinalIgnoreCase)) return false;

        var rest = catalogName.AsSpan(packageName.Length);
        return rest.StartsWith(":") || rest.StartsWith(" (");
    }

    private static bool IsPackageArtifactUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return false;
        var path = url.Split('?', '#')[0];
        return path.EndsWith(".appx", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".msix", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".appxbundle", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".msixbundle", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static bool DownloadUrlContains(string value, CatalogItem catalog)
    {
        if (string.IsNullOrEmpty(value) || value.Length < 3) return false;

        var urls = new[] { catalog.DownloadUrl }
            .Concat(catalog.Downloads.Select(d => d.Url))
            .Where(u => !string.IsNullOrEmpty(u))
            .Distinct();

        foreach (var url in urls)
        {
            var filename = Path.GetFileNameWithoutExtension(url);
            if (string.IsNullOrEmpty(filename) || filename.Length < 3) continue;

            if (!ContainsAsWord(filename, value))
                continue;

            // Short names (<=5 chars) that pass word boundary are reliable enough
            if (value.Length <= 5)
                return true;

            if (Math.Min(value.Length, filename.Length) >= Math.Max(value.Length, filename.Length) * 0.5)
                return true;
        }

        return false;
    }

    private static bool ContainsAsWord(string text, string word)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word)) return false;
        int idx = 0;
        while (idx <= text.Length - word.Length)
        {
            idx = text.IndexOf(word, idx, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            bool startOk = idx == 0 || !char.IsLetterOrDigit(text[idx - 1]);
            int endIdx = idx + word.Length;
            bool endOk = endIdx >= text.Length || !char.IsLetterOrDigit(text[endIdx]);
            if (startOk && endOk) return true;
            idx++;
        }
        return false;
    }

    private static bool DownloadFilenameTokenStartsWith(string pkgName, CatalogItem catalog)
    {
        if (string.IsNullOrEmpty(pkgName) || pkgName.Length < 3) return false;

        var urls = new[] { catalog.DownloadUrl }
            .Concat(catalog.Downloads.Select(d => d.Url))
            .Where(u => !string.IsNullOrEmpty(u))
            .Distinct();

        foreach (var url in urls)
        {
            // Only real package artifacts: a generic web page filename such as
            // "default.php" must never become a release token.
            if (!IsPackageArtifactUrl(url)) continue;
            var filename = Path.GetFileNameWithoutExtension(url);
            if (string.IsNullOrEmpty(filename)) continue;

            var token = filename.Split('_')[0];
            if (token.Length < pkgName.Length) continue;

            if (token.StartsWith(pkgName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool DownloadTokenPrefixMatch(string pfn, CatalogItem catalog)
    {
        var urls = new[] { catalog.DownloadUrl }
            .Concat(catalog.Downloads.Select(d => d.Url))
            .Where(u => !string.IsNullOrEmpty(u))
            .Distinct();

        foreach (var url in urls)
        {
            // Same guard as E2.1: tokens come from package artifacts only.
            if (!IsPackageArtifactUrl(url)) continue;
            var filename = Path.GetFileNameWithoutExtension(url);
            if (string.IsNullOrEmpty(filename)) continue;

            var token = filename.Split('_')[0];
            if (token.Length < 4 || pfn.Length < 4) continue;

            if (pfn.StartsWith(token, StringComparison.OrdinalIgnoreCase) ||
                token.StartsWith(pfn, StringComparison.OrdinalIgnoreCase))
            {
                // Reject short prefix matches — "DOOM" prefix must not match "Doom64EXClassicUWP"
                var shorter = Math.Min(token.Length, pfn.Length);
                var longer = Math.Max(token.Length, pfn.Length);
                if (shorter >= longer * 0.5)
                    return true;
            }
        }

        return false;
    }
}
