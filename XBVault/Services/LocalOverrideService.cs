#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using XBVault.Models;

namespace XBVault.Services;

/// <summary>
/// Persists user-authored per-machine catalog overrides and identity aliases
/// to a local JSON file (<c>%APPDATA%/XBVault/local-overrides.json</c>).
/// Legacy <c>Overrides</c> entries (packageName → catalogId) stay fully
/// backward compatible while <c>PackageIdentityAliases</c> adds PFN + Name
/// alias support. Local overrides and aliases take priority over shipped ones.
/// </summary>
public sealed class LocalOverrideService : IDisposable
{
    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "XBVault");

    private static readonly string DefaultPath = Path.Combine(AppDataDir, "local-overrides.json");

    private readonly object _gate = new();
    private readonly Dictionary<string, string> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PackageIdentityAlias> _aliasByPfn = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PackageIdentityAlias> _aliasByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string CatalogId, string CatalogVersion), string> _versionOverrides = new();
    private readonly HashSet<string> _ambiguousAliasPfns = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ambiguousAliasNames = new(StringComparer.OrdinalIgnoreCase);
    private string _path;
    private bool _disposed;

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public LocalOverrideService() : this(DefaultPath) { }

    public LocalOverrideService(string path)
    {
        _path = path;
    }

    public int Count
    {
        get { lock (_gate) return _byName.Count; }
    }

    public int AliasCount
    {
        get
        {
            lock (_gate)
                return _aliasByPfn.Values.Concat(_aliasByName.Values).Distinct().Count();
        }
    }

    public int VersionOverrideCount
    {
        get { lock (_gate) return _versionOverrides.Count; }
    }

    public IReadOnlyList<LocalOverrideEntry> Entries
    {
        get
        {
            lock (_gate)
                return _byName
                    .Select(kv => new LocalOverrideEntry(kv.Key, kv.Value))
                    .OrderBy(e => e.PackageName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
        }
    }

    public IReadOnlyList<PackageIdentityAlias> Aliases
    {
        get
        {
            lock (_gate)
                return _aliasByPfn.Values
                    .Concat(_aliasByName.Values)
                    .Distinct()
                    .OrderBy(a => a.CatalogId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(a => a.PackageFamilyName ?? a.PackageName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList();
        }
    }

    public void Load()
    {
        lock (_gate)
        {
            ClearState();
            if (!File.Exists(_path))
            {
                Logger.Debug($"LocalOverrideService: no file at {_path}, starting empty");
                return;
            }

            try
            {
                var json = File.ReadAllText(_path);
                var doc = JsonSerializer.Deserialize<LocalOverrideFile>(json, _jsonOptions);
                foreach (var entry in doc?.Overrides ?? [])
                {
                    if (string.IsNullOrWhiteSpace(entry.PackageName) || string.IsNullOrWhiteSpace(entry.CatalogId))
                        continue;
                    _byName[entry.PackageName.Trim()] = entry.CatalogId.Trim();
                }

                foreach (var raw in doc?.PackageIdentityAliases ?? [])
                {
                    var normalized = NormalizeAlias(raw);
                    if (normalized is null) continue;

                    if (normalized.PackageFamilyName is not null)
                        RegisterAliasKey(_aliasByPfn, _ambiguousAliasPfns, normalized.PackageFamilyName, normalized, "PFN");

                    if (normalized.PackageName is not null)
                        RegisterAliasKey(_aliasByName, _ambiguousAliasNames, normalized.PackageName, normalized, "packageName");
                }

                foreach (var vo in doc?.VersionOverrides ?? [])
                {
                    var catalogId = vo.CatalogId?.Trim();
                    var catalogVersion = vo.CatalogVersion?.Trim();
                    var packageVersion = vo.PackageVersion?.Trim();
                    if (string.IsNullOrWhiteSpace(catalogId) ||
                        string.IsNullOrWhiteSpace(catalogVersion) ||
                        string.IsNullOrWhiteSpace(packageVersion))
                        continue;

                    _versionOverrides[(catalogId.ToLowerInvariant(), catalogVersion.ToLowerInvariant())] = packageVersion;
                }

                Logger.Debug($"LocalOverrideService: loaded {_byName.Count} override(s), {AliasCountLocked()} alias(es) and {_versionOverrides.Count} version override(s) from {_path}");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"LocalOverrideService: failed to parse {_path}, ignoring");
                ClearState();
            }
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var aliases = _aliasByPfn.Values
                    .Concat(_aliasByName.Values)
                    .Distinct()
                    .OrderBy(a => a.CatalogId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(a => a.PackageFamilyName ?? a.PackageName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var versionOverrides = _versionOverrides
                    .Select(kv => new LocalVersionOverrideEntry(kv.Key.CatalogId, kv.Key.CatalogVersion, kv.Value))
                    .OrderBy(v => v.CatalogId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(v => v.CatalogVersion, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var file = new LocalOverrideFile
                {
                    Overrides = _byName
                        .Select(kv => new LocalOverrideEntry(kv.Key, kv.Value))
                        .OrderBy(e => e.PackageName, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    PackageIdentityAliases = aliases.Count > 0 ? aliases : null,
                    VersionOverrides = versionOverrides.Count > 0 ? versionOverrides : null
                };
                File.WriteAllText(_path, JsonSerializer.Serialize(file, _jsonOptions));
                Logger.Debug($"LocalOverrideService: saved {_byName.Count} override(s), {aliases.Count} alias(es) and {versionOverrides.Count} version override(s) to {_path}");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"LocalOverrideService: failed to save to {_path}");
            }
        }
    }

    public bool TryGetCatalogIdByName(string name, out string? catalogId)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            catalogId = null;
            return false;
        }

        lock (_gate)
            return _byName.TryGetValue(name.Trim(), out catalogId);
    }

    public bool TryGetIdentityAlias(string? packageFamilyName, string? packageName, out PackageIdentityAlias? alias)
    {
        lock (_gate)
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
    }

    public bool TryGetPackageVersion(string? catalogId, string? catalogVersion, out string? packageVersion)
    {
        if (string.IsNullOrWhiteSpace(catalogId) || string.IsNullOrWhiteSpace(catalogVersion))
        {
            packageVersion = null;
            return false;
        }

        lock (_gate)
            return _versionOverrides.TryGetValue(
                (catalogId.Trim().ToLowerInvariant(), catalogVersion.Trim().ToLowerInvariant()),
                out packageVersion);
    }

    public void AddOrUpdateVersionOverride(string catalogId, string catalogVersion, string packageVersion)
    {
        if (string.IsNullOrWhiteSpace(catalogId) ||
            string.IsNullOrWhiteSpace(catalogVersion) ||
            string.IsNullOrWhiteSpace(packageVersion))
            return;

        var id = catalogId.Trim();
        var catVer = catalogVersion.Trim();
        var pkgVer = packageVersion.Trim();

        lock (_gate)
            _versionOverrides[(id.ToLowerInvariant(), catVer.ToLowerInvariant())] = pkgVer;

        Logger.Info($"LocalOverrideService: saved version override {id} (catalog v{catVer} → package v{pkgVer})");
        Save();
    }

    public void AddOrUpdate(string name, string catalogId)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(catalogId))
            return;

        var exists = false;
        lock (_gate)
        {
            exists = _byName.ContainsKey(name.Trim());
            _byName[name.Trim()] = catalogId.Trim();
        }

        if (exists)
            Logger.Info($"LocalOverrideService: updated {name.Trim()} → {catalogId.Trim()}");
        else
            Logger.Info($"LocalOverrideService: added {name.Trim()} → {catalogId.Trim()}");
        Save();
    }

    public void AddOrUpdateAlias(PackageIdentityAlias alias)
    {
        var normalized = NormalizeAlias(alias);
        if (normalized is null)
            return;

        lock (_gate)
        {
            if (normalized.PackageFamilyName is not null)
            {
                _ambiguousAliasPfns.Remove(normalized.PackageFamilyName);
                _aliasByPfn[normalized.PackageFamilyName] = normalized;
            }

            if (normalized.PackageName is not null)
            {
                _ambiguousAliasNames.Remove(normalized.PackageName);
                _aliasByName[normalized.PackageName] = normalized;
            }
        }

        Logger.Info($"LocalOverrideService: saved identity alias (name='{normalized.PackageName ?? ""}', pfn='{normalized.PackageFamilyName ?? ""}') → {normalized.CatalogId}");
        Save();
    }

    public bool Remove(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        bool removed;
        lock (_gate)
            removed = _byName.Remove(name.Trim());

        if (removed)
        {
            Logger.Info($"LocalOverrideService: removed {name.Trim()}");
            Save();
        }
        return removed;
    }

    public bool RemoveAlias(string? packageFamilyName, string? packageName)
    {
        var pfn = packageFamilyName?.Trim();
        var name = packageName?.Trim();
        if (string.IsNullOrWhiteSpace(pfn) && string.IsNullOrWhiteSpace(name))
            return false;

        var removed = false;
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(pfn))
            {
                removed |= _aliasByPfn.Remove(pfn);
                _ambiguousAliasPfns.Remove(pfn);
            }
            if (!string.IsNullOrWhiteSpace(name))
            {
                removed |= _aliasByName.Remove(name);
                _ambiguousAliasNames.Remove(name);
            }
        }

        if (removed)
        {
            Logger.Info($"LocalOverrideService: removed identity alias (name='{name ?? ""}', pfn='{pfn ?? ""}')");
            Save();
        }
        return removed;
    }

    private void ClearState()
    {
        _byName.Clear();
        _aliasByPfn.Clear();
        _aliasByName.Clear();
        _versionOverrides.Clear();
        _ambiguousAliasPfns.Clear();
        _ambiguousAliasNames.Clear();
    }

    private int AliasCountLocked() => _aliasByPfn.Values.Concat(_aliasByName.Values).Distinct().Count();

    private static PackageIdentityAlias? NormalizeAlias(PackageIdentityAlias raw)
    {
        var catalogId = raw.CatalogId?.Trim();
        var pfn = raw.PackageFamilyName?.Trim();
        var name = raw.PackageName?.Trim();
        if (string.IsNullOrWhiteSpace(catalogId) ||
            (string.IsNullOrWhiteSpace(pfn) && string.IsNullOrWhiteSpace(name)))
            return null;

        return new PackageIdentityAlias
        {
            CatalogId = catalogId,
            PackageFamilyName = string.IsNullOrWhiteSpace(pfn) ? null : pfn,
            PackageName = string.IsNullOrWhiteSpace(name) ? null : name,
            Current = raw.Current
        };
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
            Logger.Warn($"LocalOverrideService: rejecting duplicate identity alias {kind} '{key}' for '{alias.CatalogId}' (already ambiguous)");
            return;
        }

        if (map.TryGetValue(key, out var existing) &&
            !existing.CatalogId.Equals(alias.CatalogId, StringComparison.OrdinalIgnoreCase))
        {
            map.Remove(key);
            ambiguous.Add(key);
            Logger.Warn($"LocalOverrideService: rejecting ambiguous identity alias {kind} '{key}' claimed by both '{existing.CatalogId}' and '{alias.CatalogId}'");
            return;
        }

        map[key] = alias;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
    }

    private sealed class LocalOverrideFile
    {
        public List<LocalOverrideEntry> Overrides { get; set; } = [];

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<PackageIdentityAlias>? PackageIdentityAliases { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<LocalVersionOverrideEntry>? VersionOverrides { get; set; }
    }
}

public record LocalOverrideEntry(string PackageName, string CatalogId);
public record LocalVersionOverrideEntry(string CatalogId, string CatalogVersion, string PackageVersion);
