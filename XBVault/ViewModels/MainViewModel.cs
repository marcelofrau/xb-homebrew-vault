#nullable enable
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using XBVault.Services;

namespace XBVault.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IXboxAuthService _authService;

    private static readonly string[] TabNames = ["Browse", "Installed", "FileExplorer", "Tools", "Inspector", "Settings", "Logs"];

    public MainViewModel(IXboxAuthService authService)
    {
        _authService = authService;
        _authService.ConnectionChanged += OnConnectionChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        Logger.Debug("MainViewModel initialized");
        UpdateConnectionStatus();
    }

    private string _connectionStatusKey = "Main.StatusNotConfigured";

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ConnectionStatusText = Loc.T(_connectionStatusKey);
    }

    private void OnConnectionChanged(bool connected)
    {
        IsXboxConnected = connected;
        _connectionStatusKey = connected ? "Main.StatusConnected" : "Main.StatusDisconnected";
        ConnectionStatusText = Loc.T(_connectionStatusKey);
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
        if (_authService.IsConfigured)
        {
            IsXboxConnected = true;
            _connectionStatusKey = "Main.StatusConnected";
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
