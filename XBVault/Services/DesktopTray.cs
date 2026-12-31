using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Threading;
using XBVault.Helpers;
using XBVault.Localization;
using XBVault.ViewModels;

namespace XBVault.Services;

internal sealed class DesktopTray : IDisposable
{
    private readonly Application _app;
    private readonly MainViewModel _main;
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly Func<MainWindow> _createWindow;
    private readonly CompanionRelayService _relay;
    private readonly NotificationCenterService _notifications;
    private readonly TrayIcon _icon;
    private readonly WindowIcon _appIcon;
    private readonly IActivatableLifetime? _activation;
    private readonly NativeMenuItem _open = new();
    private readonly NativeMenuItem _hide = new();
    private readonly NativeMenuItem _exit = new();
    private readonly NativeMenuItem _relayStatus = new() { IsEnabled = false };
    private readonly NativeMenuItem _firewallSettings = new();
    private CancellationTokenSource? _firewallChecks;
    private WindowIcon? _firewallWarningIcon;
    private bool _firewallBlocked;
    private bool _checkingFirewall;

    public DesktopTray(Application app, IClassicDesktopStyleApplicationLifetime desktop, MainViewModel main,
        CompanionRelayService relay, NotificationCenterService notifications, Func<MainWindow> createWindow)
    {
        _app = app;
        _desktop = desktop;
        _main = main;
        _createWindow = createWindow;
        _relay = relay;
        _notifications = notifications;
        var menu = new NativeMenu();
        menu.Items.Add(_open);
        menu.Items.Add(_hide);
        menu.Items.Add(_relayStatus);
        if (OperatingSystem.IsWindows())
        {
            menu.Items.Add(_firewallSettings);
            _firewallSettings.Click += (_, _) => OpenFirewallSettings();
            menu.NeedsUpdate += (_, _) => RefreshFirewall();
        }
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_exit);
        _open.Click += (_, _) => OpenWindow();
        _hide.Click += (_, _) =>
        {
            if (_desktop.MainWindow is MainWindow window &&
                !_desktop.Windows.Any(child => child.Owner == window && child.IsVisible))
                window.Hide();
        };
        _exit.Click += (_, _) =>
        {
            if (_desktop.MainWindow is MainWindow { IsVisible: true } window)
                window.Close();
            else
                _desktop.Shutdown();
        };
        _appIcon = LoadIcon("avares://XBVault/Assets/Views/MainWindow/mainwindow-app.png");
        _icon = new TrayIcon { Icon = _appIcon, Menu = menu, IsVisible = true };
        _icon.Clicked += (_, _) => OpenWindow();
        TrayIcon.SetIcons(_app, new TrayIcons { _icon });
        AppBoot.DesktopActivationRequested += OpenWindow;
        _activation = _app.TryGetFeature<IActivatableLifetime>();
        if (_activation is not null)
            _activation.Activated += OnActivated;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        _main.PropertyChanged += OnMainPropertyChanged;
        UpdateText();
        OnRelayActivityChanged();
    }

    internal void OpenWindow()
    {
        if (_desktop.MainWindow is not MainWindow window)
        {
            window = _createWindow();
            _desktop.MainWindow = window;
        }

        if (!window.IsVisible)
            window.Show();
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        var owned = _desktop.Windows.LastOrDefault(child => child.Owner == window && child.IsVisible);
        (owned ?? window).Activate();
        RefreshFirewall();
    }

    private void OnActivated(object? sender, ActivatedEventArgs e)
    {
        if (e.Kind == ActivationKind.Reopen)
            OpenWindow();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => UpdateText();

    private void OnMainPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsRelayActive))
            OnRelayActivityChanged();
        if (e.PropertyName is nameof(MainViewModel.RelayStatusText) or nameof(MainViewModel.IsSearchingXbox))
            UpdateText();
    }

    private void UpdateText()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(UpdateText);
            return;
        }

        _open.Header = Loc.T("DesktopStartup.Open");
        _hide.Header = Loc.T("DesktopStartup.Hide");
        _exit.Header = Loc.T("Ui.ExitTitle");
        _firewallSettings.Header = Loc.T("Relay.FirewallOpen");
        _relayStatus.Header = _firewallBlocked
            ? Loc.T("Relay.FirewallBlocked")
            : _main.IsSearchingXbox
            ? Loc.T("DesktopStartup.SearchingXbox")
            : _main.RelayStatusText.Length > 0 ? _main.RelayStatusText : Loc.T("DesktopStartup.RelayOffline");
        _icon.ToolTipText = $"XB Homebrew Vault — {_relayStatus.Header}";
    }

    private void OnRelayActivityChanged()
    {
        if (!OperatingSystem.IsWindows())
            return;

        StopFirewallChecks();
        if (_main.IsRelayActive)
        {
            _firewallChecks = new CancellationTokenSource();
            CheckAfterRelayStartAsync(_firewallChecks.Token).FireAndForget("Relay firewall check");
        }
        else
        {
            SetFirewallBlocked(false);
        }
    }

    private async Task CheckAfterRelayStartAsync(CancellationToken ct)
    {
        try
        {
            // The Windows prompt may still be open when the listener first starts.
            foreach (var seconds in new[] { 0, 5, 10, 15, 30, 60 })
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), ct);
                await CheckFirewallAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private void RefreshFirewall()
    {
        if (_firewallChecks is { } checks)
            CheckFirewallAsync(checks.Token).FireAndForget("Relay firewall refresh");
    }

    private async Task CheckFirewallAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || _checkingFirewall || ct.IsCancellationRequested)
            return;

        _checkingFirewall = true;
        try
        {
            var port = _relay.BoundPort;
            var udpDiscovery = _relay.IsUdpDiscoveryActive;
            var blocked = await Task.Run(() => WindowsRelayFirewall.HasExplicitBlock(port, udpDiscovery), ct);
            if (!ct.IsCancellationRequested)
                SetFirewallBlocked(blocked);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            _checkingFirewall = false;
        }
    }

    private void SetFirewallBlocked(bool blocked)
    {
        if (_firewallBlocked == blocked)
            return;

        const string warningIcon = "avares://XBVault/Assets/Views/FileExplorerView/fileexplorer-status-error-20.png";
        _firewallBlocked = blocked;
        _icon.Icon = blocked ? _firewallWarningIcon ??= LoadIcon(warningIcon) : _appIcon;
        UpdateText();
        if (blocked)
        {
            _notifications.Notify(Loc.T("Relay.FirewallBlocked"), Loc.T("Relay.FirewallHelp"),
                warningIcon, OpenFirewallSettings);
        }
    }

    private static WindowIcon LoadIcon(string uri)
    {
        using var stream = AssetLoader.Open(new Uri(uri));
        return new WindowIcon(stream);
    }

    private static void OpenFirewallSettings()
    {
        if (OperatingSystem.IsWindows())
            WindowsRelayFirewall.OpenSettings();
    }

    private void StopFirewallChecks()
    {
        _firewallChecks?.Cancel();
        _firewallChecks?.Dispose();
        _firewallChecks = null;
    }

    public void Dispose()
    {
        StopFirewallChecks();
        AppBoot.DesktopActivationRequested -= OpenWindow;
        if (_activation is not null)
            _activation.Activated -= OnActivated;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        _main.PropertyChanged -= OnMainPropertyChanged;
        TrayIcon.SetIcons(_app, null);
    }
}
