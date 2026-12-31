#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XBVault.Models;
using XBVault.Services;
using Avalonia.Input;

namespace XBVault.ViewModels;

public partial class SystemInfoViewModel : ObservableObject
{
    private const string IconBase = "avares://XBVault/Assets/Views/SystemInfoWindow/";

    private readonly IXboxAuthService _authService;
    private readonly IXboxSystemService _systemService;

    public SystemInfoViewModel(IXboxAuthService authService, IXboxSystemService systemService)
    {
        _authService = authService;
        _systemService = systemService;
    }

    public void Initialize()
    {
        if (!_authService.IsConnected) return;
        _ = RefreshCommand.ExecuteAsync(null);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Cursor))]
    private bool _isLoading;

    public Cursor? Cursor => IsLoading ? AppStartingCursor : null;

    private static readonly Cursor AppStartingCursor = new(StandardCursorType.AppStarting);

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string? _machineName;

    [ObservableProperty]
    private string? _headerSubtitle;

    [ObservableProperty]
    private string? _osVersion;

    [ObservableProperty]
    private string? _devkitCertText;

    [ObservableProperty]
    private string? _lastUpdated;

    [ObservableProperty]
    private string? _consoleType;

    [ObservableProperty]
    private string? _osEdition;

    [ObservableProperty]
    private string? _devMode;

    [ObservableProperty]
    private string? _consoleId;

    [ObservableProperty]
    private string? _serialNumber;

    [ObservableProperty]
    private string? _deviceId;

    [ObservableProperty]
    private IReadOnlyList<SystemInfoCard> _cards = [];

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        HasError = false;
        StatusMessage = null;

        try
        {
            var consoleTask = _systemService.GetConsoleInfoAsync();
            var machineTask = _systemService.GetMachineNameAsync();
            var settingsTask = _systemService.GetXboxSettingsAsync();
            await Task.WhenAll(consoleTask, machineTask, settingsTask);
            var console = await consoleTask;
            var machine = await machineTask;
            var settings = await settingsTask;

            if (console is null && machine is null && settings.Count == 0)
            {
                StatusMessage = Loc.T("SystemInfo.Error.GetFailed");
                HasError = true;
                return;
            }

            Apply(console, machine, settings);
            LastUpdated = Loc.F("SystemInfo.UpdatedAt", DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.T("SystemInfo.Error.Failed");
            HasError = true;
            Logger.Error(ex, "RefreshSystemInfo failed");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void Apply(ConsoleInfo? console, string? machine, IReadOnlyList<XboxSetting> settings)
    {
        string Fallback(string? v) => string.IsNullOrWhiteSpace(v) ? "—" : v;

        MachineName = Fallback(machine ?? settings.FirstOrDefault(s => s.Name == "Hostname")?.Value);
        HeaderSubtitle = string.Join("  ·  ", new[]
        {
            console?.OsEdition,
            console?.ConsoleType,
            console?.DevMode
        }.Where(v => !string.IsNullOrWhiteSpace(v)));
        if (string.IsNullOrWhiteSpace(HeaderSubtitle))
            HeaderSubtitle = null;

        OsVersion = Fallback(console?.OsVersion);

        ConsoleType = Fallback(console?.ConsoleType);
        OsEdition = Fallback(console?.OsEdition);
        DevMode = Fallback(console?.DevMode);
        ConsoleId = Fallback(console?.ConsoleId);
        SerialNumber = Fallback(console?.SerialNumber);
        DeviceId = Fallback(console?.DeviceId);

        if (console?.DevkitCertExpiration is { } exp)
        {
            var days = (exp - DateTimeOffset.UtcNow).Days;
            DevkitCertText = days >= 0
                ? Loc.F("SystemInfo.DevModeUntil", exp.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), days)
                : Loc.F("SystemInfo.DevModeExpired", exp.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            DevkitCertText = "—";
        }

        var byName = settings.ToDictionary(s => s.Name ?? "", StringComparer.OrdinalIgnoreCase);
        string? GetVal(string name) =>
            byName.TryGetValue(name, out var s) && !string.IsNullOrWhiteSpace(s?.Value) ? s!.Value : null;
        bool? GetBool(string name) => bool.TryParse(GetVal(name), out var b) ? b : null;

        SystemInfoRow Row(string label, string? value) =>
            new(label, string.IsNullOrWhiteSpace(value) ? "—" : value, SystemInfoRowBadge.None);
        SystemInfoRow Toggle(string label, bool? on) =>
            on is bool b
                ? new SystemInfoRow(label, b ? Loc.T("SystemInfo.On") : Loc.T("SystemInfo.Off"), b ? SystemInfoRowBadge.Positive : SystemInfoRowBadge.Negative)
                : new SystemInfoRow(label, "—", SystemInfoRowBadge.None);
        SystemInfoRow Accent(string label, string value) =>
            new(label, string.IsNullOrWhiteSpace(value) ? "—" : value, SystemInfoRowBadge.Highlight);

        Cards =
        [
            new SystemInfoCard(Loc.T("SystemInfo.Card.Display"), IconBase + "systeminfo-display-20.png",
            [
                Accent(Loc.T("SystemInfo.Row.TvResolution"), GetVal("TvResolution") ?? "—"),
                Row(Loc.T("SystemInfo.Row.ColorDepth"), GetVal("ColorDepth")),
                Row(Loc.T("SystemInfo.Row.ColorSpace"), GetVal("ColorSpace")),
                Row(Loc.T("SystemInfo.Row.Connection"), GetVal("DisplayConnection")),
                Toggle("4K", GetBool("Allow4K")),
                Toggle("HDR", GetBool("AllowHDR")),
                Toggle("VRR", GetBool("AllowVRR")),
                Toggle("Dolby Vision", GetBool("AllowDolbyVision")),
                Toggle("YCC 4:2:2", GetBool("AllowYCC")),
                Toggle(Loc.T("SystemInfo.Row.AutoLowLatency"), GetBool("AllowAutoLowLatency"))
            ]),

            new SystemInfoCard(Loc.T("SystemInfo.Card.Audio"), IconBase + "systeminfo-audio-20.png",
            [
                Row(Loc.T("SystemInfo.Row.HdmiAudio"), GetVal("HDMIAudio")),
                Row(Loc.T("SystemInfo.Row.HeadsetFormat"), GetVal("HeadsetFormat")),
                Toggle(Loc.T("SystemInfo.Row.AudioPassthrough"), GetBool("AllowPassthrough")),
                Toggle(Loc.T("SystemInfo.Row.MuteMediaAudio"), GetBool("MuteNotifyForMedia")),
                Toggle(Loc.T("SystemInfo.Row.MuteNotifications"), GetBool("MuteNotifyForGeneral")),
                Toggle(Loc.T("SystemInfo.Row.MutedWithHeadset"), GetBool("IsHdaudioMutedWithHeadset")),
                Toggle(Loc.T("SystemInfo.Row.MonoOutput"), GetBool("MonoOutput"))
            ]),

            new SystemInfoCard(Loc.T("SystemInfo.Card.Power"), IconBase + "systeminfo-power-20.png",
            [
                Row(Loc.T("SystemInfo.Row.PowerMode"), GetVal("PowerMode")),
                Toggle(Loc.T("SystemInfo.Row.AutoBoot"), GetBool("AutoBoot")),
                Toggle(Loc.T("SystemInfo.Row.AlwaysOn"), GetBool("AlwaysOn")),
                Row(Loc.T("SystemInfo.Row.ShutdownTimeout"), GetVal("ShutdownTimeout")),
                Row(Loc.T("SystemInfo.Row.DimTimeout"), GetVal("DimTimeout"))
            ]),

            new SystemInfoCard(Loc.T("SystemInfo.Card.Network"), IconBase + "systeminfo-network-20.png",
            [
                Row(Loc.T("SystemInfo.Row.Hostname"), GetVal("Hostname")),
                Row(Loc.T("SystemInfo.Row.WirelessRadio"), GetVal("WirelessRadioSettings")),
                Row(Loc.T("SystemInfo.Row.DefaultPort"), GetVal("DesiredPreferredLocalUDPMultiplayerPort")),
                Row(Loc.T("SystemInfo.Row.CurrentPort"), GetVal("CurrentPreferredLocalUDPMultiplayerPort"))
            ]),

            new SystemInfoCard(Loc.T("SystemInfo.Card.SystemUser"), IconBase + "systeminfo-devkit-20.png",
            [
                Row(Loc.T("SystemInfo.Row.SandboxId"), GetVal("SandboxId")),
                Row(Loc.T("SystemInfo.Row.Region"), GetVal("GeographicRegion")),
                Row(Loc.T("SystemInfo.Row.Language"), GetVal("PreferredLanguages")),
                Row(Loc.T("SystemInfo.Row.TimeZone"), GetVal("TimeZone")),
                Row(Loc.T("SystemInfo.Row.DefaultBehavior"), GetVal("DefaultBehavior")),
                Row(Loc.T("SystemInfo.Row.AutoSignInUser"), GetVal("AutoSignInUser"))
            ]),

            new SystemInfoCard(Loc.T("SystemInfo.Card.DevKit"), IconBase + "systeminfo-devkit-20.png",
            [
                Row(Loc.T("SystemInfo.Row.DevMode"), console?.DevMode),
                Accent(Loc.T("SystemInfo.Row.DevHostExpiration"), DevkitCertText)
            ])
        ];
    }
}
