#nullable enable
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media.Imaging;

namespace XBVault.Models;

public class VersionToStringConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return reader.GetString();

        if (reader.TokenType == JsonTokenType.Null)
            return null;

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            var major = root.TryGetProperty("Major", out var m) ? m.GetInt32() : 0;
            var minor = root.TryGetProperty("Minor", out var n) ? n.GetInt32() : 0;
            var build = root.TryGetProperty("Build", out var b) ? b.GetInt32() : 0;
            var rev = root.TryGetProperty("Revision", out var r) ? r.GetInt32() : 0;
            return $"{major}.{minor}.{build}.{rev}";
        }

        return reader.GetString();
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value);
    }
}

public class InstalledPackage : INotifyPropertyChanged
{
    /// <summary>Windows.ApplicationModel.PackageOrigin values returned by Xbox Device Portal.</summary>
    public const int OriginUnknown = 0;
    public const int OriginUnsigned = 1;
    public const int OriginInbox = 2;
    public const int OriginStore = 3;
    public const int OriginDeveloperUnsigned = 4;
    public const int OriginDeveloperSigned = 5;
    public const int OriginLineOfBusiness = 6;

    private bool _isUninstalling;
    private bool _isRunning;
    private bool _isOutdated;
    private bool _isAutostart;
    private bool _ignoreUpdateAlerts;
    private bool _isLegacyIdentity;
    private string? _matchedCatalogId;

    [JsonPropertyName("Name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("PackageFullName")]
    public string FullName { get; set; } = string.Empty;

    [JsonPropertyName("PackageDisplayName")]
    public string? DisplayName { get; set; }

    [JsonConverter(typeof(VersionToStringConverter))]
    public string? Version { get; set; }

    public string? Publisher { get; set; }

    public bool CanUninstall { get; set; }

    [JsonPropertyName("PackageOrigin")]
    public int Origin { get; set; }

    [JsonPropertyName("PackageFamilyName")]
    public string? PackageFamilyName { get; set; }

    [JsonPropertyName("PackageRelativeId")]
    public string? PackageRelativeId { get; set; }

    [JsonIgnore]
    public string? DisplayPublisher
    {
        get
        {
            if (string.IsNullOrEmpty(Publisher)) return null;
            var p = Publisher;
            var idx = p.LastIndexOf("CN=", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
                p = p[(idx + 3)..];
            idx = p.IndexOf(',', StringComparison.Ordinal);
            if (idx >= 0)
                p = p[..idx];
            return p.Trim();
        }
    }

    [JsonIgnore]
    public bool ShowPackageId =>
        !string.IsNullOrEmpty(Name) && !string.IsNullOrEmpty(DisplayName) &&
        !Name.Equals(DisplayName, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsSystemOrStoreOrigin => Origin is OriginInbox or OriginStore;

    [JsonIgnore]
    public bool IsDeveloperOrigin => Origin is OriginDeveloperUnsigned or OriginDeveloperSigned;

    [JsonIgnore]
    public bool IsMicrosoftPublisher =>
        !string.IsNullOrEmpty(Publisher) &&
        Publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string DisplayOrigin
    {
        get => Origin switch
        {
            OriginUnknown => Loc.T("InstalledPackage.OriginUnknown"),
            OriginUnsigned => Loc.T("InstalledPackage.OriginUnsigned"),
            OriginInbox => Loc.T("InstalledPackage.OriginSystem"),
            OriginStore => Loc.T("InstalledPackage.OriginStore"),
            OriginDeveloperUnsigned => Loc.T("InstalledPackage.OriginDeveloperUnsigned"),
            OriginDeveloperSigned => Loc.T("InstalledPackage.OriginDeveloper"),
            OriginLineOfBusiness => Loc.T("InstalledPackage.OriginLineOfBusiness"),
            _ => Loc.F("InstalledPackage.OriginOther", Origin)
        };
    }

    [JsonIgnore]
    public string? RawJson { get; set; }

    [JsonIgnore]
    public bool IsUninstalling
    {
        get => _isUninstalling;
        set
        {
            if (_isUninstalling == value) return;
            _isUninstalling = value;
            OnPropertyChanged();
        }
    }

    [JsonIgnore]
    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (_isRunning == value) return;
            _isRunning = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateLabel));
        }
    }

    [JsonIgnore]
    public bool IsOutdated
    {
        get => _isOutdated;
        set
        {
            if (_isOutdated == value) return;
            _isOutdated = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NeedsMigration));
            OnPropertyChanged(nameof(UpdateMenuLabel));
        }
    }

    [JsonIgnore]
    public bool IsLegacyIdentity
    {
        get => _isLegacyIdentity;
        set
        {
            if (_isLegacyIdentity == value) return;
            _isLegacyIdentity = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NeedsMigration));
            OnPropertyChanged(nameof(UpdateMenuLabel));
        }
    }

    [JsonIgnore]
    public string? MatchedCatalogId
    {
        get => _matchedCatalogId;
        set
        {
            if (_matchedCatalogId == value) return;
            _matchedCatalogId = value;
            OnPropertyChanged();
        }
    }

    [JsonIgnore]
    public bool NeedsMigration => IsOutdated && IsLegacyIdentity;

    [JsonIgnore]
    public string UpdateMenuLabel => NeedsMigration ? Loc.T("InstalledPackage.UpdateAndMigrateData") : Loc.T("InstalledPackage.Update");

    [JsonIgnore]
    public bool IsAutostart
    {
        get => _isAutostart;
        set
        {
            if (_isAutostart == value) return;
            _isAutostart = value;
            OnPropertyChanged();
        }
    }

    [JsonIgnore]
    public string StateLabel => IsRunning ? Loc.T("InstalledPackage.StateRunning") : Loc.T("InstalledPackage.StateNotRunning");

    [JsonIgnore]
    public bool IgnoreUpdateAlerts
    {
        get => _ignoreUpdateAlerts;
        set
        {
            if (_ignoreUpdateAlerts == value) return;
            _ignoreUpdateAlerts = value;
            OnPropertyChanged();
        }
    }

    [JsonIgnore]
    public Bitmap? BannerImage { get; set; }

    [JsonIgnore]
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }
    private bool _isSelected;

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
