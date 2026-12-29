using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class UpdateAllWizardViewModelTests : IDisposable
{
    private readonly string _dir;

    public UpdateAllWizardViewModelTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-updateall-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private sealed class FakeAuth : IXboxAuthService
    {
        public bool IsConnected { get; set; } = true;
        public bool IsConfigured => true;
        public string? SmbPassword => null;
        public string? Host => "192.168.0.1";
#pragma warning disable CS0067
        public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067
        public void Configure(string baseUrl, string username, string password) { }
        public SshConnectionInfo GetSshCredentials() => new("localhost", 22, "user", "pass");
        public Task<string?> FetchSmbPasswordAsync() => Task.FromResult<string?>(null);
        public string? GetDevPortalUrl() => null;
        public void MarkConnected() => IsConnected = true;
        public void Disconnect() => IsConnected = false;
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(IsConnected);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
            => Task.FromResult(new ConnectionTestResult(true, 200, null));
        public void Dispose() { }
    }

    private sealed class FakePackages : IXboxPackageService
    {
        public List<InstalledPackage> Installed { get; set; } = [];
        public List<string> InstalledFiles { get; } = [];
        public Func<string, CancellationToken, Task<bool>>? OnInstall { get; set; }

        public Task<List<InstalledPackage>> GetInstalledPackagesAsync() => Task.FromResult(Installed.ToList());
        public Task<bool> UninstallPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<(bool Success, string? ErrorMessage)> LaunchPackageAsync(string packageFullName, string packageRelativeId)
            => Task.FromResult((true, (string?)null));
        public Task<HashSet<string>> GetRunningPackageNamesAsync() => Task.FromResult(new HashSet<string>());
        public Task<bool> SuspendPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> TerminatePackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string filePath, IProgress<double>? progress = null)
            => InstallPackageAsync(filePath, [], null, CancellationToken.None);

        public async Task<bool> InstallPackageAsync(
            string packagePath,
            string[] dependencies,
            IProgress<InstallProgressInfo>? progress = null,
            CancellationToken cancellationToken = default)
        {
            InstalledFiles.Add(Path.GetFileName(packagePath));
            if (OnInstall is not null)
                return await OnInstall(packagePath, cancellationToken);
            return true;
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responder(request));
        }
    }

    private static byte[] CreateMsixPayload(string identityName, string publisher = "CN=Dev", string version = "2.0.0.0")
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("AppxManifest.xml");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write($"""
                <?xml version="1.0" encoding="utf-8"?>
                <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
                  <Identity Name="{identityName}" Publisher="{publisher}" Version="{version}" />
                </Package>
                """);
        }
        return ms.ToArray();
    }

    [Fact]
    public async Task Scan_FindsOutdatedUserApps_ExcludesSystemApps_AndSeparatesLegacyMigrations()
    {
        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "scummvm",
                  "packageName": "ScummVMLauncher",
                  "packageFamilyName": "ScummVMLauncher_oldhash",
                  "current": false
                }
              ]
            }
            """);

        var retro = new CatalogItem { Id = "retroarch", Name = "RetroArch", Version = "1.23.0", DownloadUrl = "https://example.com/retroarch.msix" };
        var dolphin = new CatalogItem { Id = "dolphin", Name = "Dolphin", Version = "1.2.0", DownloadUrl = "https://example.com/dolphin.msix" };
        var scummvm = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" };

        var checker = new VersionCheckerService(overrides, new UpdateVersionCache(Path.Combine(_dir, "c1.json")));
        checker.SetCatalog([retro, dolphin, scummvm]);

        var pkgSvc = new FakePackages
        {
            Installed =
            [
                // Outdated normal app -> selectable & checked by default
                new InstalledPackage { Name = "RetroArch", PackageFamilyName = "RetroArch_hash", Publisher = "CN=Libretro", Version = "1.22.0.0", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true },
                // Already up to date -> excluded
                new InstalledPackage { Name = "Dolphin", PackageFamilyName = "Dolphin_hash", Publisher = "CN=Dolphin", Version = "1.2.0.0", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true },
                // Outdated legacy identity -> listed as manual migration, not selectable
                new InstalledPackage { Name = "ScummVMLauncher", PackageFamilyName = "ScummVMLauncher_oldhash", Publisher = "CN=OldDev", Version = "2.8.0.0", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true },
                // Xbox Store OS app -> filtered out
                new InstalledPackage { Name = "BroadcastSetup", PackageFamilyName = "Xbox.BroadcastSetup", Publisher = "CN=Microsoft Corporation", Version = "1.0.0.0", Origin = InstalledPackage.OriginStore, CanUninstall = false }
            ]
        };

        var installSvc = new PackageInstallService(new CacheService(Path.Combine(_dir, "cache1")), pkgSvc, http: null, log: null, localOverride: null, versionChecker: checker);
        using var vm = new UpdateAllWizardViewModel(new FakeAuth(), pkgSvc, installSvc, checker);

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(1, vm.CurrentStep);
        Assert.Equal(2, vm.Items.Count);
        Assert.Equal(1, vm.SelectableCount);
        Assert.Equal(1, vm.SelectedCount);
        Assert.Equal(1, vm.MigrationCount);
        Assert.True(vm.HasMigrationItems);
        Assert.True(vm.CanGoNext);

        var retroItem = Assert.Single(vm.Items, i => i.Catalog.Id == "retroarch");
        Assert.True(retroItem.CanSelect);
        Assert.True(retroItem.IsSelected);

        var scummItem = Assert.Single(vm.Items, i => i.Catalog.Id == "scummvm");
        Assert.True(scummItem.NeedsMigration);
        Assert.False(scummItem.CanSelect);
        Assert.False(scummItem.IsSelected);
        Assert.Equal(UpdateAllItemStatus.SkippedMigration, scummItem.Status);

        // Toggle Select All deselects RetroArch but never selects legacy ScummVM
        vm.ToggleSelectAllCommand.Execute(null);
        Assert.Equal(0, vm.SelectedCount);
        Assert.False(vm.CanGoNext);
        Assert.False(scummItem.IsSelected);

        vm.ToggleSelectAllCommand.Execute(null);
        Assert.Equal(1, vm.SelectedCount);
        Assert.True(vm.CanGoNext);
        Assert.False(scummItem.IsSelected);
    }

    [Fact]
    public async Task FullFlow_SelectConfirmAndUpdateAll_SucceedsAndNotifiesCompletion()
    {
        var retroBytes = CreateMsixPayload("RetroArch", "CN=Libretro", "1.23.0.0");
        var ppssppBytes = CreateMsixPayload("PPSSPP", "CN=Henrik", "1.21.0.0");

        var handler = new StubHttpHandler(req =>
        {
            var bytes = req.RequestUri!.ToString().Contains("retroarch", StringComparison.OrdinalIgnoreCase)
                ? retroBytes
                : ppssppBytes;
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            resp.Content.Headers.ContentLength = bytes.Length;
            return resp;
        });

        using var overrides = new PackageOverrideService();
        var retro = new CatalogItem { Id = "retroarch", Name = "RetroArch", Version = "1.23.0", DownloadUrl = "https://example.com/retroarch.msix" };
        var ppsspp = new CatalogItem { Id = "ppsspp", Name = "PPSSPP", Version = "1.21.0", DownloadUrl = "https://example.com/ppsspp.msix" };

        var checker = new VersionCheckerService(overrides, new UpdateVersionCache(Path.Combine(_dir, "c2.json")));
        checker.SetCatalog([retro, ppsspp]);

        var pkgSvc = new FakePackages
        {
            Installed =
            [
                new InstalledPackage { Name = "RetroArch", PackageFamilyName = "RetroArch_h", Publisher = "CN=Libretro", Version = "1.22.0.0", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true },
                new InstalledPackage { Name = "PPSSPP", PackageFamilyName = "PPSSPP_h", Publisher = "CN=Henrik", Version = "1.20.0.0", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true }
            ]
        };

        using var http = new HttpClient(handler);
        var installSvc = new PackageInstallService(new CacheService(Path.Combine(_dir, "cache2")), pkgSvc, http, log: null, localOverride: null, versionChecker: checker);
        using var vm = new UpdateAllWizardViewModel(new FakeAuth(), pkgSvc, installSvc, checker);

        var completionCalls = 0;
        vm.OnUpdatesCompleted = () => completionCalls++;

        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.CurrentStep);
        Assert.Equal(2, vm.SelectedCount);

        // Step 1 -> Step 2 (Confirm)
        await vm.GoNextCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.CurrentStep);
        Assert.Equal(2, vm.SelectedItems.Count);
        Assert.True(vm.CanGoBack);

        // Back works from Confirm -> Select
        vm.GoBackCommand.Execute(null);
        Assert.Equal(1, vm.CurrentStep);

        // Step 1 -> Step 2 -> Step 3 (Execute)
        await vm.GoNextCommand.ExecuteAsync(null);
        await vm.GoNextCommand.ExecuteAsync(null);

        Assert.Equal(3, vm.CurrentStep);
        Assert.True(vm.IsComplete);
        Assert.False(vm.IsUpdating);
        Assert.True(vm.AllSucceeded);
        Assert.Equal(2, vm.SucceededCount);
        Assert.Equal(0, vm.FailedCount);
        Assert.Equal(0, vm.CancelledCount);
        Assert.Equal(1.0, vm.OverallProgress);
        Assert.Equal(1, completionCalls);
        Assert.All(vm.SelectedItems, i => Assert.Equal(UpdateAllItemStatus.Succeeded, i.Status));
        Assert.Equal(2, pkgSvc.InstalledFiles.Count);
    }

    [Fact]
    public async Task BatchUpdate_WhenOneAppFails_ContinuesWithRemainingApps()
    {
        var ppssppBytes = CreateMsixPayload("PPSSPP", "CN=Henrik", "1.21.0.0");
        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.ToString().Contains("broken", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ppssppBytes) };
            resp.Content.Headers.ContentLength = ppssppBytes.Length;
            return resp;
        });

        using var overrides = new PackageOverrideService();
        var broken = new CatalogItem { Id = "aaa-broken", Name = "AAA Broken", Version = "2.0.0", DownloadUrl = "https://example.com/broken.msix" };
        var ppsspp = new CatalogItem { Id = "ppsspp", Name = "PPSSPP", Version = "1.21.0", DownloadUrl = "https://example.com/ppsspp.msix" };

        var checker = new VersionCheckerService(overrides, new UpdateVersionCache(Path.Combine(_dir, "c3.json")));
        checker.SetCatalog([broken, ppsspp]);

        var pkgSvc = new FakePackages
        {
            Installed =
            [
                new InstalledPackage { Name = "AAA Broken", PackageFamilyName = "Broken_h", Publisher = "CN=Dev", Version = "1.0.0.0", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true },
                new InstalledPackage { Name = "PPSSPP", PackageFamilyName = "PPSSPP_h", Publisher = "CN=Henrik", Version = "1.20.0.0", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true }
            ]
        };

        using var http = new HttpClient(handler);
        var installSvc = new PackageInstallService(new CacheService(Path.Combine(_dir, "cache3")), pkgSvc, http, log: null, localOverride: null, versionChecker: checker);
        using var vm = new UpdateAllWizardViewModel(new FakeAuth(), pkgSvc, installSvc, checker);

        await vm.ScanCommand.ExecuteAsync(null);
        await vm.GoNextCommand.ExecuteAsync(null);
        await vm.GoNextCommand.ExecuteAsync(null);

        Assert.True(vm.IsComplete);
        Assert.True(vm.HasPartialFailure);
        Assert.Equal(1, vm.SucceededCount);
        Assert.Equal(1, vm.FailedCount);
        Assert.Equal(UpdateAllItemStatus.Failed, vm.SelectedItems[0].Status);
        Assert.Equal(UpdateAllItemStatus.Succeeded, vm.SelectedItems[1].Status);
    }

    [Fact]
    public async Task BatchUpdate_AbortMidRun_MarksRemainingItemsCancelled()
    {
        var retroBytes = CreateMsixPayload("RetroArch", "CN=Libretro", "1.23.0.0");
        var ppssppBytes = CreateMsixPayload("PPSSPP", "CN=Henrik", "1.21.0.0");
        var handler = new StubHttpHandler(req =>
        {
            var bytes = req.RequestUri!.ToString().Contains("retroarch", StringComparison.OrdinalIgnoreCase)
                ? retroBytes
                : ppssppBytes;
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            resp.Content.Headers.ContentLength = bytes.Length;
            return resp;
        });

        using var overrides = new PackageOverrideService();
        var retro = new CatalogItem { Id = "aaa-retro", Name = "AAA Retro", Version = "1.23.0", DownloadUrl = "https://example.com/retroarch.msix" };
        var ppsspp = new CatalogItem { Id = "zzz-ppsspp", Name = "ZZZ PPSSPP", Version = "1.21.0", DownloadUrl = "https://example.com/ppsspp.msix" };

        var checker = new VersionCheckerService(overrides, new UpdateVersionCache(Path.Combine(_dir, "c4.json")));
        checker.SetCatalog([retro, ppsspp]);

        var firstInstallEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFirstToFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var pkgSvc = new FakePackages
        {
            Installed =
            [
                new InstalledPackage { Name = "AAA Retro", PackageFamilyName = "Retro_h", Publisher = "CN=Libretro", Version = "1.22.0.0", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true },
                new InstalledPackage { Name = "ZZZ PPSSPP", PackageFamilyName = "PPSSPP_h", Publisher = "CN=Henrik", Version = "1.20.0.0", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true }
            ],
            OnInstall = async (_, _) =>
            {
                firstInstallEntered.TrySetResult();
                await allowFirstToFinish.Task;
                return true;
            }
        };

        using var http = new HttpClient(handler);
        var installSvc = new PackageInstallService(new CacheService(Path.Combine(_dir, "cache4")), pkgSvc, http, log: null, localOverride: null, versionChecker: checker);
        using var vm = new UpdateAllWizardViewModel(new FakeAuth(), pkgSvc, installSvc, checker);

        await vm.ScanCommand.ExecuteAsync(null);
        await vm.GoNextCommand.ExecuteAsync(null);

        var runTask = vm.GoNextCommand.ExecuteAsync(null);
        await firstInstallEntered.Task;
        vm.AbortCommand.Execute(null);
        allowFirstToFinish.SetResult();
        await runTask;

        Assert.True(vm.IsComplete);
        Assert.True(vm.WasAborted);
        Assert.Equal(2, vm.CancelledCount);
        Assert.All(vm.SelectedItems, i => Assert.Equal(UpdateAllItemStatus.Cancelled, i.Status));
    }

    [Fact]
    public async Task Scan_WhenAllUpToDate_ShowsEmptyStateAndDoneButton()
    {
        using var overrides = new PackageOverrideService();
        var checker = new VersionCheckerService(overrides, new UpdateVersionCache(Path.Combine(_dir, "c5.json")));
        checker.SetCatalog([new CatalogItem { Id = "retroarch", Name = "RetroArch", Version = "1.22.0" }]);

        var pkgSvc = new FakePackages
        {
            Installed =
            [
                new InstalledPackage { Name = "RetroArch", PackageFamilyName = "RetroArch_h", Publisher = "CN=Libretro", Version = "1.22.0.0", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true }
            ]
        };

        var installSvc = new PackageInstallService(new CacheService(Path.Combine(_dir, "cache5")), pkgSvc, http: null, log: null, localOverride: null, versionChecker: checker);
        using var vm = new UpdateAllWizardViewModel(new FakeAuth(), pkgSvc, installSvc, checker);

        await vm.ScanCommand.ExecuteAsync(null);

        Assert.Equal(1, vm.CurrentStep);
        Assert.True(vm.HasNoUpdates);
        Assert.False(vm.CanGoNext);
        Assert.True(vm.ShowFinishButton);
    }
}
