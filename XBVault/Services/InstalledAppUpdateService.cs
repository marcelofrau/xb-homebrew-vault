#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XBVault.Models;
using XBVault.ViewModels;

namespace XBVault.Services;

public class InstalledAppUpdateService
{
    public const string JobName = "Check app updates";
    public const string UpdateNotificationTag = "app-updates";

    private readonly IXboxAuthService _authService;
    private readonly IXboxPackageService _packageService;
    private readonly VersionCheckerService _versionChecker;
    private readonly NotificationCenterService _notifications;
    private readonly BackgroundTaskService _backgroundTasks;
    private int _scanInFlight;
    private bool _started;

    public Func<CatalogItem, Task>? OpenUpdateDialogAsync { get; set; }

    public InstalledAppUpdateService(
        IXboxAuthService authService,
        IXboxPackageService packageService,
        VersionCheckerService versionChecker,
        NotificationCenterService notifications,
        BackgroundTaskService backgroundTasks)
    {
        _authService = authService;
        _packageService = packageService;
        _versionChecker = versionChecker;
        _notifications = notifications;
        _backgroundTasks = backgroundTasks;
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        _authService.ConnectionChanged += OnConnectionChanged;
        _backgroundTasks.RegisterJob(JobName, ReadInterval, RunScanAsync, canCancel: true);
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        _authService.ConnectionChanged -= OnConnectionChanged;
        _backgroundTasks.UnregisterJob(JobName);
    }

    private static TimeSpan ReadInterval()
    {
        try
        {
            return TimeSpan.FromMinutes(SettingsService.Current.UpdateCheckIntervalMinutes);
        }
        catch (Exception ex)
        {
            Logger.Debug($"InstalledAppUpdateService: interval read failed: {ex.Message}");
            return TimeSpan.FromMinutes(30);
        }
    }

    private void OnConnectionChanged(bool connected)
    {
        if (connected)
            _ = ScanAsync();
    }

    private async Task RunScanAsync(BackgroundTask task, CancellationToken ct)
    {
        await ScanAsync(ct);
    }

    public async Task ScanAsync(CancellationToken ct = default)
    {
        if (!_authService.IsConnected || !_versionChecker.HasCatalog)
            return;

        if (Interlocked.Exchange(ref _scanInFlight, 1) == 1)
            return;

        try
        {
            var rawPackages = await _packageService.GetInstalledPackagesAsync();
            var packages = rawPackages
                .Where(InstalledViewModel.ShouldDisplayInInstalledList)
                .ToList();

            ct.ThrowIfCancellationRequested();

            // Deduplicate by catalog item keeping the highest installed version (matching
            // Browse badges and the Update All wizard) so an older side-by-side install
            // never triggers a false update toast when the latest version is already present.
            var resolved = _versionChecker.ResolveInstalledPackages(packages, ignoreSuppression: true);
            var outdated = new List<OutdatedPackage>();
            foreach (var (_, (pkg, isOutdated)) in resolved)
            {
                ct.ThrowIfCancellationRequested();
                if (!isOutdated) continue;
                var op = _versionChecker.FindOutdated(pkg, ignoreSuppression: true);
                if (op is not null)
                    outdated.Add(op);
            }

            var unmatched = packages
                .Where(p => _versionChecker.FindCatalogMatch(p, ignoreSuppression: true).match is null)
                .Select(p => p.Name)
                .ToList();

            Logger.Info($"InstalledAppUpdateService: scan found {outdated.Count} outdated of {packages.Count} user packages ({resolved.Count} matched, {unmatched.Count} unmatched)");
            foreach (var op in outdated)
                Logger.Info($"  {op.Catalog.Name}: {op.InstalledVersion} → {op.AvailableVersion}");
            if (unmatched.Count > 0)
                Logger.Info($"  Unmatched packages: {string.Join(", ", unmatched)}");

            if (outdated.Count == 0)
            {
                _notifications.DismissByTag(UpdateNotificationTag);
                return;
            }

            Notify(outdated);
        }
        catch (OperationCanceledException)
        {
            // scan cancelled — nothing to do
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "InstalledAppUpdateService: scan failed");
        }
        finally
        {
            Interlocked.Exchange(ref _scanInFlight, 0);
        }
    }

    private void Notify(List<OutdatedPackage> outdated)
    {
        var actions = outdated.Select(op => new NotificationAction
        {
            Label = $"{op.Catalog.Name} {op.InstalledVersion} → {op.AvailableVersion}",
            Action = () => OpenUpdateDialogAsync?.Invoke(op.Catalog)
        }).ToList();

        var title = outdated.Count == 1
            ? Loc.T("InstalledAppUpdate.OneAvailableTitle")
            : Loc.F("InstalledAppUpdate.ManyAvailableTitle", outdated.Count);

        var message = outdated.Count == 1
            ? Loc.T("InstalledAppUpdate.OneAvailableMessage")
            : Loc.F("InstalledAppUpdate.ManyAvailableMessage", outdated.Count);

        _notifications.NotifyGroupedReplacing(UpdateNotificationTag, title, actions,
            autoDismiss: false,
            iconUri: "avares://XBVault/Assets/Views/InstalledView/installed-update-20.png",
            message: message);
        Logger.Info($"InstalledAppUpdateService: notified {outdated.Count} app update(s): " +
            string.Join(", ", outdated.Select(op => $"{op.Catalog.Name}: {op.InstalledVersion} → {op.AvailableVersion}")));
    }
}
