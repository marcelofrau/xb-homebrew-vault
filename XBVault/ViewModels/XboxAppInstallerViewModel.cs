#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XBVault.Helpers;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.ViewModels;

public enum XboxCompanionAppState
{
    NotConnected,
    Connecting,
    Checking,
    NotInstalled,
    UpdateAvailable,
    Installing,
    UpToDate,
    InstallFailed
}

/// <summary>
/// Shared controller for connecting to Xbox, checking whether XB Homebrew Vault
/// is installed on the console, automatically downloading/installing or updating
/// it with rich two-tier progress reporting, and launching it on the TV.
/// Used by both <see cref="SetupWizardViewModel"/> (first-time setup) and
/// <see cref="RelayOnboardingViewModel"/> (v2 → v3 upgrade).
/// </summary>
public partial class XboxAppInstallerViewModel : ObservableObject, IDisposable
{
    public const string UwpPackageName = "XBHomebrewVault.Uwp";
    public const string UwpPackageFamilyPrefix = "XBHomebrewVault.Uwp_";

    private static readonly HttpClient SharedMetaHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly IXboxAuthService _authService;
    private readonly IXboxPackageService _packageService;
    private readonly PackageInstallService _installService;
    private readonly Func<CancellationToken, Task<(string Url, string? FileName)>> _resolveLatestAsset;
    private readonly Func<CancellationToken, Task<string?>> _fetchLatestTag;

    private InstalledPackage? _detectedXboxApp;
    private CancellationTokenSource? _flowCts;

    public Action? StateChanged { get; set; }

    public XboxAppInstallerViewModel(
        IXboxAuthService authService,
        IXboxPackageService packageService,
        PackageInstallService installService,
        Func<CancellationToken, Task<(string Url, string? FileName)>>? resolveLatestAsset = null,
        Func<CancellationToken, Task<string?>>? fetchLatestTag = null)
    {
        _authService = authService ?? throw new ArgumentNullException(nameof(authService));
        _packageService = packageService ?? throw new ArgumentNullException(nameof(packageService));
        _installService = installService ?? throw new ArgumentNullException(nameof(installService));
        _resolveLatestAsset = resolveLatestAsset
            ?? (ct => UrlResolverService.ResolveAsync(AppUrls.UwpCompanionReleasesLatest, ct));
        _fetchLatestTag = fetchLatestTag ?? FetchLatestUwpReleaseTagAsync;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnecting))]
    [NotifyPropertyChangedFor(nameof(IsChecking))]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyPropertyChangedFor(nameof(IsSuccess))]
    [NotifyPropertyChangedFor(nameof(IsXboxNotConnected))]
    [NotifyPropertyChangedFor(nameof(ShowProgressPanel))]
    [NotifyPropertyChangedFor(nameof(ShowInstallAction))]
    [NotifyPropertyChangedFor(nameof(ShowLaunchAction))]
    [NotifyPropertyChangedFor(nameof(ShowInstallError))]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    private XboxCompanionAppState _state = XboxCompanionAppState.NotConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyPropertyChangedFor(nameof(IsSuccess))]
    [NotifyPropertyChangedFor(nameof(ShowProgressPanel))]
    [NotifyPropertyChangedFor(nameof(ShowInstallAction))]
    [NotifyPropertyChangedFor(nameof(ShowLaunchAction))]
    [NotifyPropertyChangedFor(nameof(ShowInstallError))]
    private bool _isInstalling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverallProgressText))]
    private double _overallProgress;

    [ObservableProperty]
    private double _fileProgress;

    [ObservableProperty]
    private bool _isFileProgressIndeterminate = true;

    [ObservableProperty]
    private string _currentFile = string.Empty;

    [ObservableProperty]
    private string _installStatusText = string.Empty;

    [ObservableProperty]
    private string _installedVersionText = string.Empty;

    [ObservableProperty]
    private string _latestVersionText = string.Empty;

    [ObservableProperty]
    private string _headline = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInstallError))]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _launchStatusMessage = string.Empty;

    public bool IsConnecting => State == XboxCompanionAppState.Connecting;
    public bool IsChecking => State == XboxCompanionAppState.Checking;
    public bool IsWorking => IsInstalling || State is XboxCompanionAppState.Connecting or XboxCompanionAppState.Checking or XboxCompanionAppState.Installing;
    public bool IsSuccess => !IsWorking && State == XboxCompanionAppState.UpToDate;
    public bool IsXboxNotConnected => State == XboxCompanionAppState.NotConnected;
    public bool ShowProgressPanel => IsWorking;

    public string OverallProgressText => $"{(int)Math.Round(Math.Clamp(OverallProgress, 0, 100))}%";

    public bool ShowInstallAction => !IsWorking && (
        State is XboxCompanionAppState.NotInstalled
            or XboxCompanionAppState.UpdateAvailable
            or XboxCompanionAppState.InstallFailed
        || (State == XboxCompanionAppState.NotConnected && _authService.IsConfigured));

    public bool ShowLaunchAction => !IsWorking
        && State is XboxCompanionAppState.UpToDate or XboxCompanionAppState.UpdateAvailable
        && _detectedXboxApp is not null;

    public bool ShowInstallError => !IsWorking
        && State is XboxCompanionAppState.InstallFailed or XboxCompanionAppState.NotConnected
        && !string.IsNullOrWhiteSpace(ErrorMessage);

    public string InstallButtonText => State switch
    {
        XboxCompanionAppState.NotConnected => Loc.T("RelayWizard.RetryConnectAndInstallBtn"),
        XboxCompanionAppState.UpdateAvailable => Loc.T("RelayWizard.UpdateXboxAppBtn"),
        XboxCompanionAppState.InstallFailed => Loc.T("RelayWizard.RetryInstallBtn"),
        _ => Loc.T("RelayWizard.InstallXboxAppBtn")
    };

    partial void OnStateChanged(XboxCompanionAppState value) => StateChanged?.Invoke();
    partial void OnIsInstallingChanged(bool value) => StateChanged?.Invoke();

    /// <summary>
    /// Runs the full wizard step flow: connects if needed, checks whether XB Homebrew Vault
    /// is installed on the Xbox, and (when <paramref name="autoInstall"/> is true) automatically
    /// downloads and installs/updates it if missing or outdated.
    /// </summary>
    public async Task StartFlowAsync(bool connectIfNeeded = true, bool autoInstall = true, CancellationToken externalCt = default)
    {
        if (IsWorking) return;

        CancelCurrentFlow();
        _flowCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        var ct = _flowCts.Token;

        ErrorMessage = string.Empty;
        LaunchStatusMessage = string.Empty;
        CurrentFile = string.Empty;

        try
        {
            if (!_authService.IsConnected)
            {
                EnsureAuthConfiguredFromSettings();
                if (connectIfNeeded && _authService.IsConfigured)
                {
                    var connected = await ConnectToXboxAsync(ct);
                    if (!connected) return;
                }
                else
                {
                    _detectedXboxApp = null;
                    State = XboxCompanionAppState.NotConnected;
                    Headline = Loc.T("RelayWizard.NotConnectedHeadline");
                    Description = Loc.T("RelayWizard.NotConnectedDesc");
                    return;
                }
            }

            await CheckStatusCoreAsync(ct);

            if (autoInstall && State is XboxCompanionAppState.NotInstalled or XboxCompanionAppState.UpdateAvailable)
            {
                await InstallOrUpdateCoreAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            IsInstalling = false;
            InstallStatusText = string.Empty;
            if (State is XboxCompanionAppState.Connecting or XboxCompanionAppState.Checking or XboxCompanionAppState.Installing)
            {
                State = _authService.IsConnected ? XboxCompanionAppState.NotInstalled : XboxCompanionAppState.NotConnected;
            }
        }
    }

    /// <summary>Checks status only without auto-installing (useful for manual checks and tests).</summary>
    public Task CheckStatusAsync(CancellationToken ct = default)
        => StartFlowAsync(connectIfNeeded: false, autoInstall: false, externalCt: ct);

    [RelayCommand]
    public async Task InstallOrUpdateAsync()
    {
        if (IsWorking) return;

        if (!_authService.IsConnected)
        {
            await StartFlowAsync(connectIfNeeded: true, autoInstall: true);
            return;
        }

        CancelCurrentFlow();
        _flowCts = new CancellationTokenSource();
        try
        {
            await InstallOrUpdateCoreAsync(_flowCts.Token);
        }
        catch (OperationCanceledException)
        {
            IsInstalling = false;
            InstallStatusText = string.Empty;
        }
    }

    [RelayCommand]
    public async Task LaunchXboxAppAsync()
    {
        if (_detectedXboxApp is null || !_authService.IsConnected) return;
        try
        {
            var relId = !string.IsNullOrWhiteSpace(_detectedXboxApp.PackageRelativeId)
                ? _detectedXboxApp.PackageRelativeId
                : $"{_detectedXboxApp.PackageFamilyName}!App";
            var (ok, err) = await _packageService.LaunchPackageAsync(_detectedXboxApp.FullName, relId);
            LaunchStatusMessage = ok
                ? Loc.T("RelayWizard.LaunchSuccess")
                : Loc.F("RelayWizard.LaunchFailed", err ?? "Unknown error");
        }
        catch (Exception ex)
        {
            LaunchStatusMessage = Loc.F("RelayWizard.LaunchFailed", ex.Message);
        }
    }

    public void CancelCurrentFlow()
    {
        try { _flowCts?.Cancel(); } catch { /* ignore */ }
        _flowCts?.Dispose();
        _flowCts = null;
    }

    private void EnsureAuthConfiguredFromSettings()
    {
        if (_authService.IsConfigured) return;
        var conn = SettingsService.Current.XboxConnection;
        if (!conn.IsConfigured) return;
        if (!CryptoService.TryDeobfuscate(conn.EncryptedPassword, out var password) || password is null) return;
        _authService.Configure(conn.BaseUrl, conn.Username, password);
    }

    private async Task<bool> ConnectToXboxAsync(CancellationToken ct)
    {
        State = XboxCompanionAppState.Connecting;
        Headline = Loc.T("RelayWizard.ConnectingHeadline");
        Description = Loc.T("RelayWizard.ConnectingDesc");
        OverallProgress = 5;
        FileProgress = 0;
        IsFileProgressIndeterminate = true;
        InstallStatusText = Loc.T("RelayWizard.ConnectingStatus");

        try
        {
            var result = await _authService.TestConnectionAsync(ct);
            if (result.IsCancelled || ct.IsCancellationRequested)
                throw new OperationCanceledException(ct);

            if (!result.Success)
            {
                _detectedXboxApp = null;
                State = XboxCompanionAppState.NotConnected;
                Headline = Loc.T("RelayWizard.ConnectionFailedHeadline");
                Description = Loc.T("RelayWizard.ConnectionFailedDesc");
                ErrorMessage = result.ErrorDetail ?? Loc.T("Connection.UnknownError");
                return false;
            }

            await _authService.FetchSmbPasswordAsync();
            _authService.MarkConnected();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warn($"XboxAppInstaller: connection failed: {ex.Message}");
            _detectedXboxApp = null;
            State = XboxCompanionAppState.NotConnected;
            Headline = Loc.T("RelayWizard.ConnectionFailedHeadline");
            Description = Loc.T("RelayWizard.ConnectionFailedDesc");
            ErrorMessage = ex.Message;
            return false;
        }
    }

    private async Task CheckStatusCoreAsync(CancellationToken ct)
    {
        State = XboxCompanionAppState.Checking;
        Headline = Loc.T("RelayWizard.CheckingHeadline");
        Description = Loc.T("RelayWizard.CheckingDesc");
        OverallProgress = 12;
        FileProgress = 0;
        IsFileProgressIndeterminate = true;
        InstallStatusText = Loc.T("RelayWizard.CheckingDesc");

        try
        {
            var packagesTask = _packageService.GetInstalledPackagesAsync();
            var latestTagTask = _fetchLatestTag(ct);
            await Task.WhenAll(packagesTask, latestTagTask);

            var packages = packagesTask.Result ?? [];
            var latestTag = latestTagTask.Result;
            LatestVersionText = string.IsNullOrWhiteSpace(latestTag) ? string.Empty : latestTag.TrimStart('v', 'V');

            _detectedXboxApp = FindInstalledXboxVault(packages);
            if (_detectedXboxApp is null)
            {
                InstalledVersionText = string.Empty;
                State = XboxCompanionAppState.NotInstalled;
                Headline = Loc.T("RelayWizard.NotInstalledHeadline");
                Description = string.IsNullOrEmpty(LatestVersionText)
                    ? Loc.T("RelayWizard.NotInstalledDesc")
                    : Loc.F("RelayWizard.NotInstalledDescWithVersion", LatestVersionText);
                return;
            }

            InstalledVersionText = _detectedXboxApp.Version ?? string.Empty;
            if (!string.IsNullOrEmpty(LatestVersionText)
                && VersionComparison.IsNewer(LatestVersionText, InstalledVersionText))
            {
                State = XboxCompanionAppState.UpdateAvailable;
                Headline = Loc.T("RelayWizard.UpdateAvailableHeadline");
                Description = Loc.F("RelayWizard.UpdateAvailableDesc", InstalledVersionText, LatestVersionText);
            }
            else
            {
                OverallProgress = 100;
                FileProgress = 100;
                IsFileProgressIndeterminate = false;
                State = XboxCompanionAppState.UpToDate;
                Headline = Loc.T("RelayWizard.AlreadyInstalledHeadline");
                Description = Loc.F("RelayWizard.AlreadyInstalledDesc", InstalledVersionText);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warn($"XboxAppInstaller: Xbox Vault status check failed: {ex.Message}");
            _detectedXboxApp = null;
            State = XboxCompanionAppState.NotInstalled;
            Headline = Loc.T("RelayWizard.NotInstalledHeadline");
            Description = Loc.T("RelayWizard.NotInstalledDesc");
        }
    }

    private async Task InstallOrUpdateCoreAsync(CancellationToken ct)
    {
        if (IsInstalling || !_authService.IsConnected) return;

        IsInstalling = true;
        State = XboxCompanionAppState.Installing;
        ErrorMessage = string.Empty;
        LaunchStatusMessage = string.Empty;
        Headline = Loc.T("RelayWizard.InstallingHeadline");
        Description = string.IsNullOrEmpty(LatestVersionText)
            ? Loc.T("RelayWizard.InstallingDesc")
            : Loc.F("RelayWizard.InstallingDescWithVersion", LatestVersionText);
        OverallProgress = 15;
        FileProgress = 0;
        IsFileProgressIndeterminate = true;
        CurrentFile = string.Empty;
        InstallStatusText = Loc.T("RelayWizard.InstallResolving");

        try
        {
            var (resolvedUrl, resolvedFileName) = await _resolveLatestAsset(ct);
            if (string.IsNullOrWhiteSpace(resolvedUrl))
            {
                State = XboxCompanionAppState.InstallFailed;
                Headline = Loc.T("RelayWizard.InstallFailedHeadline");
                Description = Loc.T("RelayWizard.InstallFailedDesc");
                ErrorMessage = Loc.T("RelayWizard.InstallResolveFailed");
                return;
            }

            if (!string.IsNullOrWhiteSpace(resolvedFileName))
                CurrentFile = resolvedFileName;

            var item = new CatalogItem
            {
                Id = "xb-homebrew-vault-uwp",
                Name = "XB Homebrew Vault (Xbox)",
                Version = LatestVersionText,
                DownloadUrl = resolvedUrl
            };

            var progress = new Progress<InstallProgressInfo>(p =>
            {
                OverallProgress = Math.Clamp(15.0 + (p.Total * 83.0), 15.0, 98.0);
                if (p.File > 0.0 && p.File < 1.0)
                {
                    IsFileProgressIndeterminate = false;
                    FileProgress = Math.Clamp(p.File * 100.0, 0.0, 100.0);
                }
                else
                {
                    IsFileProgressIndeterminate = true;
                }

                if (!string.IsNullOrWhiteSpace(p.CurrentFile))
                    CurrentFile = p.CurrentFile;
                if (!string.IsNullOrWhiteSpace(p.Status))
                    InstallStatusText = p.Status;
            });

            var result = await _installService.DownloadAndInstallAsync(item, resolvedUrl, progress, ct);
            if (!result.Success)
            {
                State = XboxCompanionAppState.InstallFailed;
                Headline = Loc.T("RelayWizard.InstallFailedHeadline");
                Description = Loc.T("RelayWizard.InstallFailedDesc");
                ErrorMessage = result.Message ?? Loc.T("RelayWizard.InstallGenericError");
                return;
            }

            OverallProgress = 100;
            FileProgress = 100;
            IsFileProgressIndeterminate = false;
            InstallStatusText = Loc.T("RelayWizard.InstallComplete");

            var packages = await _packageService.GetInstalledPackagesAsync();
            _detectedXboxApp = FindInstalledXboxVault(packages);
            InstalledVersionText = _detectedXboxApp?.Version ?? LatestVersionText;
            State = XboxCompanionAppState.UpToDate;
            Headline = Loc.T("RelayWizard.InstallSuccessHeadline");
            Description = Loc.T("RelayWizard.InstallSuccessDesc");
        }
        catch (OperationCanceledException)
        {
            InstallStatusText = string.Empty;
            throw;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "XboxAppInstaller: failed installing XB Homebrew Vault on Xbox");
            State = XboxCompanionAppState.InstallFailed;
            Headline = Loc.T("RelayWizard.InstallFailedHeadline");
            Description = Loc.T("RelayWizard.InstallFailedDesc");
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsInstalling = false;
        }
    }

    internal static InstalledPackage? FindInstalledXboxVault(IEnumerable<InstalledPackage> packages)
    {
        return packages.FirstOrDefault(p =>
            (!string.IsNullOrWhiteSpace(p.FullName)
                && p.FullName.StartsWith(UwpPackageFamilyPrefix, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(p.PackageFamilyName)
                && (p.PackageFamilyName.Equals(UwpPackageName, StringComparison.OrdinalIgnoreCase)
                    || p.PackageFamilyName.StartsWith(UwpPackageFamilyPrefix, StringComparison.OrdinalIgnoreCase)))
            || (!string.IsNullOrWhiteSpace(p.Name)
                && p.Name.Equals(UwpPackageName, StringComparison.OrdinalIgnoreCase)));
    }

    internal static async Task<string?> FetchLatestUwpReleaseTagAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, AppUrls.UwpCompanionReleaseApiLatest);
            req.Headers.UserAgent.ParseAdd("XBVault/3.0");
            using var resp = await SharedMetaHttp.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct);
            return ParseLatestVersionFromReleaseJson(json);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Extracts the most precise release version from a GitHub release JSON payload.
    /// Prefers a 4-part version embedded in a main package asset name (e.g.
    /// <c>XBHomebrewVault-UWP_1.0.0.36_x64.zip</c> → <c>1.0.0.36</c>) over a 3-part
    /// tag (<c>v1.0.0</c>) so Xbox 4-part manifest versions compare accurately.
    /// </summary>
    internal static string? ParseLatestVersionFromReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string? tagVersion = null;
            if (root.TryGetProperty("tag_name", out var tag) && tag.ValueKind == JsonValueKind.String)
                tagVersion = tag.GetString()?.Trim().TrimStart('v', 'V');

            string? bestAssetVersion = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (!asset.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String)
                        continue;
                    var name = nameProp.GetString();
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    if (name.Contains("symbols", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("debug", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var match = FourPartAssetVersionRegex().Match(name);
                    if (!match.Success)
                        continue;

                    var candidate = match.Groups[1].Value;
                    if (bestAssetVersion is null || VersionComparison.IsNewer(candidate, bestAssetVersion))
                        bestAssetVersion = candidate;
                }
            }

            if (!string.IsNullOrEmpty(bestAssetVersion))
            {
                if (string.IsNullOrEmpty(tagVersion)
                    || VersionComparison.IsAtLeast(bestAssetVersion, tagVersion))
                    return bestAssetVersion;
            }

            return tagVersion;
        }
        catch
        {
            return null;
        }
    }

    [GeneratedRegex(@"_(\d+\.\d+\.\d+\.\d+)(?:[._\-]|$)")]
    private static partial Regex FourPartAssetVersionRegex();

    public void Dispose()
    {
        CancelCurrentFlow();
        GC.SuppressFinalize(this);
    }
}
