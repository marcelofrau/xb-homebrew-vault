#nullable enable
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.ViewModels;

public partial class CrashDataViewModel : ObservableObject
{
    private readonly IXboxAuthService _authService;
    private readonly IXboxSystemService _systemService;

    public CrashDataViewModel(IXboxAuthService authService, IXboxSystemService systemService)
    {
        _authService = authService;
        _systemService = systemService;
        CrashDumps.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasCrashDumps));
        };
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Cursor))]
    private bool _isLoading;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private bool _crashDumpEnabled;

    public ObservableCollection<CrashDumpInfo> CrashDumps { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCrashDumpSelected))]
    private CrashDumpInfo? _selectedCrashDump;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Cursor))]
    private bool _isRefreshing;

    public Cursor? Cursor => (IsLoading || IsRefreshing) ? (_appStartingCursor ??= new(StandardCursorType.AppStarting)) : null;

    private static Cursor? _appStartingCursor;

    public bool IsCrashDumpSelected => SelectedCrashDump is not null;
    public bool HasCrashDumps => CrashDumps.Count > 0;

    public void Initialize()
    {
        if (!_authService.IsConnected) return;
        _ = LoadAllAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsRefreshing = true;
        StatusMessage = null;
        await LoadAllAsync();
        IsRefreshing = false;
    }

    private async Task LoadAllAsync()
    {
        StatusMessage = null;

        try
        {
            var controlJson = await _systemService.GetCrashControlAsync();
            if (controlJson is not null)
            {
                try
                {
                    var control = JsonSerializer.Deserialize<CrashControlInfo>(controlJson);
                    CrashDumpEnabled = control?.CrashDumpEnabled ?? false;
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Failed to parse crash control info: {ex.Message}");
                    CrashDumpEnabled = false;
                }
            }

            var json = await _systemService.GetCrashDumpsAsync();
            if (json is null)
            {
                StatusMessage = Loc.T("CrashData.Error.GetDumpsUnavailable");
                CrashDumps.Clear();
                return;
            }

            var resp = JsonSerializer.Deserialize<CrashDumpListResponse>(json);
            if (resp?.CrashDumps is null || resp.CrashDumps.Count == 0)
            {
                CrashDumps.Clear();
                StatusMessage = Loc.T("CrashData.Empty");
                return;
            }

            CrashDumps.Clear();
            foreach (var d in resp.CrashDumps.OrderByDescending(d => d.CreatedAt))
                CrashDumps.Add(d);
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.T("CrashData.Error.LoadFailed");
            Logger.Error(ex, "LoadCrashData failed");
        }
    }

    [RelayCommand]
    private async Task ToggleCrashDumpAsync()
    {
        try
        {
            var ok = await _systemService.SetCrashControlAsync(!CrashDumpEnabled);
            if (ok)
            {
                CrashDumpEnabled = !CrashDumpEnabled;
                StatusMessage = CrashDumpEnabled
                    ? Loc.T("CrashData.Enabled")
                    : Loc.T("CrashData.Disabled");
            }
            else
            {
                StatusMessage = Loc.T("CrashData.Error.ToggleFailed");
            }
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.T("CrashData.Error.ToggleException");
            Logger.Error(ex, "ToggleCrashDump failed");
        }
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        if (SelectedCrashDump is null) return;

        var name = SelectedCrashDump.FileName ?? "unknown";

        try
        {
            var ok = await _systemService.DeleteCrashDumpAsync(name);
            if (ok)
            {
                CrashDumps.Remove(SelectedCrashDump);
                SelectedCrashDump = null;
                StatusMessage = Loc.F("CrashData.Deleted", name);
            }
            else
            {
                StatusMessage = Loc.F("CrashData.Error.DeleteFailed", name);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.F("CrashData.Error.DeleteException", name);
            Logger.Error(ex, $"DeleteCrashDump failed for {name}");
        }
    }

    [RelayCommand]
    private async Task DeleteAllAsync()
    {
        CrashDumpInfo[] all;
        lock (CrashDumps)
        {
            all = CrashDumps.ToArray();
        }

        var deleted = 0;
        foreach (var d in all)
        {
            var name = d.FileName ?? "unknown";
            try
            {
                var ok = await _systemService.DeleteCrashDumpAsync(name);
                if (ok)
                {
                    CrashDumps.Remove(d);
                    deleted++;
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"DeleteCrashDump failed for {name}");
            }
        }

        SelectedCrashDump = null;
        StatusMessage = deleted > 0
            ? Loc.F("CrashData.DeletedCount", deleted)
            : Loc.T("CrashData.NoneDeleted");
    }
}
