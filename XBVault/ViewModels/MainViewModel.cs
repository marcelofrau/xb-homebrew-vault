#nullable enable
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using XBVault.Services;

namespace XBVault.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IXboxAuthService _authService;
    private readonly CompanionRelayService? _relayService;

    private static readonly string[] TabNames = ["Browse", "Installed", "FileExplorer", "Tools", "Inspector", "Settings", "Logs"];

    public MainViewModel(IXboxAuthService authService, CompanionRelayService? relayService = null)
    {
        _authService = authService;
        _relayService = relayService;
        _authService.ConnectionChanged += OnConnectionChanged;
        if (_relayService is not null)
            _relayService.StateChanged += OnRelayStateChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        Logger.Debug("MainViewModel initialized");
        UpdateConnectionStatus();
        UpdateRelayStatus();
    }

    private string _connectionStatusKey = "Main.StatusNotConfigured";

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ConnectionStatusText = Loc.T(_connectionStatusKey);
        UpdateRelayStatus();
    }

    private void OnRelayStateChanged()
    {
        void Apply() => UpdateRelayStatus();
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            Apply();
        else
            Avalonia.Threading.Dispatcher.UIThread.Post(Apply);
    }

    private void UpdateRelayStatus()
    {
        if (_relayService is null || !_relayService.IsRunning)
        {
            IsRelayActive = false;
            IsRelayPaired = false;
            RelayStatusText = string.Empty;
            RelayStatusTooltip = Loc.T("Relay.TooltipOffline");
            return;
        }

        IsRelayActive = true;
        IsRelayPaired = _relayService.XboxPaired;
        RelayStatusText = _relayService.XboxPaired
            ? Loc.T("Relay.BadgePaired")
            : Loc.T("Relay.BadgeReady");
        RelayStatusTooltip = _relayService.XboxPaired
            ? Loc.F("Relay.TooltipPaired", _relayService.RelayUrl)
            : Loc.F("Relay.TooltipReady", _relayService.RelayUrl);
    }

    private void OnConnectionChanged(bool connected)
    {
        IsXboxConnected = connected;
        UpdateConnectionStatus();
    }

    public Action? ShowAboutAction { get; set; }
    public Func<Task<bool>>? ShowConnectAction { get; set; }

    /// <summary>
    /// One-shot flag: the next connect dialog starts dialing immediately.
    /// Set by detail views that already asked the user to connect.
    /// </summary>
    public bool AutoStartNextConnect { get; set; }
    public Action<int>? OnTabChanged { get; set; }

    [ObservableProperty]
    private int _selectedTab;

    [ObservableProperty]
    private string _connectionStatusText = Loc.T("Main.StatusNotConfigured");

    [ObservableProperty]
    private bool _isXboxConnected;

    [ObservableProperty]
    private bool _isConnecting;

    [ObservableProperty]
    private bool _isSearchingXbox;

    partial void OnIsSearchingXboxChanged(bool value) => UpdateConnectionStatus();

    [ObservableProperty]
    private bool _isRelayActive;

    [ObservableProperty]
    private bool _isRelayPaired;

    [ObservableProperty]
    private string _relayStatusText = string.Empty;

    [ObservableProperty]
    private string _relayStatusTooltip = string.Empty;

    public bool IsNotConfigured => !IsXboxConnected && !SettingsService.Current.XboxConnection.IsConfigured;
    public bool IsDisconnected => !IsXboxConnected && SettingsService.Current.XboxConnection.IsConfigured;
    public bool CanConnect => !IsXboxConnected && !IsConnecting;
    public bool ShowConnecting => IsConnecting;

    partial void OnIsXboxConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsNotConfigured));
        OnPropertyChanged(nameof(IsDisconnected));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(ShowConnecting));
    }

    partial void OnIsConnectingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(ShowConnecting));
    }

    partial void OnSelectedTabChanged(int value)
    {
        var tabName = value >= 0 && value < TabNames.Length ? TabNames[value] : $"?{value}";
        Logger.Info($"Tab switched to {tabName} ({value})");
        Logger.Trace($"Previous: {_selectedTab}, New: {value}");
        OnPropertyChanged(nameof(IsBrowseActive));
        OnPropertyChanged(nameof(IsInstalledActive));
        OnPropertyChanged(nameof(IsFileExplorerActive));
        OnPropertyChanged(nameof(IsToolsActive));
        OnPropertyChanged(nameof(IsSettingsActive));
        OnPropertyChanged(nameof(IsLogsActive));
        OnPropertyChanged(nameof(IsInspectorActive));
        UpdateActiveView();

        OnTabChanged?.Invoke(value);
    }

    public bool IsBrowseActive => SelectedTab == 0;
    public bool IsInstalledActive => SelectedTab == 1;
    public bool IsFileExplorerActive => SelectedTab == 2;
    public bool IsToolsActive => SelectedTab == 3;
    public bool IsInspectorActive => SelectedTab == 4;
    public bool IsSettingsActive => SelectedTab == 5;
    public bool IsLogsActive => SelectedTab == 6;

    public int ActiveViewIndex
    {
        get => SelectedTab;
        set
        {
            if (value >= 0 && value <= 6)
                SelectedTab = value;
        }
    }

    public void UpdateConnectionStatus()
    {
        if (_authService.IsConnected)
        {
            IsXboxConnected = true;
            _connectionStatusKey = "Main.StatusConnected";
        }
        else if (IsSearchingXbox)
        {
            IsXboxConnected = false;
            _connectionStatusKey = "DesktopStartup.SearchingXbox";
        }
        else if (SettingsService.Current.XboxConnection.IsConfigured)
        {
            IsXboxConnected = false;
            _connectionStatusKey = "Main.StatusDisconnected";
        }
        else
        {
            IsXboxConnected = false;
            _connectionStatusKey = "Main.StatusNotConfigured";
        }
        ConnectionStatusText = Loc.T(_connectionStatusKey);
        Logger.Debug($"Connection status updated: {ConnectionStatusText}");
    }

    private void UpdateActiveView()
    {
        OnPropertyChanged(nameof(ActiveViewIndex));
    }

    [RelayCommand]
    private void OpenAbout()
    {
        Logger.Info("About dialog opened");
        ShowAboutAction?.Invoke();
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        Logger.Info("Connect button clicked — opening connection dialog");
        if (ShowConnectAction is null)
        {
            Logger.Warn("ShowConnectAction not set, cannot connect");
            return;
        }

        IsConnecting = true;
        bool result;
        try
        {
            result = await ShowConnectAction();
        }
        finally
        {
            IsConnecting = false;
        }

        if (result)
        {
            IsXboxConnected = true;
            _authService.MarkConnected();
            _connectionStatusKey = "Main.StatusConnected";
            ConnectionStatusText = Loc.T(_connectionStatusKey);
            Logger.Info("Xbox connection established from MainViewModel");
        }
        else
        {
            Logger.Info("Xbox connection failed or cancelled");
        }
    }

    [RelayCommand]
    private void Disconnect()
    {
        Logger.Info("Disconnect button clicked");
        _authService.Disconnect();
        UpdateConnectionStatus();
        Logger.Info("Xbox disconnected");
    }
}
