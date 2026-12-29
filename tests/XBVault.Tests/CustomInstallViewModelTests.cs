using System.IO.Compression;
using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class CustomInstallViewModelTests : IDisposable
{
    private readonly string _dir;

    public CustomInstallViewModelTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-custom-install-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private sealed class FakePackageService : IXboxPackageService
    {
        public List<InstalledPackage> Installed { get; set; } = [];
        public List<string> Uninstalled { get; } = [];
        public List<(string Main, string[] Deps)> InstalledCalls { get; } = [];
        public bool InstallResult { get; set; } = true;

        public Task<List<InstalledPackage>> GetInstalledPackagesAsync() => Task.FromResult(Installed.ToList());
        public Task<bool> UninstallPackageAsync(string packageFullName)
        {
            Uninstalled.Add(packageFullName);
            return Task.FromResult(true);
        }
        public Task<bool> InstallPackageAsync(string packagePath, string[] dependencies, IProgress<InstallProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            InstalledCalls.Add((packagePath, dependencies));
            return Task.FromResult(InstallResult);
        }
        public Task<bool> InstallPackageAsync(string filePath, IProgress<double>? progress = null) => Task.FromResult(InstallResult);
        public Task<(bool Success, string? ErrorMessage)> LaunchPackageAsync(string packageFullName, string packageRelativeId) => Task.FromResult((true, (string?)null));
        public Task<HashSet<string>> GetRunningPackageNamesAsync() => Task.FromResult(new HashSet<string>());
        public Task<bool> SuspendPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> TerminatePackageAsync(string packageFullName) => Task.FromResult(true);
    }

    private string CreateMsixFile(string fileName, string identityName, string publisher = "CN=Test")
    {
        var path = Path.Combine(_dir, fileName);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("AppxManifest.xml", CompressionLevel.NoCompression);
        using var sw = new StreamWriter(entry.Open());
        sw.Write($"""<Package><Identity Name="{identityName}" Publisher="{publisher}" Version="1.0.0.0"/></Package>""");
        return path;
    }

    [Fact]
    public void SelectableDep_RelativePath_ComputesRelativeAndHandlesEmptyBase()
    {
        var baseDir = Path.Combine(_dir, "pkg");
        var filePath = Path.Combine(baseDir, "deps", "My Dep.appx");

        var dep = new SelectableDep { FilePath = filePath, BaseDirectory = baseDir };
        Assert.Equal("My Dep.appx", dep.FileName);
        Assert.Equal("My Dep.appx", dep.DisplayName);
        Assert.Equal(Path.Combine("deps", "My Dep.appx"), dep.RelativePath);

        var noBase = new SelectableDep { FilePath = filePath, BaseDirectory = "" };
        Assert.Equal(filePath, noBase.RelativePath);
    }

    [Fact]
    public void ShouldSkipCleanUninstallForMigration_CoversAllBranches()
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
                  "catalogId": "dosbox",
                  "packageName": "DOSBoxCurrent",
                  "packageFamilyName": "DOSBoxCurrent_hash",
                  "current": true
                }
              ]
            }
            """);

        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([
            new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0" },
            new CatalogItem { Id = "dosbox", Name = "DOSBox Pure", Version = "1.0.0" }
        ]);

        var legacyPkg = new InstalledPackage { Name = "ScummVMLauncher", PackageFamilyName = "ScummVMLauncher_oldhash", Origin = InstalledPackage.OriginDeveloperSigned };
        var currentAliasPkg = new InstalledPackage { Name = "DOSBoxCurrent", PackageFamilyName = "DOSBoxCurrent_hash", Publisher = "CN=Dev", Origin = InstalledPackage.OriginDeveloperSigned };
        var sameManifest = new PackageManifestIdentity("DOSBoxCurrent", "CN=Dev");
        var diffManifest = new PackageManifestIdentity("Microsoft.MicrosoftEdge.DOSBox", "CN=Microsoft Corporation");

        // Null checker -> false
        Assert.False(CustomInstallViewModel.ShouldSkipCleanUninstallForMigration(legacyPkg, diffManifest, null));

        // Legacy alias -> always skip (even if newManifest is null)
        Assert.True(CustomInstallViewModel.ShouldSkipCleanUninstallForMigration(legacyPkg, null, checker));

        // Current alias with same manifest -> safe to clean-uninstall
        Assert.False(CustomInstallViewModel.ShouldSkipCleanUninstallForMigration(currentAliasPkg, sameManifest, checker));

        // Current alias with DIFFERENT manifest -> skip to protect LocalState
        Assert.True(CustomInstallViewModel.ShouldSkipCleanUninstallForMigration(currentAliasPkg, diffManifest, checker));
    }

    [Fact]
    public async Task AddAndRemoveDeps_DeduplicatesDisambiguatesAndUpdatesPluralText()
    {
        var pkgSvc = new FakePackageService();
        var installSvc = new PackageInstallService(new CacheService(Path.Combine(_dir, "cache")), pkgSvc);
        using var vm = new CustomInstallViewModel(pkgSvc, installSvc);

        Assert.Equal("No dependencies", vm.DependencyText);

        var dep1 = Path.Combine(_dir, "x64", "Microsoft.VCLibs.appx");
        var dep2 = Path.Combine(_dir, "alt", "Microsoft.VCLibs.appx");

        vm.PickDependencyFilesAsync = () => Task.FromResult<string[]?>([dep1]);
        await vm.AddDepCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.DependencyCount);
        Assert.Equal("1 dependency", vm.DependencyText);
        Assert.Equal("Microsoft.VCLibs.appx", vm.DepItems[0].DisplayName);

        // Adding same path again is ignored; adding same filename in another folder disambiguates both
        vm.PickDependencyFilesAsync = () => Task.FromResult<string[]?>([dep1, dep2]);
        await vm.AddDepCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.DependencyCount);
        Assert.Equal("2 dependencies", vm.DependencyText);
        Assert.Equal("x64/Microsoft.VCLibs.appx", vm.DepItems[0].DisplayName);
        Assert.Equal("alt/Microsoft.VCLibs.appx", vm.DepItems[1].DisplayName);

        // Removing one restores simple DisplayName
        vm.RemoveDepCommand.Execute(vm.DepItems[1]);
        Assert.Single(vm.DepItems);
        Assert.Equal("Microsoft.VCLibs.appx", vm.DepItems[0].DisplayName);
    }

    [Fact]
    public async Task CleanInstall_UninstallsNormalExistingApp_ButPreservesLegacyAlias()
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
        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0" }]);

        var pkgSvc = new FakePackageService
        {
            Installed =
            [
                new InstalledPackage
                {
                    Name = "ScummVMLauncher",
                    FullName = "ScummVMLauncher_2.8.0.0_x64__oldhash",
                    PackageFamilyName = "ScummVMLauncher_oldhash",
                    Origin = InstalledPackage.OriginDeveloperSigned
                }
            ]
        };

        var msixPath = CreateMsixFile("ScummVMLauncher.msix", "ScummVMLauncher");
        var installSvc = new PackageInstallService(new CacheService(Path.Combine(_dir, "cache1")), pkgSvc);
        using var vm = new CustomInstallViewModel(pkgSvc, installSvc, checker)
        {
            SourcePath = msixPath,
            PerformCleanInstall = true
        };

        await vm.AnalyzeCommand.ExecuteAsync(null);
        await vm.InstallCommand.ExecuteAsync(null);

        Assert.True(vm.InstallSuccess);
        Assert.Empty(pkgSvc.Uninstalled);
        Assert.Single(pkgSvc.InstalledCalls);

        // Now test a normal (non-alias) app: CleanInstall SHOULD uninstall first
        var normalPkgSvc = new FakePackageService
        {
            Installed =
            [
                new InstalledPackage
                {
                    Name = "NormalApp",
                    FullName = "NormalApp_1.0.0.0_x64__hash",
                    PackageFamilyName = "NormalApp_hash",
                    Origin = InstalledPackage.OriginDeveloperSigned
                }
            ]
        };
        var normalMsix = CreateMsixFile("NormalApp.msix", "NormalApp");
        var installSvc2 = new PackageInstallService(new CacheService(Path.Combine(_dir, "cache2")), normalPkgSvc);
        using var vm2 = new CustomInstallViewModel(normalPkgSvc, installSvc2, checker)
        {
            SourcePath = normalMsix,
            PerformCleanInstall = true
        };

        await vm2.AnalyzeCommand.ExecuteAsync(null);
        await vm2.InstallCommand.ExecuteAsync(null);

        Assert.True(vm2.InstallSuccess);
        Assert.Single(normalPkgSvc.Uninstalled, "NormalApp_1.0.0.0_x64__hash");
        Assert.Single(normalPkgSvc.InstalledCalls);
    }

    [Fact]
    public async Task GoBack_FromDependenciesStep_ResetsToSourceStepAndClearsState()
    {
        var pkgSvc = new FakePackageService();
        var installSvc = new PackageInstallService(new CacheService(Path.Combine(_dir, "cache-back")), pkgSvc);
        var msixPath = CreateMsixFile("BackTest.msix", "BackTest");

        using var vm = new CustomInstallViewModel(pkgSvc, installSvc) { SourcePath = msixPath };
        await vm.AnalyzeCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.CurrentStep);
        Assert.NotNull(vm.MainPackageName);

        vm.GoBackCommand.Execute(null);

        Assert.Equal(0, vm.CurrentStep);
        Assert.Null(vm.SourcePath);
        Assert.Null(vm.MainPackageName);
        Assert.Empty(vm.FileList);
        Assert.Empty(vm.DepItems);
    }
}
