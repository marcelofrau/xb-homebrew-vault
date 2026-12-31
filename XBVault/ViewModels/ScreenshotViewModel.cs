#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XBVault.Services;
using Avalonia.Input;

namespace XBVault.ViewModels;

public partial class ScreenshotViewModel : ObservableObject, IDisposable
{
    private readonly IXboxSystemService _systemService;
    private CancellationTokenSource? _liveCts;

    public void Dispose()
    {
        _liveCts?.Cancel();
        _liveCts?.Dispose();
        GC.SuppressFinalize(this);
    }

    public ScreenshotViewModel(IXboxSystemService systemService)
    {
        _systemService = systemService;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Cursor))]
    private bool _isCapturing;

    [ObservableProperty]
    private Bitmap? _screenshotImage;

    public bool HasScreenshot => ScreenshotImage is not null;

    partial void OnScreenshotImageChanged(Bitmap? value)
    {
        OnPropertyChanged(nameof(HasScreenshot));
    }

    public enum StatusSeverity { None, Success, Error, Info }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    [NotifyPropertyChangedFor(nameof(IsStatusSuccess))]
    [NotifyPropertyChangedFor(nameof(IsStatusError))]
    [NotifyPropertyChangedFor(nameof(IsStatusInfo))]
    [NotifyPropertyChangedFor(nameof(StatusIconPath))]
    [NotifyPropertyChangedFor(nameof(StatusForeground))]
    [NotifyPropertyChangedFor(nameof(StatusBackground))]
    [NotifyPropertyChangedFor(nameof(StatusBorderBrush))]
    private StatusSeverity _statusType;

    [ObservableProperty]
    private string? _statusMessage;

    public bool HasStatus => StatusType != StatusSeverity.None;
    public bool IsStatusSuccess => StatusType == StatusSeverity.Success;
    public bool IsStatusError => StatusType == StatusSeverity.Error;
    public bool IsStatusInfo => StatusType == StatusSeverity.Info;

    public string StatusIconPath => StatusType switch
    {
        StatusSeverity.Success => "avares://XBVault/Assets/Views/FileExplorerView/fileexplorer-status-success-20.png",
        StatusSeverity.Error => "avares://XBVault/Assets/Views/FileExplorerView/fileexplorer-status-error-20.png",
        StatusSeverity.Info => "avares://XBVault/Assets/Views/FileExplorerView/fileexplorer-status-info-20.png",
        _ => string.Empty
    };

    public string StatusForeground => StatusType switch
    {
        StatusSeverity.Success => "#55FF55",
        StatusSeverity.Error => "#FF5555",
        StatusSeverity.Info => "#3399FF",
        _ => "Transparent"
    };

    public string StatusBackground => StatusType switch
    {
        StatusSeverity.Success => "#3355FF55",
        StatusSeverity.Error => "#33FF5555",
        StatusSeverity.Info => "#333399FF",
        _ => "Transparent"
    };

    public string StatusBorderBrush => StatusType switch
    {
        StatusSeverity.Success => "#5555FF55",
        StatusSeverity.Error => "#55FF5555",
        StatusSeverity.Info => "#553399FF",
        _ => "Transparent"
    };

    public List<string> IntervalOptions { get; } =
        ["0.8s", "1.0s", "1.5s", "2.0s", "2.5s", "3.0s", "3.5s", "4.0s", "4.5s", "5.0s"];

    [ObservableProperty]
    private string _selectedInterval = "1.0s";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveButtonText))]
    [NotifyPropertyChangedFor(nameof(Cursor))]
    private bool _isLiveCapturing;

    public Cursor? Cursor => (IsCapturing || IsLiveCapturing) ? (_appStartingCursor ??= new(StandardCursorType.AppStarting)) : null;

    private static Cursor? _appStartingCursor;

    public string LiveButtonText => IsLiveCapturing ? Loc.T("Screenshot.StopLive") : Loc.T("Screenshot.StartLive");

    public Func<Stream, Task<string?>>? SaveScreenshotDialog { get; set; }

    public void Cleanup()
    {
        _liveCts?.Cancel();
    }

    private async Task<byte[]?> CaptureAsync(CancellationToken ct)
    {
        return await _systemService.CaptureScreenshotAsync(ct);
    }

    [RelayCommand]
    private async Task CaptureScreenshotAsync()
    {
        if (IsLiveCapturing) return;

        IsCapturing = true;
        StatusMessage = null;
        StatusType = StatusSeverity.None;

        var data = await _systemService.CaptureScreenshotAsync();
        if (data is null)
        {
            StatusMessage = Loc.T("Screenshot.NotAvailable");
            StatusType = StatusSeverity.Info;
            IsCapturing = false;
            return;
        }

        try
        {
            using var ms = new MemoryStream(data);
            var bitmap = new Bitmap(ms);

            await XBVault.Helpers.UIHelpers.RunOnUIAsync(() =>
            {
                ScreenshotImage?.Dispose();
                ScreenshotImage = bitmap;
                return Task.CompletedTask;
            });
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.T("Screenshot.Failed");
            StatusType = StatusSeverity.Error;
            Logger.Error(ex, "CaptureScreenshot failed");
        }
        finally
        {
            IsCapturing = false;
        }
    }

    [RelayCommand]
    private void ToggleLiveCapture()
    {
        if (IsLiveCapturing)
        {
            _liveCts?.Cancel();
            return;
        }

        IsLiveCapturing = true;
        IsCapturing = false;
        StatusMessage = null;
        StatusType = StatusSeverity.None;

        _liveCts?.Dispose();
        _liveCts = new CancellationTokenSource();

        _ = RunLiveCaptureAsync(_liveCts.Token);
    }

    private async Task RunLiveCaptureAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var msDelay = (int)(double.Parse(SelectedInterval.TrimEnd('s'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture) * 1000);
                await Task.Delay(msDelay, token);
                token.ThrowIfCancellationRequested();

                var data = await CaptureAsync(token);
                if (data is not null)
                {
                    try
                    {
                        using var ms = new MemoryStream(data);
                        var bitmap = new Bitmap(ms);

                        await XBVault.Helpers.UIHelpers.RunOnUIAsync(() =>
                        {
                            ScreenshotImage?.Dispose();
                            ScreenshotImage = bitmap;
                            return Task.CompletedTask;
                        });
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, "Live capture frame failed");
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            await XBVault.Helpers.UIHelpers.RunOnUIAsync(() =>
            {
                IsLiveCapturing = false;
                return Task.CompletedTask;
            });
        }
    }

    [RelayCommand]
    private async Task SaveScreenshotAsync()
    {
        if (ScreenshotImage is null) return;
        if (SaveScreenshotDialog is null) return;

        using var ms = new MemoryStream();
        ScreenshotImage.Save(ms);
        ms.Position = 0;

        var path = await SaveScreenshotDialog(ms);
        if (!string.IsNullOrWhiteSpace(path))
        {
            StatusMessage = Loc.F("Screenshot.SavedTo", path);
            StatusType = StatusSeverity.Success;
        }
    }
}
