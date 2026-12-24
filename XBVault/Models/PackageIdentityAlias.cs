#nullable enable
using System.Text.Json.Serialization;

namespace XBVault.Models;

/// <summary>
/// Maps a historical or alternate Xbox package identity (Name and/or PFN)
/// to a stable catalog item id so updates and migrations continue working
/// across package identity changes.
/// </summary>
public sealed class PackageIdentityAlias
{
    [JsonPropertyName("catalogId")]
    public string CatalogId { get; set; } = string.Empty;

    [JsonPropertyName("packageName")]
    public string? PackageName { get; set; }

    [JsonPropertyName("packageFamilyName")]
    public string? PackageFamilyName { get; set; }

    /// <summary>
    /// Marks whether this alias represents the identity currently shipped by
    /// the catalog artifact. Null when unspecified.
    /// </summary>
    [JsonPropertyName("current")]
    public bool? Current { get; set; }
}

/// <summary>
/// Optional current-identity expectation advertised by a catalog entry.
/// </summary>
public sealed class CatalogPackageIdentity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("publisher")]
    public string? Publisher { get; set; }
}

/// <summary>
/// Package identity parsed from an MSIX/APPX/Bundle manifest
/// (<c>&lt;Identity Name="..." Publisher="..." Version="..." /&gt;</c>).
/// </summary>
public sealed record PackageManifestIdentity(
    string Name,
    string? Publisher = null,
    string? Version = null);

/// <summary>
/// Outcome of resolving an installed Xbox package against the catalog,
/// preserving whether the match came from an identity alias.
/// </summary>
public readonly record struct CatalogMatchResult(
    CatalogItem Item,
    PackageIdentityAlias? MatchedAlias,
    bool IsAliasMatch)
{
    public bool IsLegacyIdentityAlias =>
        IsAliasMatch && MatchedAlias?.Current == false;
}
