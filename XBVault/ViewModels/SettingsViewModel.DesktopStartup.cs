using CommunityToolkit.Mvvm.ComponentModel;
using XBVault.Services;

namespace XBVault.ViewModels;

public partial class SettingsViewModel
{
    private bool _desktopStartupSettingsEnabled;
    private bool _registeredAtLogin;
    private bool _savedStartDesktopInTray;

    internal event Action? DesktopAutoConnectPolicyChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DesktopAutoConnect))]
    [NotifyPropertyChangedFor(nameof(CanChangeDesktopAutoConnect))]
    private bool _startDesktopAtLogin;

    public bool CanChangeDesktopAutoConnect => !StartDesktopAtLogin;

    public bool DesktopAutoConnect
    {
        get => StartDesktopAtLogin || AutoConnect;
        set
        {
            if (CanChangeDesktopAutoConnect)
                AutoConnect = value;
        }
    }

    [ObservableProperty]
    private bool _startDesktopInTray;

    [ObservableProperty]
    private bool _desktopStartupError;

    internal void EnableDesktopStartupSettings()
    {
        _desktopStartupSettingsEnabled = true;
        _savedStartDesktopInTray = SettingsService.Current.StartDesktopInTray;
        StartDesktopInTray = _savedStartDesktopInTray;
        LoadDesktopLoginRegistration();
        if (AppBoot.StartedAtLogin)
        {
            AutoConnect = true;
            _savedAutoConnect = true;
        }
    }

    private void LoadDesktopLoginRegistration()
    {
        if (!_desktopStartupSettingsEnabled)
            return;

        try
        {
            _registeredAtLogin = DesktopLoginStartup.IsRegistered();
            StartDesktopAtLogin = _registeredAtLogin;
            if (_registeredAtLogin)
            {
                AutoConnect = true;
                _savedAutoConnect = true;
            }
            DesktopStartupError = false;
        }
        catch (Exception ex) when (DesktopLoginStartup.IsRegistrationError(ex))
        {
            StartDesktopAtLogin = _registeredAtLogin;
            Logger.Warn($"Could not read desktop login startup: {ex.Message}");
            DesktopStartupError = true;
        }
    }

    private bool ApplyDesktopLoginRegistration(bool enabled)
    {
        if (!_desktopStartupSettingsEnabled || enabled == _registeredAtLogin)
            return true;

        try
        {
            DesktopLoginStartup.SetRegistered(enabled);
            _registeredAtLogin = enabled;
            DesktopStartupError = false;
            return true;
        }
        catch (Exception ex) when (DesktopLoginStartup.IsRegistrationError(ex))
        {
            Logger.Warn($"Could not change desktop login startup: {ex.Message}");
            DesktopStartupError = true;
            return false;
        }
    }

    private void ApplyAutoConnectPreference(bool enabled)
    {
        var settings = SettingsService.Current;
        var effective = enabled || _registeredAtLogin;
        if (settings.AutoConnect == effective)
            return;

        settings.AutoConnect = effective;
        DesktopAutoConnectPolicyChanged?.Invoke();
    }
}
