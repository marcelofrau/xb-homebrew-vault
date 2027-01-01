#nullable enable
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using XBVault.Helpers;
using XBVault.Localization;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.ViewModels;

/// <summary>
/// Owns editable application settings, dirty-state tracking, cache actions, and settings-related commands.
/// </summary>
/// <remarks>
/// This ViewModel should remain platform-neutral. UI actions such as confirmation dialogs or navigation to logs
/// are injected as delegates by the active frontend.
/// </remarks>
public partial class SettingsViewModel : ObservableObject
{
    private const int AutoHideNotificationDelayMs = 3000;

    private readonly IXboxAuthService _authService;
    private readonly CacheService _cacheService;
    private readonly LocalizationService _localization;
    private readonly string _appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XBVault");

    // Called to show the full ConnectionWindow dialog for testing
    public Func<Task<bool>>? ShowConnectDialogAsync { get; set; }

    public Func<string, string, string, string, string?, string?, Task<bool>>? ShowConfirmAsync { get; set; }

    // Called to reopen the setup wizard when a stored password cannot be decrypted
    public Func<Task>? ReconfigureCredentialsRequested { get; set; }

    public SettingsViewModel(IXboxAuthService authService, CacheService cacheService, LocalizationService? localization = null,
        bool loadCacheInfo = true)
    {
        _authService = authService;
        _cacheService = cacheService;
        _localization = localization ?? LocalizationService.Instance;
        _autoLanguageOption = new LanguageInfo(
            LocalizationService.AutoLanguageCode,
            "System default",
            FormatAutoLanguageLabel(),
            isBuiltIn: true);
        _availableLanguages = BuildLanguageOptions();
        _localization.LanguageChanged += OnLanguageChanged;
        LoadSettings();
        CaptureSnapshot();
        if (loadCacheInfo)
            UpdateCacheInfo();
        Logger.Debug("SettingsViewModel initialized");
    }

    private readonly LanguageInfo _autoLanguageOption;
    private readonly List<LanguageInfo> _availableLanguages;
    private bool _isLoadingSettings;

    public IReadOnlyList<LanguageInfo> AvailableLanguages => _availableLanguages;

    private List<LanguageInfo> BuildLanguageOptions()
    {
        var list = new List<LanguageInfo> { _autoLanguageOption };
        list.AddRange(_localization.AvailableLanguages);
        return list;
    }

    private string FormatAutoLanguageLabel()
    {
        var detectedCode = _localization.ResolveLanguageCode(LocalizationService.AutoLanguageCode);
        var detectedLang = _localization.AvailableLanguages
            .FirstOrDefault(l => string.Equals(l.Code, detectedCode, StringComparison.OrdinalIgnoreCase));
        var detectedName = detectedLang?.NativeName ?? detectedCode;
        return _localization.Format("Language.SystemDefault", detectedName);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _autoLanguageOption.NativeName = FormatAutoLanguageLabel();
        OnPropertyChanged(nameof(ConnectionStatusChipText));
        if (!string.IsNullOrEmpty(AddressError))
            ValidateAddress();
        if (!string.IsNullOrEmpty(PortError))
            ValidatePort();
    }

    public void RefreshFromStorage()
    {
        LoadSettings();
        CaptureSnapshot();
        UpdateCacheInfo();
    }

    // Snapshot of the last-persisted form state, used for dirty tracking
    private string _savedAddress = string.Empty;
    private string _savedPort = "11443";
    private string _savedUsername = string.Empty;
    private string _savedPassword = string.Empty;
    private bool _savedUseHttps = true;
    private string _savedLogLevel = "Info";
    private int _savedUiScalePercent = 100;
    private bool _savedAutoConnect;
    private int _savedUpdateCheckIntervalMinutes = 30;
    private string _savedLanguage = LocalizationService.AutoLanguageCode;

    [ObservableProperty]
    private bool _hasUnsavedChanges;

    private void CaptureSnapshot()
    {
        _savedAddress = Address;
        _savedPort = Port;
        _savedUsername = Username;
        _savedPassword = Password;
        _savedUseHttps = UseHttps;
        _savedLogLevel = SelectedLogLevel;
        _savedUiScalePercent = UiScalePercent;
        _savedAutoConnect = AutoConnect;
        _savedUpdateCheckIntervalMinutes = UpdateCheckIntervalMinutes;
        _savedLanguage = SelectedLanguage?.Code ?? LocalizationService.AutoLanguageCode;
        _savedStartDesktopInTray = StartDesktopInTray;
        HasUnsavedChanges = false;
        Logger.Debug("Dirty snapshot captured");
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Address) or nameof(Port) or nameof(Username)
            or nameof(Password) or nameof(UseHttps) or nameof(SelectedLogLevel)
            or nameof(UiScalePercent) or nameof(AutoConnect) or nameof(UpdateCheckIntervalMinutes)
            or nameof(SelectedLanguage) or nameof(StartDesktopAtLogin) or nameof(StartDesktopInTray))
        {
            RefreshDirtyState();
        }
    }

    private void RefreshDirtyState()
    {
        var currentLanguage = SelectedLanguage?.Code ?? LocalizationService.AutoLanguageCode;
        var dirty = Address != _savedAddress
            || Port != _savedPort
            || Username != _savedUsername
            || Password != _savedPassword
            || UseHttps != _savedUseHttps
            || SelectedLogLevel != _savedLogLevel
            || UiScalePercent != _savedUiScalePercent
            || AutoConnect != _savedAutoConnect
            || StartDesktopAtLogin != _registeredAtLogin
            || StartDesktopInTray != _savedStartDesktopInTray
            || UpdateCheckIntervalMinutes != _savedUpdateCheckIntervalMinutes
            || !string.Equals(currentLanguage, _savedLanguage, StringComparison.OrdinalIgnoreCase);
        if (dirty != HasUnsavedChanges)
            HasUnsavedChanges = dirty;
    }

    [ObservableProperty]
    private string _address = string.Empty;

    partial void OnAddressChanged(string value)
    {
        ValidateAddress();
    }

    [ObservableProperty]
    private string _addressError = string.Empty;

    [ObservableProperty]
    private string _port = "11443";

    partial void OnPortChanged(string value)
    {
        ValidatePort();
    }

    [ObservableProperty]
    private string _portError = string.Empty;

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusChipText))]
    [NotifyPropertyChangedFor(nameof(IsConnectionOk))]
    [NotifyPropertyChangedFor(nameof(IsConnectionWarn))]
    [NotifyPropertyChangedFor(nameof(IsConnectionIdle))]
    private bool _passwordDecryptFailed;

    public string ConnectionStatusChipText =>
        IsConnected ? Loc.T("Common.Connected")
        : PasswordDecryptFailed ? Loc.T("Settings.Status.PasswordDecryptFailed")
        : string.IsNullOrEmpty(ConnectionStatus) ? Loc.T("Common.NotConnected")
        : ConnectionStatus;

    public bool IsConnectionOk => IsConnected;

    public bool IsConnectionWarn => !IsConnected && (PasswordDecryptFailed || !string.IsNullOrEmpty(ConnectionStatus));

    public bool IsConnectionIdle => !IsConnectionOk && !IsConnectionWarn;

    [ObservableProperty]
    private bool _useHttps = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Cursor))]
    private bool _isTestingConnection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusChipText))]
    [NotifyPropertyChangedFor(nameof(IsConnectionOk))]
    [NotifyPropertyChangedFor(nameof(IsConnectionWarn))]
    [NotifyPropertyChangedFor(nameof(IsConnectionIdle))]
    private string _connectionStatus = "Not configured";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusChipText))]
    [NotifyPropertyChangedFor(nameof(IsConnectionOk))]
    [NotifyPropertyChangedFor(nameof(IsConnectionWarn))]
    [NotifyPropertyChangedFor(nameof(IsConnectionIdle))]
    private bool _isConnected;

    [ObservableProperty]
    private bool _showSavedNotification;

    [ObservableProperty]
    private string _savedNotificationText = string.Empty;

    partial void OnShowSavedNotificationChanged(bool value)
    {
        if (value)
            _ = AutoHideSavedNotification();
    }

    private async Task AutoHideSavedNotification()
    {
        await Task.Delay(AutoHideNotificationDelayMs);
        ShowSavedNotification = false;
    }

    [ObservableProperty]
    private long _cacheSizeBytes;

    [ObservableProperty]
    private string _cacheSizeText = "0 B";

    [ObservableProperty]
    private LanguageInfo? _selectedLanguage;

    partial void OnSelectedLanguageChanged(LanguageInfo? value)
    {
        if (_isLoadingSettings || value is null)
            return;

        SettingsService.Current.Language = value.Code;
        _localization.SetLanguage(value.Code);
        Logger.Info($"Language set to {value.Code}");
    }

    [ObservableProperty]
    private string _selectedLogLevel = "Info";

    [ObservableProperty]
    private int _uiScalePercent = 100;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DesktopAutoConnect))]
    private bool _autoConnect;

    partial void OnAutoConnectChanged(bool value)
    {
        ApplyAutoConnectPreference(value);
        Logger.Info($"Auto-connect set to {value}");
    }

    [ObservableProperty]
    private int _updateCheckIntervalMinutes = 30;

    public List<int> UpdateCheckIntervals { get; } = [15, 30, 60, 120, 240];

    partial void OnUpdateCheckIntervalMinutesChanged(int value)
    {
        SettingsService.Current.UpdateCheckIntervalMinutes = value;
        Logger.Info($"Update check interval set to {value} minutes");
    }

    // Invoked whenever the UI scale changes so live windows can re-apply it
    public Action? UiScaleChanged { get; set; }

    public List<int> UiScaleOptions { get; } = [80, 90, 100, 110, 120];

    partial void OnUiScalePercentChanged(int value)
    {
        SettingsService.Current.UiScale = value / 100.0;
        UiScaleChanged?.Invoke();
        Logger.Info($"UI scale set to {value}%");
    }

    public Cursor? Cursor => IsTestingConnection ? (_appStartingCursor ??= new(StandardCursorType.AppStarting)) : null;

    private static Cursor? _appStartingCursor;

    public List<string> LogLevels { get; } = ["Trace", "Debug", "Info", "Warn", "Error", "Fatal"];

    partial void OnSelectedLogLevelChanged(string value)
    {
        Logger.Debug($"Log level changed to {value}");
        Logger.MinLevel = value switch
        {
            "Trace" => LogLevel.Trace,
            "Debug" => LogLevel.Debug,
            "Info" => LogLevel.Info,
            "Warn" => LogLevel.Warn,
            "Error" => LogLevel.Error,
            "Fatal" => LogLevel.Fatal,
            _ => LogLevel.Info
        };
        SettingsService.Current.MinLogLevel = value;
        Logger.Info($"Log level set to {value}");
    }

    private void LoadSettings()
    {
        LoadFrom(SettingsService.Current);
        LoadDesktopLoginRegistration();
    }

    private void LoadFrom(AppSettings settings)
    {
        Logger.Debug("Loading settings");
        _isLoadingSettings = true;
        try
        {
            var conn = settings.XboxConnection;

            Address = conn.Address;
            Port = conn.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Username = conn.Username;
            UseHttps = conn.UseHttps;
            SelectedLogLevel = settings.MinLogLevel;
            AutoConnect = settings.AutoConnect;
            StartDesktopAtLogin = false;
            StartDesktopInTray = _desktopStartupSettingsEnabled && settings.StartDesktopInTray;
            UpdateCheckIntervalMinutes = settings.UpdateCheckIntervalMinutes;

            var langCode = string.IsNullOrWhiteSpace(settings.Language)
                ? LocalizationService.AutoLanguageCode
                : settings.Language;
            SelectedLanguage = _availableLanguages.FirstOrDefault(
                    l => string.Equals(l.Code, langCode, StringComparison.OrdinalIgnoreCase))
                ?? _autoLanguageOption;

            var savedScale = (int)Math.Round(settings.UiScale * 100);
#pragma warning disable MVVMTK0034
            _uiScalePercent = UiScaleOptions.OrderBy(o => Math.Abs(o - savedScale)).First();
#pragma warning restore MVVMTK0034

            PasswordDecryptFailed = false;
            if (!string.IsNullOrEmpty(conn.EncryptedPassword))
            {
                if (CryptoService.TryDeobfuscate(conn.EncryptedPassword, out var storedPw))
                {
                    Password = storedPw ?? string.Empty;
                }
                else
                {
                    PasswordDecryptFailed = true;
                    Password = string.Empty;
                }
            }
            else
            {
                Password = string.Empty;
            }

            if (conn.IsConfigured)
            {
                Logger.Debug("Connection already configured, applying");
                if (PasswordDecryptFailed)
                {
                    Logger.Warn("Connection configured but stored password cannot be decrypted — skipping configure");
                    ConnectionStatus = Loc.T("Settings.Status.PasswordDecryptFailed");
                }
                else
                {
                    _authService.Configure(conn.BaseUrl, conn.Username, Password);
                    ConnectionStatus = Loc.T("Settings.Status.Configured");
                }
            }
            else
            {
                ConnectionStatus = Loc.T("Settings.Status.NotConfigured");
            }
        }
        finally
        {
            _isLoadingSettings = false;
        }
    }

    private void ValidateAddress()
    {
        AddressError = XBVault.Helpers.NetworkValidationHelper.ValidateAddress(Address);
    }

    private void ValidatePort()
    {
        if (string.IsNullOrWhiteSpace(Port))
        {
            PortError = Loc.T("Validation.PortRequired");
            return;
        }

        if (!int.TryParse(Port, out var portVal))
        {
            PortError = Loc.T("Validation.NumberExpected");
            return;
        }

        if (portVal < 1 || portVal > 65535)
        {
            PortError = Loc.T("Validation.PortRange");
            return;
        }

        PortError = string.Empty;
    }

    private bool TryGetPort(out int portVal)
    {
        portVal = 0;
        return !string.IsNullOrWhiteSpace(Port)
            && int.TryParse(Port, out portVal)
            && portVal >= 1 && portVal <= 65535;
    }

    internal void UpdateCacheInfo()
    {
        CacheSizeBytes = _cacheService.GetCacheSizeBytes();
        CacheSizeText = FormatBytes(CacheSizeBytes);
        Logger.Debug($"Cache size: {CacheSizeText}");
    }

    private static string FormatBytes(long bytes)
    {
        // InvariantCulture: "1.5 GB" regardless of pt-BR comma vs en-US dot
        return bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{(bytes / 1024.0).ToString("F1", CultureInfo.InvariantCulture)} KB",
            < 1024 * 1024 * 1024 => $"{(bytes / (1024.0 * 1024)).ToString("F1", CultureInfo.InvariantCulture)} MB",
            _ => $"{(bytes / (1024.0 * 1024 * 1024)).ToString("F2", CultureInfo.InvariantCulture)} GB"
        };
    }

    [RelayCommand]
    private void DismissSavedNotification()
    {
        ShowSavedNotification = false;
    }

    [RelayCommand]
    private void ReconfigureCredentials()
        => ReconfigureCredentialsRequested?.Invoke();

    [RelayCommand]
    private void SaveSettings()
    {
        Logger.Debug("SaveSettings called");

        var settings = SettingsService.Current;
        var wantsConnection = !string.IsNullOrWhiteSpace(Address)
            || !string.IsNullOrWhiteSpace(Username)
            || !string.IsNullOrWhiteSpace(Password);

        if (wantsConnection)
        {
            var addressError = XBVault.Helpers.NetworkValidationHelper.ValidateAddress(Address);
            if (!string.IsNullOrEmpty(addressError))
            {
                ConnectionStatus = addressError;
                Logger.Warn($"Save aborted: {addressError}");
                return;
            }

            if (string.IsNullOrWhiteSpace(Username))
            {
                ConnectionStatus = Loc.T("Validation.UsernameRequired");
                Logger.Warn("Save aborted: username empty");
                return;
            }

            if (!TryGetPort(out var portVal))
            {
                if (string.IsNullOrWhiteSpace(PortError))
                    ConnectionStatus = Loc.T("Validation.PortRange");
                Logger.Warn("Save aborted: invalid port");
                return;
            }

            if (string.IsNullOrWhiteSpace(Password))
            {
                ConnectionStatus = Loc.T("Validation.PasswordRequired");
                Logger.Warn("Save aborted: password empty");
                return;
            }

            var obfuscated = CryptoService.Obfuscate(Password);
            settings.XboxConnection.Address = Address;
            settings.XboxConnection.Port = portVal;
            settings.XboxConnection.Username = Username;
            settings.XboxConnection.EncryptedPassword = obfuscated;
            settings.XboxConnection.UseHttps = UseHttps;

            var baseUrl = $"{(UseHttps ? "https" : "http")}://{Address}:{Port}";
            if (_authService is not XboxAuthService auth || !auth.MatchesConfiguration(baseUrl, Username, Password))
                _authService.Configure(baseUrl, Username, Password);
            Logger.Info($"Connection settings saved: {Address}:{Port} (HTTPS={UseHttps})");
        }

        if (!ApplyDesktopLoginRegistration(StartDesktopAtLogin))
            return;

        if (_desktopStartupSettingsEnabled)
            settings.StartDesktopInTray = StartDesktopInTray;
        settings.MinLogLevel = SelectedLogLevel;
        settings.UiScale = UiScalePercent / 100.0;
        AutoConnect = DesktopAutoConnect;
        ApplyAutoConnectPreference(AutoConnect);
        settings.UpdateCheckIntervalMinutes = UpdateCheckIntervalMinutes;
        settings.Language = SelectedLanguage?.Code ?? LocalizationService.AutoLanguageCode;

        SettingsService.Save();
        Logger.Info("Settings saved");
        CaptureSnapshot();

        SavedNotificationText = Loc.T("Settings.Notification.Saved");
        ShowSavedNotification = true;
        ConnectionStatus = string.Empty;
    }

    [RelayCommand]
    private void DiscardChanges()
    {
        Logger.Debug("DiscardChanges called");
        SettingsService.Load();
        LoadSettings();
        CaptureSnapshot();
        _localization.SetLanguage(SettingsService.Current.Language);
        UiScaleChanged?.Invoke();
        SavedNotificationText = Loc.T("Settings.Notification.Discarded");
        ShowSavedNotification = true;
    }

    [RelayCommand]
    private void ResetToDefaults()
    {
        Logger.Debug("ResetToDefaults called");
        LoadFrom(new AppSettings());
        SettingsService.Current.UiScale = UiScalePercent / 100.0;
        SettingsService.Current.Language = SelectedLanguage?.Code ?? LocalizationService.AutoLanguageCode;
        _localization.SetLanguage(SettingsService.Current.Language);
        UiScaleChanged?.Invoke();
        RefreshDirtyState();
        SavedNotificationText = Loc.T("Settings.Notification.ResetForm");
        ShowSavedNotification = true;
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        Logger.Debug("TestConnectionAsync started");

        if (string.IsNullOrWhiteSpace(Address))
        {
            ConnectionStatus = Loc.T("Settings.Error.EnterAddressFirst");
            Logger.Warn("Test aborted: no address");
            return;
        }

        if (string.IsNullOrWhiteSpace(Username))
        {
            ConnectionStatus = Loc.T("Settings.Error.EnterUsernameFirst");
            Logger.Warn("Test aborted: no username");
            return;
        }

        if (!TryGetPort(out var portVal))
        {
            ConnectionStatus = Loc.T("Settings.Error.EnterValidPort");
            Logger.Warn("Test aborted: invalid port");
            return;
        }

        if (ShowConnectDialogAsync is null)
        {
            Logger.Warn("ShowConnectDialogAsync not set — falling back to simple test");
            IsTestingConnection = true;
            ConnectionStatus = Loc.T("Settings.Status.Testing");
            try
            {
                var baseUrl = $"{(UseHttps ? "https" : "http")}://{Address}:{Port}";
                _authService.Configure(baseUrl, Username, Password);
                var result = await _authService.TestConnectionAsync();
                IsConnected = result.Success;
                ConnectionStatus = result.Success ? Loc.T("Common.Connected") : Loc.T("Settings.Status.ConnectionFailed");
            }
            finally
            {
                IsTestingConnection = false;
            }
            return;
        }

        // Save current form values to settings in-memory, then open full connect dialog
        Logger.Info($"Opening connect dialog for {Address}:{Port}");
        var obfuscated = CryptoService.Obfuscate(Password);
        var settings = SettingsService.Current;
        settings.XboxConnection.Address = Address;
        settings.XboxConnection.Port = portVal;
        settings.XboxConnection.Username = Username;
        settings.XboxConnection.EncryptedPassword = obfuscated;
        settings.XboxConnection.UseHttps = UseHttps;

        var result2 = await ShowConnectDialogAsync();

        IsConnected = result2;
        IsTestingConnection = false;

        if (result2)
        {
            ConnectionStatus = Loc.T("Common.Connected");
            Logger.Info("Connection via dialog succeeded");
        }
        else
        {
            ConnectionStatus = Loc.T("Settings.Status.ConnectionFailedCheck");
            Logger.Warn("Connection via dialog failed");
        }
    }

    [RelayCommand]
    private async Task ClearCacheAsync()
    {
        if (ShowConfirmAsync is not null)
        {
            var ok = await ShowConfirmAsync(
                Loc.T("Settings.Confirm.ClearCacheTitle"),
                Loc.T("Settings.Confirm.ClearCacheMessage"),
                Loc.T("Common.Clear"),
                Loc.T("Common.Cancel"),
                null,
                "avares://XBVault/Assets/Views/ErrorDialog/errordialog-clear-48.png");
            if (!ok) return;
        }
        Logger.Debug("ClearCache called");
        var oldSize = CacheSizeText;
        _cacheService.ClearCache();
        UpdateCacheInfo();
        Logger.Info($"Cache cleared (was {oldSize})");
        ConnectionStatus = Loc.T("Settings.Status.CacheCleared");
    }

    [RelayCommand]
    private async Task RestartAppAsync()
    {
        if (ShowConfirmAsync is not null)
        {
            var ok = await ShowConfirmAsync(
                Loc.T("Settings.Confirm.RestartTitle"),
                Loc.T("Settings.Confirm.RestartMessage"),
                Loc.T("Common.Restart"),
                Loc.T("Common.Cancel"),
                null,
                "avares://XBVault/Assets/Views/ErrorDialog/errordialog-restart-app-48.png");
            if (!ok) return;
        }
        Logger.Info("RestartApp called — launching new process");
        var exe = Environment.ProcessPath;
        if (exe is not null)
            Process.Start(exe);
        Environment.Exit(0);
    }

    [RelayCommand]
    private async Task ResetSettingsAsync()
    {
        if (ShowConfirmAsync is not null)
        {
            var ok = await ShowConfirmAsync(
                Loc.T("Settings.Confirm.ResetSettingsTitle"),
                Loc.T("Settings.Confirm.ResetSettingsMessage"),
                Loc.T("Common.Reset"),
                Loc.T("Common.Cancel"),
                null,
                "avares://XBVault/Assets/Views/ErrorDialog/errordialog-settings-48.png");
            if (!ok) return;
        }
        Logger.Info("ResetSettings called");
        if (!ApplyDesktopLoginRegistration(false))
            return;

        SettingsService.Reset();
        LoadSettings();
        DesktopAutoConnectPolicyChanged?.Invoke();
        CaptureSnapshot();
        _localization.SetLanguage(SettingsService.Current.Language);
        SavedNotificationText = Loc.T("Settings.Notification.ResetDone");
        ShowSavedNotification = true;
    }

    [RelayCommand]
    private async Task ResetWindowSizeAsync()
    {
        if (ShowConfirmAsync is not null)
        {
            var ok = await ShowConfirmAsync(
                Loc.T("Settings.Confirm.ResetWindowSizeTitle"),
                Loc.T("Settings.Confirm.ResetWindowSizeMessage"),
                Loc.T("Common.Reset"),
                Loc.T("Common.Cancel"),
                null,
                "avares://XBVault/Assets/Views/ErrorDialog/errordialog-restart-app-48.png");
            if (!ok) return;
        }

        WindowSettingsService.ResetMainWindowSize();
        SavedNotificationText = Loc.T("Settings.Notification.WindowSizeReset");
        ShowSavedNotification = true;
        Logger.Info("Main window size reset to defaults");
    }

    [RelayCommand]
    private void OpenSettingsFolder()
    {
        Logger.Debug("OpenSettingsFolder called");
        var dir = _appDataDir;
        if (Directory.Exists(dir))
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }

    // Invoked by the GoToLogs command to switch to the Logs screen
    public Action? ShowLogsAction { get; set; }

    // Invoked by the OpenRelayOnboarding command to open the v3.0 Companion Relay guide & Xbox app installer
    public Action? ShowRelayOnboardingAction { get; set; }

    [RelayCommand]
    private void OpenRelayOnboarding()
    {
        Logger.Info("OpenRelayOnboarding called");
        ShowRelayOnboardingAction?.Invoke();
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        Logger.Debug("OpenLogsFolder called");
        var dir = Path.Combine(_appDataDir, "logs");
        if (Directory.Exists(dir))
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        else
            Logger.Warn("OpenLogsFolder: log directory not found");
    }

    [RelayCommand]
    private void GoToLogs()
    {
        Logger.Info("GoToLogs called");
        ShowLogsAction?.Invoke();
    }
}
