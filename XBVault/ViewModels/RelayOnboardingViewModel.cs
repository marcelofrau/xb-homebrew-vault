#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XBVault.Helpers;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.ViewModels;

/// <summary>
/// One-time v3.0.0 onboarding wizard shared by Desktop and Android (v2 → v3 upgrade
/// and Settings → Guide). Explains Relay Mode, surfaces desktop startup convenience,
/// and automatically installs or updates XB Homebrew Vault on the connected Xbox
/// with rich progress feedback.
/// </summary>
public partial class RelayOnboardingViewModel : ObservableObject, IDisposable
{
    public const string UwpPackageName = XboxAppInstallerViewModel.UwpPackageName;
    public const string UwpPackageFamilyPrefix = XboxAppInstallerViewModel.UwpPackageFamilyPrefix;

    private readonly CompanionRelayService? _relayService;
    private readonly Func<bool> _isFirewallBlocked;
    private readonly Func<bool> _readLoginStartup;
    private readonly Action<bool> _writeLoginStartup;
    private readonly Action _saveSettings;
    private readonly bool _autoInstallOnStepEnter;
    private bool _appliedLoginStartup;
    private bool _appliedStartInTray;

    public XboxAppInstallerViewModel Installer { get; }

    public RelayOnboardingViewModel(
        IXboxAuthService authService,
        IXboxPackageService packageService,
        PackageInstallService installService,
        CompanionRelayService? relayService = null,
        bool? isDesktop = null,
        Func<CancellationToken, Task<(string Url, string? FileName)>>? resolveLatestAsset = null,
        Func<CancellationToken, Task<string?>>? fetchLatestTag = null,
        Func<bool>? isFirewallBlocked = null,
        Func<bool>? readLoginStartup = null,
        Action<bool>? writeLoginStartup = null,
        Action? saveSettings = null,
        int initialStep = 0,
        bool autoInstallOnStepEnter = true)
    {
        Installer = new XboxAppInstallerViewModel(
            authService,
            packageService,
            installService,
            resolveLatestAsset,
            fetchLatestTag);
        Installer.PropertyChanged += OnInstallerPropertyChanged;

        _relayService = relayService;
        IsDesktopPlatform = isDesktop ?? !OperatingSystem.IsAndroid();
        _currentStep = Math.Clamp(initialStep, 0, 2);
        _autoInstallOnStepEnter = autoInstallOnStepEnter;

        _isFirewallBlocked = isFirewallBlocked
            ?? (() => OperatingSystem.IsWindows()
                && _relayService is { IsRunning: true }
                && WindowsRelayFirewall.HasExplicitBlock(_relayService.BoundPort, udpDiscovery: true));
        _readLoginStartup = readLoginStartup ?? TryReadDesktopLoginStartup;
        _writeLoginStartup = writeLoginStartup ?? TryWriteDesktopLoginStartup;
        _saveSettings = saveSettings ?? SettingsService.Save;

        if (IsDesktopPlatform)
        {
            _appliedLoginStartup = _readLoginStartup();
            _appliedStartInTray = SettingsService.Current.StartDesktopInTray;
            _startAtLogin = _appliedLoginStartup;
            _startInTray = _appliedStartInTray;
        }

        RefreshRelayLiveInfo();
    }

    public Action? CloseAction { get; set; }
    public Action? DesktopStartupSettingsChanged { get; set; }

    public bool IsDesktopPlatform { get; }
    public bool IsMobilePlatform => !IsDesktopPlatform;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcomeStep))]
    [NotifyPropertyChangedFor(nameof(IsRelayStep))]
    [NotifyPropertyChangedFor(nameof(IsInstallStep))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    private int _currentStep;

    public bool IsWelcomeStep => CurrentStep == 0;
    public bool IsRelayStep => CurrentStep == 1;
    public bool IsInstallStep => CurrentStep == 2;
    public bool CanGoBack => CurrentStep > 0 && !Installer.IsWorking;
    public bool CanGoNext => CurrentStep < 2 && !Installer.IsWorking;
    public bool CanFinish => !Installer.IsWorking;

    [ObservableProperty]
    private bool _startAtLogin;

    [ObservableProperty]
    private bool _startInTray;

    [ObservableProperty]
    private bool _isRelayRunning;

    [ObservableProperty]
    private bool _isRelayPaired;

    [ObservableProperty]
    private string _relayStatusBanner = string.Empty;

    [ObservableProperty]
    private bool _isFirewallWarningVisible;

    [ObservableProperty]
    private bool _wasCompleted;

    // Forwarding properties for Installer so existing bindings & tests work seamlessly
    public XboxCompanionAppState XboxAppState => Installer.State;
    public bool IsCheckingXboxApp => Installer.IsChecking;
    public bool IsXboxNotConnected => Installer.IsXboxNotConnected;
    public bool IsWorking => Installer.IsWorking;
    public bool IsInstalling => Installer.IsInstalling;
    public bool IsSuccess => Installer.IsSuccess;
    public bool ShowProgressPanel => Installer.ShowProgressPanel;
    public bool ShowInstallAction => Installer.ShowInstallAction;
    public bool ShowLaunchAction => Installer.ShowLaunchAction;
    public bool ShowInstallError => Installer.ShowInstallError;
    public string InstallButtonText => Installer.InstallButtonText;
    public string InstalledVersionText => Installer.InstalledVersionText;
    public string LatestVersionText => Installer.LatestVersionText;
    public string XboxAppHeadline => Installer.Headline;
    public string XboxAppDescription => Installer.Description;
    public double InstallProgress => Installer.OverallProgress;
    public string OverallProgressText => Installer.OverallProgressText;
    public double FileProgress => Installer.FileProgress;
    public bool IsFileProgressIndeterminate => Installer.IsFileProgressIndeterminate;
    public string CurrentFile => Installer.CurrentFile;
    public string InstallStatusText => Installer.InstallStatusText;
    public string ErrorMessage => Installer.ErrorMessage;
    public string LaunchStatusMessage => Installer.LaunchStatusMessage;

    private void OnInstallerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(XboxAppInstallerViewModel.State):
                OnPropertyChanged(nameof(XboxAppState));
                OnPropertyChanged(nameof(IsCheckingXboxApp));
                OnPropertyChanged(nameof(IsXboxNotConnected));
                OnPropertyChanged(nameof(IsWorking));
                OnPropertyChanged(nameof(IsSuccess));
                OnPropertyChanged(nameof(ShowProgressPanel));
                OnPropertyChanged(nameof(ShowInstallAction));
                OnPropertyChanged(nameof(ShowLaunchAction));
                OnPropertyChanged(nameof(ShowInstallError));
                OnPropertyChanged(nameof(InstallButtonText));
                OnPropertyChanged(nameof(CanGoBack));
                OnPropertyChanged(nameof(CanGoNext));
                OnPropertyChanged(nameof(CanFinish));
                break;
            case nameof(XboxAppInstallerViewModel.IsInstalling):
                OnPropertyChanged(nameof(IsInstalling));
                OnPropertyChanged(nameof(IsWorking));
                OnPropertyChanged(nameof(IsSuccess));
                OnPropertyChanged(nameof(ShowProgressPanel));
                OnPropertyChanged(nameof(ShowInstallAction));
                OnPropertyChanged(nameof(ShowLaunchAction));
                OnPropertyChanged(nameof(ShowInstallError));
                OnPropertyChanged(nameof(CanGoBack));
                OnPropertyChanged(nameof(CanGoNext));
                OnPropertyChanged(nameof(CanFinish));
                if (!Installer.IsInstalling)
                    RefreshRelayLiveInfo();
                break;
            case nameof(XboxAppInstallerViewModel.OverallProgress):
                OnPropertyChanged(nameof(InstallProgress));
                OnPropertyChanged(nameof(OverallProgressText));
                break;
            case nameof(XboxAppInstallerViewModel.FileProgress):
                OnPropertyChanged(nameof(FileProgress));
                break;
            case nameof(XboxAppInstallerViewModel.IsFileProgressIndeterminate):
                OnPropertyChanged(nameof(IsFileProgressIndeterminate));
                break;
            case nameof(XboxAppInstallerViewModel.CurrentFile):
                OnPropertyChanged(nameof(CurrentFile));
                break;
            case nameof(XboxAppInstallerViewModel.InstallStatusText):
                OnPropertyChanged(nameof(InstallStatusText));
                break;
            case nameof(XboxAppInstallerViewModel.InstalledVersionText):
                OnPropertyChanged(nameof(InstalledVersionText));
                break;
            case nameof(XboxAppInstallerViewModel.LatestVersionText):
                OnPropertyChanged(nameof(LatestVersionText));
                break;
            case nameof(XboxAppInstallerViewModel.Headline):
                OnPropertyChanged(nameof(XboxAppHeadline));
                break;
            case nameof(XboxAppInstallerViewModel.Description):
                OnPropertyChanged(nameof(XboxAppDescription));
                break;
            case nameof(XboxAppInstallerViewModel.ErrorMessage):
                OnPropertyChanged(nameof(ErrorMessage));
                OnPropertyChanged(nameof(ShowInstallError));
                break;
            case nameof(XboxAppInstallerViewModel.LaunchStatusMessage):
                OnPropertyChanged(nameof(LaunchStatusMessage));
                break;
        }
    }

    public void RefreshRelayLiveInfo()
    {
        IsRelayRunning = _relayService?.IsRunning == true;
        IsRelayPaired = _relayService?.XboxPaired == true;
        RelayStatusBanner = IsRelayPaired
            ? Loc.T("RelayWizard.RelayPairedBanner")
            : IsRelayRunning
                ? Loc.T("RelayWizard.RelayReadyBanner")
                : Loc.T("RelayWizard.RelayWaitingBanner");
        IsFirewallWarningVisible = IsDesktopPlatform && _isFirewallBlocked();
    }

    /// <summary>Checks status only without auto-installing.</summary>
    public async Task CheckXboxVaultStatusAsync(CancellationToken ct = default)
    {
        RefreshRelayLiveInfo();
        await Installer.CheckStatusAsync(ct);
    }

    /// <summary>Runs the default Step 2 flow: checks Xbox and auto-installs/updates XB Homebrew Vault.</summary>
    public async Task EnterInstallStepAsync(CancellationToken ct = default)
    {
        RefreshRelayLiveInfo();
        await Installer.StartFlowAsync(connectIfNeeded: true, autoInstall: _autoInstallOnStepEnter, externalCt: ct);
    }

    internal static InstalledPackage? FindInstalledXboxVault(IEnumerable<InstalledPackage> packages)
        => XboxAppInstallerViewModel.FindInstalledXboxVault(packages);

    internal static string? ParseLatestVersionFromReleaseJson(string json)
        => XboxAppInstallerViewModel.ParseLatestVersionFromReleaseJson(json);

    [RelayCommand]
    private async Task GoNextAsync()
    {
        if (!CanGoNext) return;
        if (CurrentStep == 1)
            ApplyDesktopPreferencesIfChanged();

        CurrentStep++;
        if (CurrentStep == 2)
            await EnterInstallStepAsync();
    }

    [RelayCommand]
    private void GoBack()
    {
        if (!CanGoBack) return;
        CurrentStep--;
    }

    [RelayCommand]
    private Task InstallOrUpdateAsync() => Installer.InstallOrUpdateAsync();

    [RelayCommand]
    private Task LaunchXboxAppAsync() => Installer.LaunchXboxAppAsync();

    [RelayCommand]
    private static void OpenGuideUrl() => PlatformHelper.OpenUrl(AppUrls.RelayGuide);

    [RelayCommand]
    private static void OpenFirewallSettings()
    {
        if (OperatingSystem.IsWindows())
            WindowsRelayFirewall.OpenSettings();
    }

    public void Dispose()
    {
        Installer.PropertyChanged -= OnInstallerPropertyChanged;
        Installer.Dispose();
        GC.SuppressFinalize(this);
    }

    [RelayCommand]
    private void Finish()
    {
        if (Installer.IsWorking) return;
        ApplyDesktopPreferencesIfChanged();
        MarkOnboardingSeen();
        WasCompleted = true;
        CloseAction?.Invoke();
    }

    [RelayCommand]
    private void Skip()
    {
        Installer.CancelCurrentFlow();
        MarkOnboardingSeen();
        CloseAction?.Invoke();
    }

    private void MarkOnboardingSeen()
    {
        if (!SettingsService.Current.RelayOnboardingCompleted)
        {
            SettingsService.Current.RelayOnboardingCompleted = true;
            _saveSettings();
        }
    }

    private void ApplyDesktopPreferencesIfChanged()
    {
        if (!IsDesktopPlatform) return;

        var changed = false;
        if (StartAtLogin != _appliedLoginStartup)
        {
            _writeLoginStartup(StartAtLogin);
            _appliedLoginStartup = StartAtLogin;
            if (StartAtLogin)
                SettingsService.Current.AutoConnect = true;
            changed = true;
        }
        if (StartInTray != _appliedStartInTray)
        {
            SettingsService.Current.StartDesktopInTray = StartInTray;
            _appliedStartInTray = StartInTray;
            changed = true;
        }

        if (changed)
        {
            _saveSettings();
            DesktopStartupSettingsChanged?.Invoke();
        }
    }

    private static bool TryReadDesktopLoginStartup()
    {
        try { return DesktopLoginStartup.IsRegistered(); }
        catch { return false; }
    }

    private static void TryWriteDesktopLoginStartup(bool enabled)
    {
        try { DesktopLoginStartup.SetRegistered(enabled); }
        catch (Exception ex) { Logger.Warn($"RelayOnboarding: could not update login startup: {ex.Message}"); }
    }
}
