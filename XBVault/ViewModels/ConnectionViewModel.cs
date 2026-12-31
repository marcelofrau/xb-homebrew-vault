#nullable enable
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XBVault.Services;

namespace XBVault.ViewModels;

public partial class ConnectionViewModel : ObservableObject, IDisposable
{
    private readonly IXboxAuthService _authService;
    private readonly IXboxNetworkService _networkService;
    private CancellationTokenSource? _cts;

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        GC.SuppressFinalize(this);
    }
    private static readonly Random _memeRng = new();
    private const int DialToneDelayMs = 300;
    private const int ModemInitDelayMs = 500;
    private const int DialingDelayMs = 400;
    private const int CarrierDelayMs = 600;
    private const int LinkSpeedDelayMs = 300;
    private const int ConnectDisplayDelayMs = 250;
    private const int ProtocolDisplayDelayMs = 250;
    private const int TcpHandshakeDelayMs = 300;
    private const int NegotiateDelayMs = 350;
    private const int AuthDelayMs = 350;
    private const int NetworkConfigDelayMs = 350;
    private const int SessionInitDelayMs = 350;

    private string[] _cortanaLines = [];
    private string[] _allLines = [];

    public ConnectionViewModel(IXboxAuthService authService, IXboxNetworkService networkService)
    {
        _authService = authService;
        _networkService = networkService;
        LoadMemeLines();
        Logger.Debug("ConnectionViewModel initialized");
    }

    private void LoadMemeLines()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://XBVault/Assets/Views/ConnectionWindow/backchannel-packets.json"));
            var dict = JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream);
            if (dict is null) return;
            _cortanaLines = dict.GetValueOrDefault("transmissions", []);
            _allLines = [.. dict.GetValueOrDefault("handshakeNoise", []),
                         .. dict.GetValueOrDefault("cheatCodes", []),
                         .. dict.GetValueOrDefault("copypasta", []),
                         .. dict.GetValueOrDefault("stackTraces", [])];
        }
        catch (Exception ex)
        {
            Logger.Warn($"LoadMemeLines: failed to load — {ex.Message}");
        }
    }

    public ObservableCollection<string> OutputLines { get; } = new ObservableCollection<string>();

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    [NotifyPropertyChangedFor(nameof(Cursor))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    private bool _isSuccess;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    private bool _isFailed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    private bool _isCancelled;

    public bool IsActive => !IsRunning && !IsSuccess && !IsFailed && !IsCancelled;

    public Cursor? Cursor => IsRunning ? (_waitCursor ??= new(StandardCursorType.Wait)) : null;

    private static Cursor? _waitCursor;

    public event Action<bool>? Completed;
    public Action? CloseAction { get; set; }

    /// <summary>
    /// When true the dialog starts dialing as soon as it opens. Only detail
    /// views set it after the user clicked Connect; opening the dialog
    /// normally must never auto-connect.
    /// </summary>
    public bool AutoStartOnOpen { get; init; }

    private void AddLine(string text)
    {
        OutputLines.Add(text);
        Logger.Info(text);
    }

    private async Task<string?> TryGetLinkSpeedAsync()
    {
        try
        {
            var json = await _networkService.GetNetworkConfigAsync();
            if (json is null) return null;

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Adapters", out var adapters))
                return null;

            foreach (var a in adapters.EnumerateArray())
            {
                if (a.TryGetProperty("LinkSpeed", out var s))
                    return s.GetString();
                if (a.TryGetProperty("Speed", out var s2))
                    return s2.GetString();
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"TryGetLinkSpeedAsync: failed to parse: {ex.Message}");
        }
        return null;
    }

    private async Task MaybeMeme(CancellationToken ct)
    {
        if (_memeRng.NextDouble() >= 0.5 || _allLines.Length == 0) return;
        var count = _memeRng.Next(1, 3);
        for (int i = 0; i < count; i++)
        {
            await Task.Delay(_memeRng.Next(150, 400), ct);
            AddLine(_allLines[_memeRng.Next(_allLines.Length)]);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        IsCancelled = true;
        if (IsRunning)
        {
            _cts?.Cancel();
        }
        else
        {
            AddLine(Loc.T("Connection.Cancelled"));
            CloseAction?.Invoke();
        }
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (IsRunning) return;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        IsRunning = true;
        IsSuccess = false;
        IsFailed = false;
        Progress = 0;
        OutputLines.Clear();

        var settings = SettingsService.Current.XboxConnection;

        try
        {
            AddLine("ATDT " + settings.Address);
            await Task.Delay(DialToneDelayMs, ct);
            await MaybeMeme(ct);

            AddLine(Loc.T("Connection.InitializingModem"));
            Progress = 0.1;
            await Task.Delay(ModemInitDelayMs, ct);
            await MaybeMeme(ct);

            AddLine(Loc.F("Connection.Dialing", settings.BaseUrl));
            await Task.Delay(DialingDelayMs, ct);

            AddLine(Loc.T("Connection.WaitingForCarrier"));
            Progress = 0.25;
            await Task.Delay(CarrierDelayMs, ct);
            await MaybeMeme(ct);

            var baseUrl = settings.BaseUrl;
            var pw = string.IsNullOrEmpty(settings.EncryptedPassword)
                ? "" : CryptoService.Deobfuscate(settings.EncryptedPassword);

            if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(settings.Username) || string.IsNullOrEmpty(pw))
            {
                AddLine("");
                AddLine(Loc.T("Connection.NotConfiguredTitle"));
                AddLine(Loc.T("Connection.NotConfiguredHint"));
                IsFailed = true;
                return;
            }

            _authService.Configure(baseUrl, settings.Username, pw);

            var result = await _authService.TestConnectionAsync(ct);

            if (result.IsCancelled || ct.IsCancellationRequested)
            {
                AddLine("");
                AddLine(Loc.T("Connection.Cancelled"));
                IsFailed = true;
            }
            else if (result.Success)
            {
                var linkSpeed = await TryGetLinkSpeedAsync();

                AddLine("");
                if (_cortanaLines.Length > 0)
                    AddLine(_cortanaLines[_memeRng.Next(_cortanaLines.Length)]);
                Progress = 0.3;
                await Task.Delay(LinkSpeedDelayMs, ct);
                await MaybeMeme(ct);

                AddLine("CONNECT " + (linkSpeed ?? "1 Gbps"));
                Progress = 0.35;
                await Task.Delay(ConnectDisplayDelayMs, ct);

                AddLine("Protocol: TCP/IP");
                Progress = 0.4;
                await Task.Delay(ProtocolDisplayDelayMs, ct);

                AddLine(Loc.T("Connection.TcpHandshake"));
                Progress = 0.45;
                await Task.Delay(TcpHandshakeDelayMs, ct);
                await MaybeMeme(ct);

                AddLine(Loc.T("Connection.NegotiatingHandshake"));
                Progress = 0.5;
                await Task.Delay(NegotiateDelayMs, ct);
                await MaybeMeme(ct);

                AddLine(Loc.T("Connection.Authenticating"));
                Progress = 0.65;
                await Task.Delay(AuthDelayMs, ct);

                AddLine(Loc.T("Connection.ObtainingNetworkConfig"));
                Progress = 0.8;
                await Task.Delay(NetworkConfigDelayMs, ct);

                AddLine(Loc.T("Connection.InitializingSession"));
                Progress = 0.9;
                await Task.Delay(SessionInitDelayMs, ct);

                AddLine("");
                AddLine(Loc.T("Connection.Connected"));
                AddLine(Loc.F("Connection.LinkEstablished", baseUrl));
                Progress = 1.0;
                IsSuccess = true;
                _authService.MarkConnected();
            }
            else
            {
                AddLine("");
                var detail = result.ErrorDetail ?? Loc.T("Connection.UnknownError");
                var dialup = MapDialupError(detail);
                AddLine(dialup + " — " + detail);
                IsFailed = true;
            }
        }
        catch (OperationCanceledException)
        {
            AddLine("");
            AddLine(Loc.T("Connection.Cancelled"));
            IsFailed = true;
        }
        finally
        {
            IsRunning = false;
            Completed?.Invoke(IsSuccess);
        }
    }

    internal static string MapDialupError(string detail) => detail switch
    {
        string s when s.Contains("timed out", StringComparison.OrdinalIgnoreCase) => Loc.T("Connection.Error.NoAnswer"),
        string s when s.Contains("refused", StringComparison.OrdinalIgnoreCase) => Loc.T("Connection.Error.BusySignal"),
        string s when s.Contains("unreachable", StringComparison.OrdinalIgnoreCase) => Loc.T("Connection.Error.NumberDisconnected"),
        string s when s.Contains("DNS", StringComparison.OrdinalIgnoreCase) || s.Contains("resolve", StringComparison.OrdinalIgnoreCase) => Loc.T("Connection.Error.InvalidNumber"),
        string s when s.Contains("401", StringComparison.OrdinalIgnoreCase) => Loc.T("Connection.Error.PasswordRejected"),
        string s when s.Contains("403", StringComparison.OrdinalIgnoreCase) => Loc.T("Connection.Error.AccessDenied"),
        string s when s.Contains("404", StringComparison.OrdinalIgnoreCase) => Loc.T("Connection.Error.NotFound"),
        _ => Loc.T("Connection.Error.NoCarrier")
    };
}
