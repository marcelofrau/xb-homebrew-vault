#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XBVault.Helpers;
using XBVault.Localization;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.ViewModels;

public partial class SetupWizardViewModel : ObservableObject, IDisposable
{
    public const int MaxStepIndex = 4;

    private readonly IXboxAuthService _authService;
    private readonly bool _canCancel = true;
    private readonly bool _autoInstallXboxApp;
    private readonly Func<bool> _isFirewallBlocked;
    private readonly Func<bool> _readLoginStartup;
    private readonly Action<bool> _writeLoginStartup;
    private readonly Action _saveSettings;
    private bool _appliedLoginStartup;
    private bool _appliedStartInTray;

    public Action? CloseAction { get; set; }
    public Action? SettingsChanged { get; set; }

    public XboxAppInstallerViewModel? Installer { get; }
    public bool HasXboxInstaller => Installer is not null;

    public SetupWizardViewModel(
        IXboxAuthService authService,
        IXboxPackageService? packageService = null,
        PackageInstallService? installService = null,
        bool? isDesktop = null,
        Func<bool>? isFirewallBlocked = null,
        Func<bool>? readLoginStartup = null,
        Action<bool>? writeLoginStartup = null,
        Action? saveSettings = null,
        Func<CancellationToken, Task<(string Url, string? FileName)>>? resolveLatestAsset = null,
        Func<CancellationToken, Task<string?>>? fetchLatestTag = null,
        bool autoInstallXboxApp = true)
    {
        _authService = authService;
        _autoInstallXboxApp = autoInstallXboxApp;
        IsDesktopPlatform = isDesktop ?? !OperatingSystem.IsAndroid();
        _isFirewallBlocked = isFirewallBlocked ?? TryCheckFirewallBlocked;
        _readLoginStartup = readLoginStartup ?? TryReadDesktopLoginStartup;
        _writeLoginStartup = writeLoginStartup ?? TryWriteDesktopLoginStartup;
        _saveSettings = saveSettings ?? SettingsService.Save;
        var localization = LocalizationService.Instance;
        Languages = localization.AvailableLanguages;
        _selectedLanguage = Languages.FirstOrDefault(language => language.Code == localization.CurrentLanguageCode);

        if (IsDesktopPlatform)
        {
            _appliedLoginStartup = _readLoginStartup();
            _appliedStartInTray = SettingsService.Current.StartDesktopInTray;
            _startAtLogin = _appliedLoginStartup;
            _startInTray = _appliedStartInTray;
            _isFirewallWarningVisible = _isFirewallBlocked();
        }

        if (packageService is not null && installService is not null)
        {
            Installer = new XboxAppInstallerViewModel(
                authService,
                packageService,
                installService,
                resolveLatestAsset,
                fetchLatestTag);
            Installer.StateChanged = () =>
            {
                OnPropertyChanged(nameof(IsInstalling));
                OnPropertyChanged(nameof(CanGoBack));
                OnPropertyChanged(nameof(CanFinish));
            };
        }
    }

    public bool IsDesktopPlatform { get; }
    public bool IsMobilePlatform => !IsDesktopPlatform;

    public IReadOnlyList<LanguageInfo> Languages { get; }

    [ObservableProperty]
    private LanguageInfo? _selectedLanguage;

    partial void OnSelectedLanguageChanged(LanguageInfo? value)
    {
        if (value is null)
            return;

        SettingsService.Current.Language = value.Code;
        _saveSettings();
        LocalizationService.Instance.SetLanguage(value.Code);
        SettingsChanged?.Invoke();
    }

    [ObservableProperty]
    private int _currentStep;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionSummary))]
    private string? _address;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionSummary))]
    private string _port = "11443";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionSummary))]
    private bool _useHttps = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionSummary))]
    private string? _username;

    [ObservableProperty]
    private string? _password;

    [ObservableProperty]
    private bool _startAtLogin;

    [ObservableProperty]
    private bool _startInTray;

    [ObservableProperty]
    private bool _isFirewallWarningVisible;

    [ObservableProperty]
    private bool _openConnectionAfter = true;

    [ObservableProperty]
    private string? _statusText;

    private bool _completed;
    public bool WasCompleted => _completed;

    public bool IsWelcomeStep => CurrentStep == 0;
    public bool IsConsoleStep => CurrentStep == 1;
    public bool IsAuthStep => CurrentStep == 2;
    public bool IsRelayStep => CurrentStep == 3;
    public bool IsReadyStep => CurrentStep == 4;

    public bool IsInstalling => Installer?.IsWorking == true;
    public bool CanFinish => !IsInstalling;

    public string ConnectionSummary => string.IsNullOrWhiteSpace(Address)
        ? string.Empty
        : $"{(UseHttps ? "https" : "http")}://{Address}:{Port}  •  {Username}";

    public bool CanGoNext => CurrentStep switch
    {
        0 => true,
        1 => NetworkValidationHelper.ValidateAddress(Address) == string.Empty
             && int.TryParse(Port, out var p) && p >= 1 && p <= 65535,
        2 => !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(Password),
        3 => true,
        _ => false
    };

    public bool CanGoBack => CurrentStep > 0 && !IsInstalling;
    public bool CanCancel => _canCancel;

    partial void OnCurrentStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsWelcomeStep));
        OnPropertyChanged(nameof(IsConsoleStep));
        OnPropertyChanged(nameof(IsAuthStep));
        OnPropertyChanged(nameof(IsRelayStep));
        OnPropertyChanged(nameof(IsReadyStep));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(CanGoBack));
    }

    partial void OnAddressChanged(string? value)
    {
        OnPropertyChanged(nameof(CanGoNext));
    }

    partial void OnPortChanged(string value)
    {
        OnPropertyChanged(nameof(CanGoNext));
    }

    partial void OnUsernameChanged(string? value)
    {
        OnPropertyChanged(nameof(CanGoNext));
    }

    partial void OnPasswordChanged(string? value)
    {
        OnPropertyChanged(nameof(CanGoNext));
    }

    [RelayCommand]
    private async Task GoNextAsync()
    {
        if (CurrentStep >= MaxStepIndex)
            return;

        CurrentStep++;
        if (CurrentStep == MaxStepIndex)
            await BeginXboxInstallStepAsync();
    }

    /// <summary>
    /// Saves credentials/startup settings and automatically connects to the Xbox
    /// and installs (or verifies) XB Homebrew Vault on the console.
    /// Called on entering Step 4 from both Desktop and Mobile wizards.
    /// </summary>
    public async Task BeginXboxInstallStepAsync(CancellationToken ct = default)
    {
        SaveToSettings(markRelayOnboardingSeen: true);
        if (Installer is not null)
            await Installer.StartFlowAsync(connectIfNeeded: true, autoInstall: _autoInstallXboxApp, externalCt: ct);
    }

    [RelayCommand]
    private void GoBack()
    {
        if (!CanGoBack) return;
        CurrentStep--;
    }

    [RelayCommand]
    private static void OpenGuideUrl() => PlatformHelper.OpenUrl(AppUrls.RelayGuide);

    [RelayCommand]
    private static void OpenFirewallSettings()
    {
        if (OperatingSystem.IsWindows())
            WindowsRelayFirewall.OpenSettings();
    }

    [RelayCommand]
    private void Finish()
    {
        if (IsInstalling) return;
        SaveToSettings(markRelayOnboardingSeen: HasXboxInstaller);
        _completed = true;
        CloseAction?.Invoke();
    }

    [RelayCommand]
    private void Cancel()
    {
        Installer?.CancelCurrentFlow();
        CloseAction?.Invoke();
    }

    private void SaveToSettings(bool markRelayOnboardingSeen = false)
    {
        var settings = SettingsService.Current;
        settings.XboxConnection.Address = Address ?? "";
        settings.XboxConnection.Port = int.TryParse(Port, out var p) ? p : 11443;
        settings.XboxConnection.UseHttps = UseHttps;
        settings.XboxConnection.Username = Username ?? "";
        settings.XboxConnection.EncryptedPassword = CryptoService.Obfuscate(Password ?? "");
        settings.WizardCompleted = true;
        if (markRelayOnboardingSeen)
            settings.RelayOnboardingCompleted = true;

        var startupChanged = false;
        if (IsDesktopPlatform)
        {
            if (StartAtLogin != _appliedLoginStartup)
            {
                _writeLoginStartup(StartAtLogin);
                _appliedLoginStartup = StartAtLogin;
                if (StartAtLogin)
                    settings.AutoConnect = true;
                startupChanged = true;
            }
            if (StartInTray != _appliedStartInTray)
            {
                settings.StartDesktopInTray = StartInTray;
                _appliedStartInTray = StartInTray;
                startupChanged = true;
            }
        }

        _saveSettings();
        if (startupChanged)
            SettingsChanged?.Invoke();

        var baseUrl = settings.XboxConnection.BaseUrl;
        _authService.Configure(baseUrl, settings.XboxConnection.Username, Password ?? "");
    }

    public void Dispose()
    {
        Installer?.Dispose();
        GC.SuppressFinalize(this);
    }

    private static bool TryCheckFirewallBlocked()
        => OperatingSystem.IsWindows()
            && WindowsRelayFirewall.HasExplicitBlock(CompanionRelayService.DefaultTcpPort, udpDiscovery: true);

    private static bool TryReadDesktopLoginStartup()
    {
        try { return DesktopLoginStartup.IsRegistered(); }
        catch { return false; }
    }

    private static void TryWriteDesktopLoginStartup(bool enabled)
    {
        try { DesktopLoginStartup.SetRegistered(enabled); }
        catch (Exception ex) { Logger.Warn($"SetupWizard: could not update login startup: {ex.Message}"); }
    }
}
