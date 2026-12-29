using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class PackageIdentityUiAndStateTests : IDisposable
{
    private readonly string _dir;

    public PackageIdentityUiAndStateTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-identity-p4", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        SettingsService.Current.IgnoredUpdateCatalogIds.Remove("scummvm-p4-test");
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    [Fact]
    public void IgnoredUpdateCatalogId_SurvivesIdentityChangeAcrossAliases()
    {
        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "scummvm-p4-test",
                  "packageName": "ScummVMLauncher",
                  "packageFamilyName": "ScummVMLauncher_oldhash",
                  "current": false
                },
                {
                  "catalogId": "scummvm-p4-test",
                  "packageName": "Microsoft.MicrosoftEdge.ScummVM",
                  "packageFamilyName": "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
                  "current": true
                }
              ]
            }
            """);

        var item = new CatalogItem { Id = "scummvm-p4-test", Name = "ScummVM", Version = "3.0.0" };
        var checker = new VersionCheckerService(overrides, new UpdateVersionCache(Path.Combine(_dir, "cache.json")));
        checker.SetCatalog([item]);

        var oldPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var newPkg = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Version = "2.9.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        Assert.True(checker.FindCatalogMatch(oldPkg).isOutdated);
        Assert.True(checker.FindCatalogMatch(newPkg).isOutdated);

        // Ignoring by catalogId suppresses updates for BOTH old and new identities
        SettingsService.Current.IgnoredUpdateCatalogIds.Add("scummvm-p4-test");

        Assert.False(checker.FindCatalogMatch(oldPkg).isOutdated);
        Assert.False(checker.FindCatalogMatch(newPkg).isOutdated);
    }

    [Fact]
    public void UpdateVersionCache_KeyedByCatalogId_AndReadsLegacyItemNameKey()
    {
        var cachePath = Path.Combine(_dir, "update-cache.json");
        var cache = new UpdateVersionCache(cachePath);
        using var overrides = new PackageOverrideService();

        var item = new CatalogItem { Id = "scummvm-id", Name = "ScummVM Legacy Title", Version = "2.9.0" };
        var pkg = new InstalledPackage { Name = "ScummVM Legacy Title", Version = "2.9.0.0", Origin = InstalledPackage.OriginDeveloperSigned };

        var checker = new VersionCheckerService(overrides, cache);
        checker.SetCatalog([item]);
        checker.RecordUpdate(item, pkg);

        // Recorded under catalogId so renaming display title still hits cache
        Assert.True(cache.TryGetSuppressed("scummvm-id", "2.9.0", "2.9.0.0"));

        // Legacy cache entry keyed by catalog Name is still honored
        cache.RecordUpdate("LegacyOnlyApp", "1.0.0", "1.0.0.0");
        Assert.True(cache.TryGetSuppressed("LegacyOnlyApp", "1.0.0", "1.0.0.0"));
    }

    [Fact]
    public void InstalledPackage_LegacyIdentityAndOutdated_DrivesMigrationLabels()
    {
        var pkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Version = "2.8.0.0"
        };

        Assert.False(pkg.NeedsMigration);
        Assert.Equal("Update", pkg.UpdateMenuLabel);

        pkg.IsLegacyIdentity = true;
        Assert.False(pkg.NeedsMigration);
        Assert.Equal("Update", pkg.UpdateMenuLabel);

        pkg.IsOutdated = true;
        Assert.True(pkg.NeedsMigration);
        Assert.Equal("Update & migrate data", pkg.UpdateMenuLabel);
    }

    [Fact]
    public void BrowseViewModel_ExposesLegacyBadgeAndMigrationUpdateButtonText()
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
                },
                {
                  "catalogId": "scummvm",
                  "packageName": "Microsoft.MicrosoftEdge.ScummVM",
                  "packageFamilyName": "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
                  "current": true
                }
              ]
            }
            """);

        var item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0" };
        var legacyPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        using var auth = new XboxAuthService();
        var pkgSvc = new XboxPackageService(auth);
        var checker = new VersionCheckerService(overrides, new UpdateVersionCache(Path.Combine(_dir, "c.json")));
        checker.SetCatalog([item]);
        var installSvc = new PackageInstallService(new CacheService(Path.Combine(_dir, "cache")), pkgSvc);
        using var vm = new BrowseViewModel(installSvc, auth, pkgSvc, new CatalogApiService(), overrides, checker);

        vm.IsConnected = true;
        vm.SelectedItem = item;
        vm.SelectedInstalledPackage = legacyPkg;

        Assert.True(vm.NeedsSelectedMigration);
        Assert.True(vm.ShowLegacyIdentityBadge);
        Assert.Equal("ScummVMLauncher_oldhash", vm.LegacyIdentitySubtitle);
        Assert.Equal("Update & migrate data", vm.DetailUpdateButtonText);

        // Switching to current identity clears migration state
        vm.SelectedInstalledPackage = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        Assert.False(vm.NeedsSelectedMigration);
        Assert.False(vm.ShowLegacyIdentityBadge);
        Assert.Equal("Update", vm.DetailUpdateButtonText);
    }

    [Fact]
    public async Task InstalledViewModel_PreservesDeveloperSpoofedMicrosoftPublisher_AndSetsLegacyFlag()
    {
        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "scummvm",
                  "packageName": "Microsoft.MicrosoftEdge.ScummVM",
                  "packageFamilyName": "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
                  "current": false
                }
              ]
            }
            """);

        var item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0" };
        var checker = new VersionCheckerService(overrides, new UpdateVersionCache(Path.Combine(_dir, "c2.json")));
        checker.SetCatalog([item]);

        var spoofedDevApp = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, C=US",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned,
            CanUninstall = true
        };
        var realStoreEdge = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, C=US",
            Version = "120.0.0.0",
            Origin = InstalledPackage.OriginStore,
            CanUninstall = false
        };

        var fakeAuth = new ConnectedAuthStub();
        var fakePkgSvc = new StaticPackagesStub([spoofedDevApp, realStoreEdge]);
        var vm = new InstalledViewModel(fakeAuth, fakePkgSvc)
        {
            ResolveCatalogMatchFunc = checker.ResolveCatalogMatch,
            CheckOutdatedAsync = pkg => Task.FromResult(checker.FindCatalogMatch(pkg))
        };

        await vm.RefreshPackagesCommand.ExecuteAsync(null);

        Assert.Null(vm.StatusMessage);
        var shown = Assert.Single(vm.Packages);
        Assert.Equal("Microsoft.MicrosoftEdge.ScummVM", shown.Name);
        Assert.Equal("scummvm", shown.MatchedCatalogId);
        Assert.True(shown.IsLegacyIdentity);
        Assert.True(shown.IsOutdated);
        Assert.True(shown.NeedsMigration);

        vm.SelectedPackage = shown;
        Assert.Equal("Update & migrate data", vm.UpdateActionLabel);
        Assert.Contains("migrate", vm.UpdateTooltipMessage, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ConnectedAuthStub : IXboxAuthService
    {
        public bool IsConfigured => true;
        public bool IsConnected => true;
        public string? SmbPassword => null;
        public string? Host => "192.168.0.1";
#pragma warning disable CS0067
        public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067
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

    private sealed class StaticPackagesStub(List<InstalledPackage> packages) : IXboxPackageService
    {
        public Task<List<InstalledPackage>> GetInstalledPackagesAsync() => Task.FromResult(packages);
        public Task<bool> UninstallPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<(bool Success, string? ErrorMessage)> LaunchPackageAsync(string packageFullName, string packageRelativeId) => Task.FromResult((true, (string?)null));
        public Task<HashSet<string>> GetRunningPackageNamesAsync() => Task.FromResult(new HashSet<string>());
        public Task<bool> SuspendPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> TerminatePackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string filePath, IProgress<double>? progress = null) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string packagePath, string[] dependencies, IProgress<InstallProgressInfo>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
