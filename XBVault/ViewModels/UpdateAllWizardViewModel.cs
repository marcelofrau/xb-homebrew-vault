#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XBVault.Helpers;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.ViewModels;

public enum UpdateAllItemStatus
{
    Pending,
    Updating,
    Succeeded,
    Failed,
    Cancelled,
    SkippedMigration
}

public partial class UpdateAllItem : ObservableObject
{
    public CatalogItem Catalog { get; }
    public InstalledPackage Installed { get; }
    public string Name => Catalog.Name;
    public string InstalledVersion { get; }
    public string AvailableVersion { get; }
    public string VersionSummary => $"{InstalledVersion} → {AvailableVersion}";
    public bool NeedsMigration { get; }
    public bool CanSelect => !NeedsMigration;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    [NotifyPropertyChangedFor(nameof(IsPending))]
    [NotifyPropertyChangedFor(nameof(IsUpdating))]
    [NotifyPropertyChangedFor(nameof(IsSucceeded))]
    [NotifyPropertyChangedFor(nameof(IsFailed))]
    [NotifyPropertyChangedFor(nameof(IsCancelled))]
    [NotifyPropertyChangedFor(nameof(IsSkippedMigration))]
    private UpdateAllItemStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusDetail))]
    private string? _statusDetail;

    public bool HasStatusDetail => !string.IsNullOrWhiteSpace(StatusDetail);
    public bool IsPending => Status == UpdateAllItemStatus.Pending;
    public bool IsUpdating => Status == UpdateAllItemStatus.Updating;
    public bool IsSucceeded => Status == UpdateAllItemStatus.Succeeded;
    public bool IsFailed => Status == UpdateAllItemStatus.Failed;
    public bool IsCancelled => Status == UpdateAllItemStatus.Cancelled;
    public bool IsSkippedMigration => Status == UpdateAllItemStatus.SkippedMigration;

    public string StatusLabel => Status switch
    {
        UpdateAllItemStatus.Pending => "Pending",
        UpdateAllItemStatus.Updating => "Updating...",
        UpdateAllItemStatus.Succeeded => "Updated",
        UpdateAllItemStatus.Failed => "Failed",
        UpdateAllItemStatus.Cancelled => "Cancelled",
        UpdateAllItemStatus.SkippedMigration => "Manual migration",
        _ => string.Empty
    };

    public UpdateAllItem(
        CatalogItem catalog,
        InstalledPackage installed,
        bool needsMigration)
    {
        Catalog = catalog;
        Installed = installed;
        InstalledVersion = string.IsNullOrWhiteSpace(installed.Version) ? "?" : installed.Version;
        AvailableVersion = string.IsNullOrWhiteSpace(catalog.Version) ? "?" : catalog.Version;
        NeedsMigration = needsMigration;
        _isSelected = !needsMigration;
        _status = needsMigration ? UpdateAllItemStatus.SkippedMigration : UpdateAllItemStatus.Pending;
        _statusDetail = needsMigration
            ? "Legacy package identity — update individually to migrate save data safely."
            : null;
    }
}

/// <summary>
/// Multi-step wizard that scans installed packages for catalog updates, lets the user
/// review and confirm the batch, installs updates sequentially while preserving local
/// data, and reports a per-app summary.
/// </summary>
public partial class UpdateAllWizardViewModel : ObservableObject, IDisposable
{
    private readonly IXboxAuthService _authService;
    private readonly IXboxPackageService _packageService;
    private readonly PackageInstallService _installService;
    private readonly VersionCheckerService _versionChecker;
    private CancellationTokenSource? _updateCts;
    private bool _disposed;

    public Action? CloseAction { get; set; }
    public Action? OnUpdatesCompleted { get; set; }

    public ObservableCollection<UpdateAllItem> Items { get; } = [];
    public ObservableCollection<UpdateAllItem> SelectedItems { get; } = [];

    public UpdateAllWizardViewModel(
        IXboxAuthService authService,
        IXboxPackageService packageService,
        PackageInstallService installService,
        VersionCheckerService versionChecker)
    {
        _authService = authService;
        _packageService = packageService;
        _installService = installService;
        _versionChecker = versionChecker;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScanStep))]
    [NotifyPropertyChangedFor(nameof(IsSelectStep))]
    [NotifyPropertyChangedFor(nameof(IsConfirmStep))]
    [NotifyPropertyChangedFor(nameof(IsInstallStep))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyPropertyChangedFor(nameof(ShowNextButton))]
    [NotifyPropertyChangedFor(nameof(ShowStartButton))]
    [NotifyPropertyChangedFor(nameof(ShowFinishButton))]
    [NotifyPropertyChangedFor(nameof(ShowAbortButton))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    private int _currentStep;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Cursor))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    private bool _isScanning;

    [ObservableProperty]
    private string _scanStatusText = "Checking installed packages...";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScanError))]
    private string? _scanError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Cursor))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    [NotifyPropertyChangedFor(nameof(ShowAbortButton))]
    [NotifyPropertyChangedFor(nameof(ShowFinishButton))]
    private bool _isUpdating;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    [NotifyPropertyChangedFor(nameof(ShowAbortButton))]
    [NotifyPropertyChangedFor(nameof(ShowFinishButton))]
    [NotifyPropertyChangedFor(nameof(AllSucceeded))]
    [NotifyPropertyChangedFor(nameof(HasPartialFailure))]
    [NotifyPropertyChangedFor(nameof(AllFailedOrCancelled))]
    private bool _isComplete;

    [ObservableProperty]
    private bool _wasAborted;

    [ObservableProperty]
    private double _overallProgress;

    [ObservableProperty]
    private double _itemProgress;

    [ObservableProperty]
    private int _currentItemIndex;

    [ObservableProperty]
    private string _currentItemName = string.Empty;

    [ObservableProperty]
    private string _currentStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AllSucceeded))]
    [NotifyPropertyChangedFor(nameof(HasPartialFailure))]
    [NotifyPropertyChangedFor(nameof(AllFailedOrCancelled))]
    private int _succeededCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AllSucceeded))]
    [NotifyPropertyChangedFor(nameof(HasPartialFailure))]
    [NotifyPropertyChangedFor(nameof(AllFailedOrCancelled))]
    private int _failedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AllSucceeded))]
    [NotifyPropertyChangedFor(nameof(HasPartialFailure))]
    [NotifyPropertyChangedFor(nameof(AllFailedOrCancelled))]
    private int _cancelledCount;

    [ObservableProperty]
    private string _summaryTitle = string.Empty;

    [ObservableProperty]
    private string _summarySubtitle = string.Empty;

    public Cursor? Cursor => (IsScanning || IsUpdating) ? (_appStartingCursor ??= new(StandardCursorType.AppStarting)) : null;
    private static Cursor? _appStartingCursor;

    public bool IsScanStep => CurrentStep == 0;
    public bool IsSelectStep => CurrentStep == 1;
    public bool IsConfirmStep => CurrentStep == 2;
    public bool IsInstallStep => CurrentStep == 3;

    public bool HasScanError => !string.IsNullOrWhiteSpace(ScanError);
    public bool HasItems => Items.Count > 0;
    public bool HasNoUpdates => !IsScanning && Items.Count == 0 && !HasScanError;
    public int SelectableCount => Items.Count(i => i.CanSelect);
    public int SelectedCount => Items.Count(i => i.CanSelect && i.IsSelected);
    public int MigrationCount => Items.Count(i => i.NeedsMigration);
    public bool HasMigrationItems => MigrationCount > 0;
    public bool AllSelectableSelected => SelectableCount > 0 && SelectedCount == SelectableCount;
    public string SelectAllButtonText => AllSelectableSelected ? "Deselect All" : "Select All";
    public string SelectionSummary => SelectableCount == 0
        ? "No automatic updates selected"
        : $"{SelectedCount} of {SelectableCount} app(s) selected";
    public string ConfirmHeaderText => SelectedItems.Count == 1
        ? "Ready to update 1 app on your Xbox"
        : $"Ready to update {SelectedItems.Count} apps on your Xbox";
    public string StartButtonText => $"Update {SelectedItems.Count} App{(SelectedItems.Count == 1 ? "" : "s")}";
    public string UpdatingHeaderText => SelectedItems.Count == 0
        ? "Updating..."
        : $"Updating {CurrentItemIndex} of {SelectedItems.Count}: {CurrentItemName}";

    public bool CanGoBack => CurrentStep == 2 && !IsScanning && !IsUpdating && !IsComplete;
    public bool CanGoNext => CurrentStep switch
    {
        1 => !IsScanning && SelectedCount > 0,
        2 => !IsUpdating && SelectedItems.Count > 0,
        _ => false
    };
    public bool ShowNextButton => IsSelectStep;
    public bool ShowStartButton => IsConfirmStep;
    public bool ShowFinishButton => (IsInstallStep && IsComplete) || (IsSelectStep && !HasItems);
    public bool ShowAbortButton => IsInstallStep && IsUpdating;
    public bool CanCancel => !IsUpdating;

    public bool AllSucceeded => IsComplete && SucceededCount > 0 && FailedCount == 0 && CancelledCount == 0;
    public bool HasPartialFailure => IsComplete && SucceededCount > 0 && (FailedCount > 0 || CancelledCount > 0);
    public bool AllFailedOrCancelled => IsComplete && SucceededCount == 0;

    [RelayCommand]
    public async Task ScanAsync()
    {
        if (IsScanning || IsUpdating) return;

        DetachItemSubscriptions();
        Items.Clear();
        SelectedItems.Clear();
        ScanError = null;
        CurrentStep = 0;
        IsScanning = true;
        ScanStatusText = "Checking Xbox connection...";

        try
        {
            if (!_authService.IsConnected && !await _authService.EnsureConnectedAsync())
            {
                ScanError = "Not connected to Xbox. Connect to your console and try again.";
                CurrentStep = 1;
                NotifySelectionProperties();
                return;
            }

            if (!_versionChecker.HasCatalog)
            {
                ScanError = "Catalog is not loaded yet. Open Browse to load the catalog first.";
                CurrentStep = 1;
                NotifySelectionProperties();
                return;
            }

            ScanStatusText = "Fetching installed packages from Xbox...";
            var allInstalled = await _packageService.GetInstalledPackagesAsync();
            var userInstalled = allInstalled
                .Where(InstalledViewModel.ShouldDisplayInInstalledList)
                .ToList();

            ScanStatusText = "Comparing installed versions against catalog...";
            var resolved = _versionChecker.ResolveInstalledPackages(userInstalled, ignoreSuppression: true);

            var found = new List<UpdateAllItem>();
            foreach (var (_, (pkg, isOutdated)) in resolved)
            {
                if (!isOutdated) continue;

                var match = _versionChecker.ResolveCatalogMatch(pkg);
                if (match is null) continue;

                var catalog = match.Value.Item;
                var needsMigration = match.Value.IsLegacyIdentityAlias ||
                    (!string.IsNullOrWhiteSpace(catalog.PackageIdentity?.Name) &&
                     !PackageIdentityComparer.IsSameIdentity(
                         new PackageManifestIdentity(catalog.PackageIdentity.Name, catalog.PackageIdentity.Publisher),
                         pkg));

                found.Add(new UpdateAllItem(catalog, pkg, needsMigration));
            }

            foreach (var item in found.OrderBy(i => i.NeedsMigration).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            {
                item.PropertyChanged += OnItemPropertyChanged;
                Items.Add(item);
            }

            Logger.Info($"UpdateAllWizard: scan complete — {Items.Count} outdated ({SelectableCount} auto-updatable, {MigrationCount} manual migration)");
            CurrentStep = 1;
            NotifySelectionProperties();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "UpdateAllWizard: scan failed");
            ScanError = $"Scan failed: {ex.Message}";
            CurrentStep = 1;
            NotifySelectionProperties();
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UpdateAllItem.IsSelected))
            NotifySelectionProperties();
    }

    private void DetachItemSubscriptions()
    {
        foreach (var item in Items)
            item.PropertyChanged -= OnItemPropertyChanged;
    }

    private void NotifySelectionProperties()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasNoUpdates));
        OnPropertyChanged(nameof(SelectableCount));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(MigrationCount));
        OnPropertyChanged(nameof(HasMigrationItems));
        OnPropertyChanged(nameof(AllSelectableSelected));
        OnPropertyChanged(nameof(SelectAllButtonText));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(ShowFinishButton));
    }

    [RelayCommand]
    private void ToggleSelectAll()
    {
        var select = !AllSelectableSelected;
        foreach (var item in Items)
        {
            if (item.CanSelect)
                item.IsSelected = select;
        }
        NotifySelectionProperties();
    }

    [RelayCommand]
    private void GoBack()
    {
        if (CanGoBack)
            CurrentStep = 1;
    }

    [RelayCommand]
    private async Task GoNextAsync()
    {
        if (CurrentStep == 1)
        {
            if (SelectedCount == 0) return;
            SelectedItems.Clear();
            foreach (var item in Items.Where(i => i.CanSelect && i.IsSelected))
                SelectedItems.Add(item);

            OnPropertyChanged(nameof(ConfirmHeaderText));
            OnPropertyChanged(nameof(StartButtonText));
            CurrentStep = 2;
            return;
        }

        if (CurrentStep == 2)
        {
            if (SelectedItems.Count == 0) return;
            CurrentStep = 3;
            await RunUpdatesAsync();
        }
    }

    [RelayCommand]
    private void Abort()
    {
        if (!IsUpdating) return;
        WasAborted = true;
        CurrentStatusText = "Stopping after current operation...";
        Logger.Info("UpdateAllWizard: user requested abort");
        _updateCts?.Cancel();
    }

    [RelayCommand]
    private void Close()
    {
        if (IsUpdating) return;
        CloseAction?.Invoke();
    }

    [RelayCommand]
    private void Cancel()
    {
        if (IsUpdating) return;
        CloseAction?.Invoke();
    }

    private async Task RunUpdatesAsync()
    {
        if (IsUpdating || SelectedItems.Count == 0) return;

        IsUpdating = true;
        IsComplete = false;
        WasAborted = false;
        SucceededCount = 0;
        FailedCount = 0;
        CancelledCount = 0;
        OverallProgress = 0;
        ItemProgress = 0;
        CurrentItemIndex = 0;
        CurrentItemName = string.Empty;
        CurrentStatusText = "Starting updates...";

        foreach (var item in SelectedItems)
        {
            item.Status = UpdateAllItemStatus.Pending;
            item.StatusDetail = null;
        }

        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;
        var total = SelectedItems.Count;

        try
        {
            for (var i = 0; i < total; i++)
            {
                var item = SelectedItems[i];
                if (ct.IsCancellationRequested)
                {
                    MarkRemainingCancelled(i);
                    break;
                }

                CurrentItemIndex = i + 1;
                CurrentItemName = item.Name;
                OnPropertyChanged(nameof(UpdatingHeaderText));
                item.Status = UpdateAllItemStatus.Updating;
                item.StatusDetail = "Preparing download...";
                ItemProgress = 0;
                OverallProgress = (double)i / total;
                CurrentStatusText = $"Downloading {item.Name}...";

                var downloadUrl = item.Catalog.DownloadUrl;
                if (string.IsNullOrWhiteSpace(downloadUrl))
                {
                    item.Status = UpdateAllItemStatus.Failed;
                    item.StatusDetail = "No download URL available for this package.";
                    FailedCount++;
                    Logger.Warn($"UpdateAllWizard: skipping '{item.Name}' — no download URL");
                    continue;
                }

                var indexSnapshot = i;
                var progress = new Progress<InstallProgressInfo>(info =>
                {
                    var clamped = Math.Clamp(info.Total, 0, 1);
                    ItemProgress = clamped;
                    OverallProgress = (indexSnapshot + clamped) / total;
                    if (!string.IsNullOrWhiteSpace(info.Status))
                    {
                        CurrentStatusText = info.Status;
                        item.StatusDetail = info.Status;
                    }
                });

                try
                {
                    Logger.Info($"UpdateAllWizard: [{i + 1}/{total}] updating '{item.Name}' ({item.InstalledVersion} → {item.AvailableVersion})");
                    var result = await _installService.DownloadAndInstallAsync(item.Catalog, downloadUrl, progress, ct);

                    if (ct.IsCancellationRequested)
                    {
                        item.Status = UpdateAllItemStatus.Cancelled;
                        item.StatusDetail = "Cancelled by user.";
                        CancelledCount++;
                        MarkRemainingCancelled(i + 1);
                        break;
                    }

                    if (result.Success)
                    {
                        item.Status = UpdateAllItemStatus.Succeeded;
                        item.StatusDetail = $"Updated to {item.AvailableVersion}";
                        SucceededCount++;
                        _versionChecker.RecordUpdate(item.Catalog, item.Installed);
                        Logger.Info($"UpdateAllWizard: [{i + 1}/{total}] succeeded — {item.Name}");
                    }
                    else
                    {
                        item.Status = UpdateAllItemStatus.Failed;
                        item.StatusDetail = string.IsNullOrWhiteSpace(result.Message)
                            ? $"Failed ({result.Stage})"
                            : result.Message;
                        FailedCount++;
                        Logger.Warn($"UpdateAllWizard: [{i + 1}/{total}] failed — {item.Name}: {item.StatusDetail}");
                    }
                }
                catch (OperationCanceledException)
                {
                    item.Status = UpdateAllItemStatus.Cancelled;
                    item.StatusDetail = "Cancelled by user.";
                    CancelledCount++;
                    MarkRemainingCancelled(i + 1);
                    break;
                }
                catch (Exception ex)
                {
                    item.Status = UpdateAllItemStatus.Failed;
                    item.StatusDetail = ex.Message;
                    FailedCount++;
                    Logger.Error(ex, $"UpdateAllWizard: [{i + 1}/{total}] crashed — {item.Name}");
                }
            }
        }
        finally
        {
            if (!WasAborted)
                OverallProgress = 1.0;

            BuildSummaryText();
            IsUpdating = false;
            IsComplete = true;

            if (SucceededCount > 0)
                OnUpdatesCompleted?.Invoke();
        }
    }

    private void MarkRemainingCancelled(int startIndex)
    {
        for (var j = startIndex; j < SelectedItems.Count; j++)
        {
            var remaining = SelectedItems[j];
            remaining.Status = UpdateAllItemStatus.Cancelled;
            remaining.StatusDetail = "Cancelled by user.";
            CancelledCount++;
        }
    }

    private void BuildSummaryText()
    {
        var total = SelectedItems.Count;
        if (SucceededCount == total && FailedCount == 0 && CancelledCount == 0)
        {
            SummaryTitle = total == 1 ? "1 app updated successfully!" : $"All {total} apps updated successfully!";
            SummarySubtitle = "Your installed apps and catalog badges have been refreshed.";
        }
        else if (WasAborted)
        {
            SummaryTitle = "Batch update stopped";
            SummarySubtitle = $"{SucceededCount} updated, {FailedCount} failed, {CancelledCount} cancelled.";
        }
        else if (SucceededCount > 0)
        {
            SummaryTitle = $"Updated {SucceededCount} of {total} apps";
            SummarySubtitle = $"{FailedCount} app(s) failed — review details below.";
        }
        else
        {
            SummaryTitle = "Update failed";
            SummarySubtitle = $"None of the {total} selected app(s) could be updated.";
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DetachItemSubscriptions();
        _updateCts?.Cancel();
        _updateCts?.Dispose();
        _updateCts = null;
        GC.SuppressFinalize(this);
    }
}
