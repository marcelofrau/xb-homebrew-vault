#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Platform;
using XBVault.Models;

namespace XBVault.Services;

public sealed class PackageOverrideService : IDisposable
{
    private const string GitHubRawUrl =
        AppUrls.OverridesJson;

    private const string EmbeddedAssetPath = "avares://XBVault/Assets/package-overrides.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private Dictionary<string, string> _byPfn = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _byName = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _imageByPfn = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _imageByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string CatalogId, string CatalogVersion), string> _versionOverrides = new();
    private readonly Dictionary<string, PackageIdentityAlias> _aliasByPfn = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PackageIdentityAlias> _aliasByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ambiguousAliasPfns = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ambiguousAliasNames = new(StringComparer.OrdinalIgnoreCase);
    private bool _initialized;

    public PackageOverrideService(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.Add("User-Agent", "XB Homebrew Vault");
    }

    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            LoadEmbedded();
            Logger.Debug("PackageOverrideService: embedded overrides loaded");
        }
        catch (Exception ex)
        {
            Logger.Warn($"PackageOverrideService: embedded load failed: {ex.Message}");
        }

        _ = FetchRemoteAsync();
    }

    private void LoadEmbedded()
    {
        var uri = new Uri(EmbeddedAssetPath);
        using var stream = AssetLoader.Open(uri);
        using var reader = new StreamReader(stream);
        var json = reader.ReadToEnd();
        ParseAndMerge(json);
    }

    internal async Task FetchRemoteAsync()
    {
        try
        {
            Logger.Debug("PackageOverrideService: fetching remote overrides...");
            var response = await _http.GetAsync(GitHubRawUrl);
            if (!response.IsSuccessStatusCode)
            {
                Logger.Debug($"PackageOverrideService: remote returned {response.StatusCode}, using embedded only");
                return;
            }

            var json = await response.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(json))
            {
                Logger.Debug("PackageOverrideService: remote empty, using embedded only");
                return;
            }

            var localCount = _byPfn.Count + _byName.Count;
            var localVersionCount = _versionOverrides.Count;
            ParseAndMerge(json);
            Logger.Info($"PackageOverrideService: remote overrides merged ({_byPfn.Count + _byName.Count} package + {_versionOverrides.Count} version overrides)");
        }
        catch (HttpRequestException ex)
        {
            Logger.Debug($"PackageOverrideService: remote fetch failed ({ex.Message}), using embedded only");
        }
        catch (TaskCanceledException)
        {
            Logger.Debug("PackageOverrideService: remote fetch timed out, using embedded only");
        }
        catch (Exception ex)
        {
            Logger.Warn($"PackageOverrideService: remote fetch error: {ex.Message}");
        }
    }

    internal void ParseAndMerge(string json)
    {
        PackageOverrideData? data;
        try
        {
            data = JsonSerializer.Deserialize<PackageOverrideData>(json, JsonOptions);
        }
        catch (JsonException)
        {
            Logger.Debug("PackageOverrideService: invalid overrides JSON, ignoring");
            return;
        }
        if (data is null) return;

        if (data.PackageFamilyNameOverrides is not null)
        {
            foreach (var entry in data.PackageFamilyNameOverrides)
            {
                var key = entry.PackageFamilyName?.Trim();
                if (string.IsNullOrWhiteSpace(key)) continue;

                if (!string.IsNullOrWhiteSpace(entry.CatalogId))
                    _byPfn[key] = entry.CatalogId.Trim();

                if (!string.IsNullOrWhiteSpace(entry.ImageUrl))
                    _imageByPfn[key] = entry.ImageUrl.Trim();
            }
        }

        if (data.PackageNameOverrides is not null)
        {
            foreach (var entry in data.PackageNameOverrides)
            {
                var key = entry.PackageName?.Trim();
                if (string.IsNullOrWhiteSpace(key)) continue;

                if (!string.IsNullOrWhiteSpace(entry.CatalogId))
                    _byName[key] = entry.CatalogId.Trim();

                if (!string.IsNullOrWhiteSpace(entry.ImageUrl))
                    _imageByName[key] = entry.ImageUrl.Trim();
            }
        }

        if (data.VersionOverrides is not null)
        {
            foreach (var entry in data.VersionOverrides)
            {
                var catalogId = entry.CatalogId?.Trim();
                var catalogVersion = entry.CatalogVersion?.Trim();
                var packageVersion = entry.PackageVersion?.Trim();
                if (string.IsNullOrWhiteSpace(catalogId) ||
                    string.IsNullOrWhiteSpace(catalogVersion) ||
                    string.IsNullOrWhiteSpace(packageVersion)) continue;

                _versionOverrides[(catalogId, catalogVersion)] = packageVersion;
            }
        }

        if (data.PackageIdentityAliases is not null)
        {
            foreach (var raw in data.PackageIdentityAliases)
            {
                var catalogId = raw.CatalogId?.Trim();
                var pfn = raw.PackageFamilyName?.Trim();
                var name = raw.PackageName?.Trim();
                if (string.IsNullOrWhiteSpace(catalogId) ||
                    (string.IsNullOrWhiteSpace(pfn) && string.IsNullOrWhiteSpace(name)))
                    continue;

                var normalized = new PackageIdentityAlias
                {
                    CatalogId = catalogId,
                    PackageFamilyName = string.IsNullOrWhiteSpace(pfn) ? null : pfn,
                    PackageName = string.IsNullOrWhiteSpace(name) ? null : name,
                    Current = raw.Current
                };

                if (normalized.PackageFamilyName is not null)
                    RegisterAliasKey(_aliasByPfn, _ambiguousAliasPfns, normalized.PackageFamilyName, normalized, "PFN");

                if (normalized.PackageName is not null)
                    RegisterAliasKey(_aliasByName, _ambiguousAliasNames, normalized.PackageName, normalized, "packageName");
            }
        }
    }

    private static void RegisterAliasKey(
        Dictionary<string, PackageIdentityAlias> map,
        HashSet<string> ambiguous,
        string key,
        PackageIdentityAlias alias,
        string kind)
    {
        if (ambiguous.Contains(key))
        {
            Logger.Warn($"PackageOverrideService: rejecting duplicate identity alias {kind} '{key}' for '{alias.CatalogId}' (already ambiguous)");
            return;
        }

        if (map.TryGetValue(key, out var existing) &&
            !existing.CatalogId.Equals(alias.CatalogId, StringComparison.OrdinalIgnoreCase))
        {
            map.Remove(key);
            ambiguous.Add(key);
            Logger.Warn($"PackageOverrideService: rejecting ambiguous identity alias {kind} '{key}' claimed by both '{existing.CatalogId}' and '{alias.CatalogId}'");
            return;
        }

        map[key] = alias;
    }

    public bool TryGetCatalogId(string packageFamilyName, out string? catalogId)
    {
        return _byPfn.TryGetValue(packageFamilyName, out catalogId);
    }

    public bool TryGetCatalogIdByName(string packageName, out string? catalogId)
    {
        return _byName.TryGetValue(packageName, out catalogId);
    }

    public bool TryGetImageUrl(string packageFamilyName, out string? imageUrl)
    {
        return _imageByPfn.TryGetValue(packageFamilyName, out imageUrl);
    }

    public bool TryGetImageUrlByName(string packageName, out string? imageUrl)
    {
        return _imageByName.TryGetValue(packageName, out imageUrl);
    }

    public bool TryGetPackageVersion(string catalogId, string catalogVersion, out string? packageVersion)
    {
        return _versionOverrides.TryGetValue((catalogId, catalogVersion), out packageVersion);
    }

    public bool TryGetIdentityAlias(string? packageFamilyName, string? packageName, out PackageIdentityAlias? alias)
    {
        var pfn = packageFamilyName?.Trim();
        if (!string.IsNullOrWhiteSpace(pfn))
        {
            if (_ambiguousAliasPfns.Contains(pfn))
            {
                alias = null;
                return false;
            }
            if (_aliasByPfn.TryGetValue(pfn, out alias))
                return true;
        }

        var name = packageName?.Trim();
        if (!string.IsNullOrWhiteSpace(name))
        {
            if (_ambiguousAliasNames.Contains(name))
            {
                alias = null;
                return false;
            }
            if (_aliasByName.TryGetValue(name, out alias))
                return true;
        }

        alias = null;
        return false;
    }

    public IReadOnlyList<PackageIdentityAlias> GetAliasesForCatalog(string catalogId)
    {
        if (string.IsNullOrWhiteSpace(catalogId)) return [];
        return _aliasByPfn.Values
            .Concat(_aliasByName.Values)
            .Where(a => a.CatalogId.Equals(catalogId, StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .ToList();
    }

    public int VersionOverrideCount => _versionOverrides.Count;
    public int IdentityAliasCount => _aliasByPfn.Values.Concat(_aliasByName.Values).Distinct().Count();

    public void Dispose()
    {
        _http.Dispose();
    }
}

internal sealed class PackageOverrideData
{
    public List<PackageOverrideEntry>? PackageFamilyNameOverrides { get; set; }
    public List<PackageOverrideEntry>? PackageNameOverrides { get; set; }
    public List<PackageIdentityAlias>? PackageIdentityAliases { get; set; }
    public List<VersionOverrideEntry>? VersionOverrides { get; set; }
}

internal sealed class PackageOverrideEntry
{
    public string PackageFamilyName { get; set; } = "";
    public string PackageName { get; set; } = "";
    public string CatalogId { get; set; } = "";
    public string? ImageUrl { get; set; }
}

internal sealed class VersionOverrideEntry
{
    public string CatalogId { get; set; } = "";
    public string CatalogVersion { get; set; } = "";
    public string PackageVersion { get; set; } = "";
}
