#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using XBVault.Helpers;

namespace XBVault.Models;

public partial class CatalogItem : ObservableObject
{
    public string Id { get; set; } = string.Empty;
    public string? AppId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string? ReleaseDate { get; set; }
    public string? FirstReleaseDate { get; set; }
    public string? Developer { get; set; }
    public string? UwpPortBy { get; set; }
    public string? MaintainedBy { get; set; }
    public string? DownloadUrl { get; set; }
    public string? SourceUrl { get; set; }
    public string? ImageUrl { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Compatibility { get; set; } = string.Empty;
    public List<string> Requirements { get; set; } = [];
    public List<string> Features { get; set; } = [];
    public bool IsExperimental { get; set; }

    // New fields from JSON API
    public string? Url { get; set; }
    public string? SourceCodeUrl { get; set; }
    public string? SetupGuideUrl { get; set; }
    public string? TutorialUrl { get; set; }
    public string? ReleaseNotesUrl { get; set; }
    public List<Contributor> Contributors { get; set; } = [];
    public List<DownloadAsset> Downloads { get; set; } = [];
    public CatalogPackageIdentity? PackageIdentity { get; set; }

    // Computed properties for UI visibility
    [JsonIgnore]
    public bool HasKnownVersion => VersionComparison.TryParse(Version, out _);

    /// <summary>
    /// Display form: the raw catalog string when it parses ("1.2.3"), otherwise
    /// an explicit unknown state. "latest" or a date must never look like a
    /// version that simply has no update.
    /// </summary>
    [JsonIgnore]
    public string VersionDisplay => HasKnownVersion ? $"v{Version}" : Loc.T("CatalogItem.VersionUnknown");

    [JsonIgnore]
    public bool IsXbVaultCompanion =>
        Id.Equals("xb-homebrew-vault", StringComparison.OrdinalIgnoreCase)
        || (AppId?.Equals("xbHomebrewVault", StringComparison.OrdinalIgnoreCase) ?? false);

    [JsonIgnore]
    public bool IsWindowsTool => !IsXbVaultCompanion
                              && ((DownloadUrl?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ?? false)
                                  || Downloads.Any(d => d.Url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)));

    [JsonIgnore]
    public bool HasContributors => Contributors.Count > 0;

    [JsonIgnore]
    public bool HasLinks => !string.IsNullOrEmpty(SetupGuideUrl)
                         || !string.IsNullOrEmpty(TutorialUrl)
                         || !string.IsNullOrEmpty(ReleaseNotesUrl)
                         || !string.IsNullOrEmpty(SourceCodeUrl)
                         || !string.IsNullOrEmpty(Url);

    [JsonIgnore]
    public bool HasMultipleDownloads => !IsXbVaultCompanion && Downloads.Count > 1;

    [JsonIgnore]
    public DownloadAsset? MainDownload => Downloads.FirstOrDefault(d => d.DownloadType == DownloadType.MainPackage)
                                       ?? Downloads.FirstOrDefault();

    [JsonIgnore]
    public List<DownloadAsset> DependencyDownloads => Downloads
        .Where(d => d.DownloadType == DownloadType.Dependency)
        .ToList();

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(IsThumbnailLoading))]
    private Bitmap? _thumbnail;

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isSelected;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(ShowBadge))]
    [NotifyPropertyChangedFor(nameof(BadgeText))]
    [NotifyPropertyChangedFor(nameof(BadgeBrush))]
    private bool _isInstalledOnXbox;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(ShowBadge))]
    [NotifyPropertyChangedFor(nameof(BadgeText))]
    [NotifyPropertyChangedFor(nameof(BadgeBrush))]
    private bool _isOutdatedOnXbox;

    // Matched from the connected Xbox during the badge refresh; drives the
    // reinstall/uninstall actions on the browse item detail.
    [ObservableProperty]
    [property: JsonIgnore]
    private InstalledPackage? _matchedInstalledPackage;

    [JsonIgnore]
    public bool IsThumbnailLoading => Thumbnail is null;

    [JsonIgnore]
    public bool IsNewRelease
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ReleaseDate))
                return false;
            if (!DateTime.TryParse(ReleaseDate, out var dt))
                return false;
            if (dt <= DateTime.UtcNow.AddDays(-30))
                return false;
            // NEW if firstReleaseDate is within 30 days (item is new to catalog)
            if (string.IsNullOrWhiteSpace(FirstReleaseDate))
                return false;
            if (!DateTime.TryParse(FirstReleaseDate, out var first))
                return false;
            return first > DateTime.UtcNow.AddDays(-30);
        }
    }

    [JsonIgnore]
    public bool IsUpdate
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ReleaseDate))
                return false;
            if (!DateTime.TryParse(ReleaseDate, out var dt))
                return false;
            if (dt <= DateTime.UtcNow.AddDays(-30))
                return false;
            // UPDATE if firstReleaseDate is old (>30d) but releaseDate is recent
            if (string.IsNullOrWhiteSpace(FirstReleaseDate))
                return false;
            if (!DateTime.TryParse(FirstReleaseDate, out var first))
                return false;
            return first <= DateTime.UtcNow.AddDays(-30);
        }
    }

    [JsonIgnore]
    public bool ShowBadge
    {
        get
        {
            if (IsInstalledOnXbox && IsOutdatedOnXbox) return true;
            if (IsInstalledOnXbox && !IsOutdatedOnXbox) return true;
            return IsNewRelease || IsUpdate;
        }
    }

    [JsonIgnore]
    public string BadgeText
    {
        get
        {
            if (IsInstalledOnXbox && IsOutdatedOnXbox) return Loc.T("CatalogItem.BadgeUpdateAvailable");
            if (IsInstalledOnXbox && !IsOutdatedOnXbox) return Loc.T("CatalogItem.BadgeUpdated");
            return IsNewRelease ? Loc.T("CatalogItem.BadgeNew") : Loc.T("CatalogItem.BadgeRecentlyUpdated");
        }
    }

    [JsonIgnore]
    public IBrush BadgeBrush
    {
        get
        {
            if (IsInstalledOnXbox && IsOutdatedOnXbox)
                return new SolidColorBrush(Color.Parse("#CC3333"));
            if (IsInstalledOnXbox && !IsOutdatedOnXbox)
                return new SolidColorBrush(Color.Parse("#2ECC71"));
            return IsNewRelease
                ? new SolidColorBrush(Color.Parse("#2ECC71"))
                : new SolidColorBrush(Color.Parse("#3498DB"));
        }
    }
}
