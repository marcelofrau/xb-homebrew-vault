using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class InstalledViewModelTests
{
    private sealed class FakeAuth : IXboxAuthService
    {
        public bool IsConnected { get; set; }
#pragma warning disable CS0067
        public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067
        public bool IsConfigured => true;
        public string? SmbPassword => null;
        public string? Host => "192.168.0.1";
        public void Configure(string baseUrl, string username, string password) { }
        public SshConnectionInfo GetSshCredentials() => new("localhost", 22, "user", "pass");
        public Task<string?> FetchSmbPasswordAsync() => Task.FromResult<string?>(null);
        public string? GetDevPortalUrl() => null;
        public void MarkConnected() { }
        public void Disconnect() { }
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
            => Task.FromResult(new ConnectionTestResult(true, 200, null));
        public void Dispose() { }
    }

    private sealed class FakePackages : IXboxPackageService
    {
        public int UninstallCalls { get; private set; }
        public List<InstalledPackage> Packages { get; set; } = [];
        public Task<List<InstalledPackage>> GetInstalledPackagesAsync() => Task.FromResult(Packages);
        public Task<bool> UninstallPackageAsync(string packageFullName)
        {
            UninstallCalls++;
            return Task.FromResult(true);
        }
        public Task<(bool Success, string? ErrorMessage)> LaunchPackageAsync(string packageFullName, string packageRelativeId)
            => Task.FromResult((true, (string?)null));
        public Task<HashSet<string>> GetRunningPackageNamesAsync() => Task.FromResult(new HashSet<string>());
        public Task<bool> SuspendPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> TerminatePackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string filePath, IProgress<double>? progress = null) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string packagePath, string[] dependencies, IProgress<InstallProgressInfo>? progress = null, CancellationToken cancellationToken = default)
            => Task.FromResult(true);
    }

    private InstalledViewModel Build(out FakePackages pkg)
    {
        var auth = new FakeAuth();
        pkg = new FakePackages();
        return new InstalledViewModel(auth, pkg);
    }

    private static InstalledPackage MakePkg(string name) => new()
    {
        Name = name,
        FullName = $"Test.{name}_x.x.x_x86__hash",
        DisplayName = name
    };

    [Fact]
    public async Task Reinstall_InstallOverExisting_DoesNotUninstall()
    {
        var vm = Build(out var pkgSvc);
        var pkg = MakePkg("MyGame");

        var reinstallActionCalls = 0;
        vm.ConfirmReinstallAsync = _ => Task.FromResult(true);
        vm.ReinstallInstallAction = _ => reinstallActionCalls++;

        await vm.ReinstallPackageCommand.ExecuteAsync(pkg);

        // Reinstall must install over the existing package (no uninstall) to
        // preserve the app's LocalState.
        Assert.Equal(1, reinstallActionCalls);
        Assert.Equal(0, pkgSvc.UninstallCalls);
    }

    [Fact]
    public async Task Reinstall_CancelledByConfirm_DoesNothing()
    {
        var vm = Build(out var pkgSvc);
        var pkg = MakePkg("MyGame");

        var reinstallActionCalls = 0;
        vm.ConfirmReinstallAsync = _ => Task.FromResult(false);
        vm.ReinstallInstallAction = _ => reinstallActionCalls++;

        await vm.ReinstallPackageCommand.ExecuteAsync(pkg);

        Assert.Equal(0, reinstallActionCalls);
        Assert.Equal(0, pkgSvc.UninstallCalls);
    }

    [Fact]
    public async Task Refresh_UnmatchedPackage_StaysListedNotOutdated()
    {
        var vm = Build(out var pkgSvc);
        pkgSvc.Packages = [new InstalledPackage
        {
            Name = "ManualApp",
            DisplayName = "ManualApp",
            Version = "1.0.0.0",
            PackageFamilyName = "ManualApp",
            FullName = "ManualApp_1.0.0.0_neutral__x",
            Publisher = "CN=Third Party"
        }];
        vm.ResolveBannerAsync = _ => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null);
        vm.CheckOutdatedAsync = _ => Task.FromResult<(CatalogItem?, bool)>((null, false));

        await vm.RefreshPackagesCommand.ExecuteAsync(null);

        var listed = Assert.Single(vm.Packages);
        Assert.Equal("ManualApp", listed.Name);
        Assert.False(listed.IsOutdated);
    }

    [Fact]
    public async Task SearchText_FiltersByNameDisplayNameAndPublisher()
    {
        var vm = Build(out var pkgSvc);
        pkgSvc.Packages =
        [
            new InstalledPackage { Name = "RetroArch", DisplayName = "RetroArch Xbox", Publisher = "CN=Libretro", FullName = "RetroArch_1.0_x64__a", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true },
            new InstalledPackage { Name = "ScummVM", DisplayName = "Adventure Engine", Publisher = "CN=ScummTeam", FullName = "ScummVM_1.0_x64__b", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true },
            new InstalledPackage { Name = "Dolphin", DisplayName = "Dolphin Emulator", Publisher = "CN=DolphinOrg", FullName = "Dolphin_1.0_x64__c", Origin = InstalledPackage.OriginDeveloperSigned, CanUninstall = true }
        ];

        await vm.RefreshPackagesCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.Packages.Count);

        vm.SearchText = "adventure";
        Assert.Single(vm.Packages, p => p.Name == "ScummVM");

        vm.SearchText = "libretro";
        Assert.Single(vm.Packages, p => p.Name == "RetroArch");

        vm.SearchText = "nomatch-xyz";
        Assert.Empty(vm.Packages);
        Assert.False(vm.HasPackages);

        vm.SearchText = "";
        Assert.Equal(3, vm.Packages.Count);
        Assert.True(vm.HasPackages);
    }

    [Fact]
    public void SelectedPackage_PropertyChangesForwardUpdateAndMigrationState()
    {
        var auth = new FakeAuth { IsConnected = true };
        var vm = new InstalledViewModel(auth, new FakePackages());
        var pkg = new InstalledPackage { Name = "ScummVM", Version = "2.8.0.0" };

        vm.SelectedPackage = pkg;
        Assert.True(pkg.IsSelected);
        Assert.False(vm.CanUpdateSelected);
        Assert.Equal("Update", vm.UpdateActionLabel);

        pkg.IsOutdated = true;
        Assert.True(vm.CanUpdateSelected);
        Assert.Equal("Update", vm.UpdateActionLabel);

        pkg.IsLegacyIdentity = true;
        Assert.Equal("Update & migrate data", vm.UpdateActionLabel);
        Assert.Contains("legacy identity", vm.UpdateTooltipMessage, StringComparison.OrdinalIgnoreCase);

        vm.SelectedPackage = null;
        Assert.False(pkg.IsSelected);
        Assert.False(vm.CanUpdateSelected);
    }

    [Fact]
    public async Task ToggleIgnoreUpdate_UsesCatalogIdWhenMatched_AndPfnFallbackWhenUnmatched()
    {
        const string testCatalogId = "installed-vm-ignore-test-id";
        const string testPfn = "UnmatchedApp_installedvmtest";
        try
        {
            var vm = Build(out _);
            var matchedPkg = new InstalledPackage
            {
                Name = "ScummVM",
                PackageFamilyName = "ScummVM_test",
                MatchedCatalogId = testCatalogId
            };
            var unmatchedPkg = new InstalledPackage
            {
                Name = "UnmatchedApp",
                PackageFamilyName = testPfn
            };

            await vm.ToggleIgnoreUpdateCommand.ExecuteAsync(matchedPkg);
            Assert.True(matchedPkg.IgnoreUpdateAlerts);
            Assert.Contains(testCatalogId, SettingsService.Current.IgnoredUpdateCatalogIds);
            Assert.DoesNotContain("ScummVM_test", SettingsService.Current.IgnoredUpdatePackageFamilies);

            await vm.ToggleIgnoreUpdateCommand.ExecuteAsync(matchedPkg);
            Assert.False(matchedPkg.IgnoreUpdateAlerts);
            Assert.DoesNotContain(testCatalogId, SettingsService.Current.IgnoredUpdateCatalogIds);

            await vm.ToggleIgnoreUpdateCommand.ExecuteAsync(unmatchedPkg);
            Assert.True(unmatchedPkg.IgnoreUpdateAlerts);
            Assert.Contains(testPfn, SettingsService.Current.IgnoredUpdatePackageFamilies);

            await vm.ToggleIgnoreUpdateCommand.ExecuteAsync(unmatchedPkg);
            Assert.False(unmatchedPkg.IgnoreUpdateAlerts);
            Assert.DoesNotContain(testPfn, SettingsService.Current.IgnoredUpdatePackageFamilies);
        }
        finally
        {
            SettingsService.Current.IgnoredUpdateCatalogIds.Remove(testCatalogId);
            SettingsService.Current.IgnoredUpdatePackageFamilies.Remove(testPfn);
        }
    }

    [Fact]
    public async Task Refresh_FiltersOutXboxSystemAndStorePackages_WhileKeepingHomebrewAndSideloadedSpoofedApps()
    {
        var vm = Build(out var pkgSvc);
        pkgSvc.Packages =
        [
            // Real Xbox OS inbox app (Origin = 2)
            new InstalledPackage
            {
                Name = "Entrar",
                DisplayName = "Sign In",
                PackageFamilyName = "WebAuthBridgeInternet",
                Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US",
                Origin = InstalledPackage.OriginInbox,
                CanUninstall = false
            },
            // Real Xbox OS / Store-delivered system apps (Origin = 3)
            new InstalledPackage
            {
                Name = ".",
                PackageFamilyName = "XdashLauncher",
                Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US",
                Origin = InstalledPackage.OriginStore,
                CanUninstall = false
            },
            new InstalledPackage
            {
                Name = "...",
                PackageFamilyName = "Microsoft.Microsoft.Xbox.AdsLauncher",
                Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US",
                Origin = InstalledPackage.OriginStore,
                CanUninstall = false
            },
            new InstalledPackage
            {
                Name = "Acessórios XBOX",
                PackageFamilyName = "Microsoft.XboxDevices",
                Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US",
                Origin = InstalledPackage.OriginStore,
                CanUninstall = true
            },
            new InstalledPackage
            {
                Name = "BroadcastSetup",
                PackageFamilyName = "Xbox.BroadcastSetup",
                Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US",
                Origin = InstalledPackage.OriginStore,
                CanUninstall = false
            },
            // Non-removable Microsoft Dev Mode OS package even if DeveloperSigned (Origin = 5, CanUninstall = false)
            new InstalledPackage
            {
                Name = "Dev Home",
                PackageFamilyName = "Microsoft.Xbox.DevHome",
                Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US",
                Origin = InstalledPackage.OriginDeveloperSigned,
                CanUninstall = false
            },
            // Non-Microsoft inbox system codec (Origin = 2) -> must also be hidden
            new InstalledPackage
            {
                Name = "OEM Inbox Helper",
                PackageFamilyName = "OEM.InboxHelper",
                Publisher = "CN=OEM",
                Origin = InstalledPackage.OriginInbox,
                CanUninstall = false
            },
            // Genuine sideloaded homebrew (Origin = 5, non-Microsoft publisher) -> kept
            new InstalledPackage
            {
                Name = "Gopher64",
                PackageFamilyName = "Gopher64.UWP",
                Publisher = "CN=CMake Test Cert",
                Origin = InstalledPackage.OriginDeveloperSigned,
                CanUninstall = true
            },
            // Sideloaded homebrew spoofing Microsoft publisher for mouse support (Origin = 5, CanUninstall = true) -> kept
            new InstalledPackage
            {
                Name = "ScummVM Mouse",
                PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
                Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, C=US",
                Origin = InstalledPackage.OriginDeveloperSigned,
                CanUninstall = true
            }
        ];

        await vm.RefreshPackagesCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Packages.Count);
        Assert.Contains(vm.Packages, p => p.Name == "Gopher64");
        Assert.Contains(vm.Packages, p => p.Name == "ScummVM Mouse");
    }

    [Theory]
    [InlineData(InstalledPackage.OriginUnknown, "Unknown")]
    [InlineData(InstalledPackage.OriginUnsigned, "Unsigned")]
    [InlineData(InstalledPackage.OriginInbox, "System")]
    [InlineData(InstalledPackage.OriginStore, "Store")]
    [InlineData(InstalledPackage.OriginDeveloperUnsigned, "Developer (Unsigned)")]
    [InlineData(InstalledPackage.OriginDeveloperSigned, "Developer")]
    [InlineData(InstalledPackage.OriginLineOfBusiness, "Line of Business")]
    public void InstalledPackage_DisplayOrigin_MatchesWindowsPackageOriginEnum(int origin, string expected)
    {
        var pkg = new InstalledPackage { Origin = origin };
        Assert.Equal(expected, pkg.DisplayOrigin);
    }
}
