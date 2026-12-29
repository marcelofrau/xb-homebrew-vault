using System.IO.Compression;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.Tests;

public class PackageInstallServiceTests : IDisposable
{
    private readonly string _dir;

    public PackageInstallServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private string CreateZip(params (string Name, byte[] Content)[] entries)
    {
        var zipPath = Path.Combine(_dir, $"{Guid.NewGuid():N}.zip");
        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                using var es = entry.Open();
                es.Write(content, 0, content.Length);
            }
        }
        return zipPath;
    }

    [Fact]
    public void ClassifyPackages_SeparatesMainFromDeps()
    {
        var files = new[]
        {
            Path.Combine(_dir, "MyGame_x64.appx"),
            Path.Combine(_dir, "Microsoft.VCLibs.x64.14.00.appx"),
            Path.Combine(_dir, "install.ps1"),
            Path.Combine(_dir, "MyGame.cer"),
            Path.Combine(_dir, "readme.txt")
        };

        var (main, deps) = PackageInstallService.ClassifyPackages(files);

        Assert.Equal("MyGame_x64.appx", Path.GetFileName(main));
        Assert.Single(deps);
        Assert.Equal("Microsoft.VCLibs.x64.14.00.appx", Path.GetFileName(deps[0]));
    }

    [Fact]
    public void ClassifyPackages_PrefersBundleOverFlat()
    {
        var files = new[]
        {
            Path.Combine(_dir, "Game.appx"),
            Path.Combine(_dir, "Game.msixbundle")
        };

        var (main, _) = PackageInstallService.ClassifyPackages(files);

        Assert.Equal("Game.msixbundle", Path.GetFileName(main));
    }

    [Fact]
    public void ClassifyPackages_AllDeps_UsesFirstAsMain()
    {
        var files = new[]
        {
            Path.Combine(_dir, "Microsoft.VCLibs.x64.14.00.appx"),
            Path.Combine(_dir, "Microsoft.NET.Native.Runtime.2.2.appx")
        };

        var (main, deps) = PackageInstallService.ClassifyPackages(files);

        Assert.Equal("Microsoft.NET.Native.Runtime.2.2.appx", Path.GetFileName(main));
        Assert.Single(deps);
        Assert.Equal("Microsoft.VCLibs.x64.14.00.appx", Path.GetFileName(deps[0]));
    }

    [Fact]
    public void ClassifyPackages_Empty_ReturnsNullMain()
    {
        var (main, deps) = PackageInstallService.ClassifyPackages([]);

        Assert.Null(main);
        Assert.Empty(deps);
    }

    [Fact]
    public void GetFileNameFromUrl_Simple()
    {
        Assert.Equal("game.appx", PackageInstallService.GetFileNameFromUrl("https://example.com/dl/game.appx"));
    }

    [Fact]
    public void GetFileNameFromUrl_NoFileName_ReturnsDefault()
    {
        Assert.Equal("package.appx", PackageInstallService.GetFileNameFromUrl("https://example.com/dl/"));
    }

    [Fact]
    public void GetFileNameFromUrl_IgnoresQueryString()
    {
        Assert.Equal("game.appx", PackageInstallService.GetFileNameFromUrl("https://example.com/dl/game.appx?token=abc&sig=xyz"));
    }

    [Fact]
    public void GetFileNameFromUrl_DecodesPercentEncoding()
    {
        Assert.Equal("My Game.appx", PackageInstallService.GetFileNameFromUrl("https://example.com/dl/My%20Game.appx"));
    }

    [Fact]
    public void ExtractPackage_FromZip_FindsInstallables()
    {
        var zip = CreateZip(
            ("Game_x64.appx", new byte[] { 0x50, 0x4B, 0x03, 0x04 }),
            ("Dependencies/Microsoft.VCLibs.appx", new byte[] { 0x50, 0x4B, 0x03, 0x04 }),
            ("readme.txt", new byte[] { 0x68, 0x69 }));
        var extractDir = Path.Combine(_dir, "extract");

        var packages = PackageInstallService.ExtractPackage(zip, extractDir);

        Assert.Contains(packages, p => Path.GetFileName(p) == "Game_x64.appx");
        Assert.Contains(packages, p => Path.GetFileName(p) == "Microsoft.VCLibs.appx");
        Assert.DoesNotContain(packages, p => Path.GetFileName(p) == "readme.txt");
    }

    [Fact]
    public void ExtractPackage_AppxFile_CopiedDirectly()
    {
        var appx = Path.Combine(_dir, "standalone.appx");
        File.WriteAllBytes(appx, [0x50, 0x4B, 0x03, 0x04]);
        var extractDir = Path.Combine(_dir, "extract");

        var packages = PackageInstallService.ExtractPackage(appx, extractDir);

        Assert.Single(packages);
        Assert.Equal("standalone.appx", Path.GetFileName(packages[0]));
        Assert.True(File.Exists(packages[0]));
    }

    [Fact]
    public void ExtractPackage_ReusesExistingExtractDir()
    {
        var appx = Path.Combine(_dir, "game.appx");
        File.WriteAllBytes(appx, [0x01]);
        var extractDir = Path.Combine(_dir, "extract");
        PackageInstallService.ExtractPackage(appx, extractDir);

        var before = Directory.GetFiles(extractDir).Length;
        var packages = PackageInstallService.ExtractPackage(appx, extractDir);

        Assert.Single(packages);
        Assert.Equal(before, Directory.GetFiles(extractDir).Length);
    }

    [Fact]
    public void ExtractBundles_ReturnsBundles()
    {
        File.WriteAllBytes(Path.Combine(_dir, "Game.msixbundle"), [0x50, 0x4B, 0x03, 0x04]);

        var bundles = PackageInstallService.ExtractBundles(_dir);

        Assert.Single(bundles);
        Assert.Equal("Game.msixbundle", Path.GetFileName(bundles[0]));
    }

    [Fact]
    public void GetInstallableFiles_FiltersByArchitecture()
    {
        File.WriteAllBytes(Path.Combine(_dir, "App_x64.appx"), [0x01]);
        File.WriteAllBytes(Path.Combine(_dir, "App_x86.appx"), [0x01]);
        File.WriteAllBytes(Path.Combine(_dir, "App_neutral.msix"), [0x01]);
        File.WriteAllBytes(Path.Combine(_dir, "App.appx"), [0x01]);
        File.WriteAllBytes(Path.Combine(_dir, "notes.txt"), [0x01]);

        var files = PackageInstallService.GetInstallableFiles(_dir);

        var names = files.Select(Path.GetFileName).ToArray();
        Assert.Contains("App_x64.appx", names);
        Assert.Contains("App_neutral.msix", names);
        Assert.Contains("App.appx", names);
        Assert.DoesNotContain("App_x86.appx", names);
        Assert.DoesNotContain("notes.txt", names);
    }

    [Theory]
    [InlineData("Game.appx")]
    [InlineData("Game.msix")]
    [InlineData("Game.appxbundle")]
    [InlineData("Game.msixbundle")]
    [InlineData("Game.zip")]
    [InlineData("Game.ZIP")]
    public void IsSupportedSourceFile_AcceptsSupportedExtensions(string name)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, [0x01]);

        Assert.True(PackageInstallService.IsSupportedSourceFile(path));
    }

    [Theory]
    [InlineData("Game.iso")]
    [InlineData("Game.bin")]
    [InlineData("Game")]
    [InlineData("notes.txt")]
    [InlineData("Game.exe")]
    public void IsSupportedSourceFile_RejectsUnsupportedFiles(string name)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, [0x01]);

        Assert.False(PackageInstallService.IsSupportedSourceFile(path));
    }

    [Fact]
    public void IsSupportedSourceFile_AcceptsDirectory()
    {
        var dir = Path.Combine(_dir, "containing");
        Directory.CreateDirectory(dir);

        Assert.True(PackageInstallService.IsSupportedSourceFile(dir));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IsSupportedSourceFile_EmptyPath_ReturnsFalse(string? path)
    {
        Assert.False(PackageInstallService.IsSupportedSourceFile(path!));
    }

    [Fact]
    public void AnalyzeDirectory_Classifies()
    {
        File.WriteAllBytes(Path.Combine(_dir, "Game_x64.appx"), [0x01]);
        File.WriteAllBytes(Path.Combine(_dir, "Microsoft.VCLibs.x64.appx"), [0x01]);
        File.WriteAllBytes(Path.Combine(_dir, "junk.cer"), [0x01]);

        var result = PackageInstallService.AnalyzeDirectory(_dir);

        Assert.Equal("Game_x64.appx", Path.GetFileName(result.MainPackage));
        Assert.Single(result.Dependencies);
        Assert.Equal("Microsoft.VCLibs.x64.appx", Path.GetFileName(result.Dependencies[0]));
        Assert.Equal(_dir, result.WorkingDirectory);
    }

    private sealed class FlakyHandler : HttpMessageHandler
    {
        private readonly int _failures;
        private readonly Func<HttpResponseMessage> _response;
        private int _calls;
        public int Calls => _calls;

        public FlakyHandler(int failures, Func<HttpResponseMessage> response)
        {
            _failures = failures;
            _response = response;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            if (_calls <= _failures)
                throw new HttpRequestException("The response ended prematurely.");
            return Task.FromResult(_response());
        }
    }

    private sealed class FakePackageService : IXboxPackageService
    {
        public bool InstallResult { get; set; } = true;
        public List<string> Installed { get; } = [];
        // Packages returned pre-install (Phase 4). Empty by default = fresh install.
        public List<InstalledPackage> PreInstalled { get; set; } = [];
        // Packages returned post-install (Phase 6 override scan).
        public List<InstalledPackage> PostInstalled { get; set; } = [];
        private int _installedCalls;

        public Task<List<InstalledPackage>> GetInstalledPackagesAsync()
        {
            var first = Interlocked.Increment(ref _installedCalls) == 1;
            return Task.FromResult(first ? PreInstalled : PostInstalled);
        }
        public Task<bool> UninstallPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<(bool Success, string? ErrorMessage)> LaunchPackageAsync(string packageFullName, string packageRelativeId)
            => Task.FromResult((true, (string?)null));
        public Task<HashSet<string>> GetRunningPackageNamesAsync() => Task.FromResult(new HashSet<string>());
        public Task<bool> SuspendPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> TerminatePackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string filePath, IProgress<double>? progress = null) => Task.FromResult(InstallResult);
        public Task<bool> InstallPackageAsync(string packagePath, string[] dependencies, IProgress<InstallProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            Installed.Add(packagePath);
            return Task.FromResult(InstallResult);
        }
    }

    private HttpResponseMessage ZipResponse()
    {
        var zip = CreateZip(("Game_x64.appx", new byte[] { 0x50, 0x4B, 0x03, 0x04 }));
        var stream = new MemoryStream(File.ReadAllBytes(zip));
        var msg = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        };
        msg.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        return msg;
    }

    private (PackageInstallService service, FlakyHandler handler, FakePackageService pkg) BuildInstallService(Func<HttpResponseMessage>? response = null)
    {
        var handler = new FlakyHandler(0, response ?? ZipResponse);
        var http = new HttpClient(handler);
        var cache = new CacheService(Path.Combine(_dir, "cache"));
        var pkg = new FakePackageService();
        var service = new PackageInstallService(cache, pkg, http);
        return (service, handler, pkg);
    }

    private static CatalogItem GameItem() => new()
    {
        Id = "game",
        Name = "Game",
        Version = "1.0.0",
        DownloadUrl = "https://example.com/Game.appx",
        Category = "Games"
    };

    [Fact]
    public async Task DownloadAndInstall_RetriesTransientNetworkError_ThenSucceeds()
    {
        var (service, handler, _) = BuildInstallService();
        handler = new FlakyHandler(2, ZipResponse);
        var http = new HttpClient(handler);
        var cache = new CacheService(Path.Combine(_dir, "cache"));
        var pkg = new FakePackageService();
        service = new PackageInstallService(cache, pkg, http);

        var result = await service.DownloadAndInstallAsync(GameItem());

        Assert.True(result.Success);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task DownloadAndInstall_PersistentNetworkError_ReturnsDownloadStage()
    {
        var handler = new FlakyHandler(99, ZipResponse);
        var http = new HttpClient(handler);
        var cache = new CacheService(Path.Combine(_dir, "cache"));
        var pkg = new FakePackageService();
        var service = new PackageInstallService(cache, pkg, http);

        var result = await service.DownloadAndInstallAsync(GameItem());

        Assert.False(result.Success);
        Assert.Equal(InstallFailureStage.Download, result.Stage);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task DownloadAndInstall_XboxInstallFails_ReturnsInstallStage()
    {
        var (service, handler, pkg) = BuildInstallService();
        pkg.InstallResult = false;

        var result = await service.DownloadAndInstallAsync(GameItem());

        Assert.False(result.Success);
        Assert.Equal(InstallFailureStage.Install, result.Stage);
    }

    [Fact]
    public async Task DownloadAndInstall_NoDownloadUrl_ReturnsDownloadStage()
    {
        var (service, _, _) = BuildInstallService();
        var item = GameItem();
        item.DownloadUrl = null;

        var result = await service.DownloadAndInstallAsync(item);

        Assert.False(result.Success);
        Assert.Equal(InstallFailureStage.Download, result.Stage);
    }

    private (PackageInstallService service, FlakyHandler handler, FakePackageService pkg, LocalOverrideService local) BuildInstallServiceWithLocal(LocalOverrideService? local = null)
    {
        var handler = new FlakyHandler(0, ZipResponse);
        var http = new HttpClient(handler);
        var cache = new CacheService(Path.Combine(_dir, "cache"));
        var pkg = new FakePackageService();
        var svc = local ?? new LocalOverrideService(Path.Combine(_dir, "local-overrides.json"));
        var service = new PackageInstallService(cache, pkg, http, log: null, localOverride: svc);
        return (service, handler, pkg, svc);
    }

    [Fact]
    public async Task DownloadAndInstall_NewPackageDiffersFromCatalog_RecordsLocalOverride()
    {
        var (service, _, pkg, local) = BuildInstallServiceWithLocal();
        // Nothing installed before; after install a package with an identity that
        // does not heuristic-match the catalog entry appears.
        pkg.PostInstalled = [new InstalledPackage { Name = "realname", PackageFamilyName = "realname_8wekyb3d8bbwe", DisplayName = "Real Name" }];

        var result = await service.DownloadAndInstallAsync(GameItem());

        Assert.True(result.Success);
        Assert.True(local.TryGetCatalogIdByName("realname", out var id));
        Assert.Equal("game", id);
    }

    [Fact]
    public async Task DownloadAndInstall_NoLocalOverrideService_NoOp()
    {
        // Back-compat: service built without a LocalOverrideService still installs fine.
        var (service, _, pkg) = BuildInstallService();
        pkg.PostInstalled = [new InstalledPackage { Name = "realname", PackageFamilyName = "realname_8wekyb3d8bbwe" }];

        var result = await service.DownloadAndInstallAsync(GameItem());

        Assert.True(result.Success);
    }

    [Fact]
    public async Task DownloadAndInstall_NewPackageHeuristicMatches_NoOverrideRecorded()
    {
        var (service, _, pkg, local) = BuildInstallServiceWithLocal();
        // The installed package Name matches the catalog name exactly (E0).
        pkg.PostInstalled = [new InstalledPackage { Name = "Game", PackageFamilyName = "realname_8wekyb3d8bbwe" }];

        var result = await service.DownloadAndInstallAsync(GameItem());

        Assert.True(result.Success);
        Assert.Equal(0, local.Count);
    }

    [Fact]
    public async Task DownloadAndInstall_PreExistingPackage_NotTreatedAsNew()
    {
        var (service, _, pkg, local) = BuildInstallServiceWithLocal();
        // Package already installed before this install (Phase 4 and Phase 6 agree),
        // so it is not "newly installed" and no override is recorded.
        pkg.PreInstalled = [new InstalledPackage { Name = "realname", PackageFamilyName = "realname_8wekyb3d8bbwe" }];
        pkg.PostInstalled = [new InstalledPackage { Name = "realname", PackageFamilyName = "realname_8wekyb3d8bbwe" }];

        var result = await service.DownloadAndInstallAsync(GameItem());

        Assert.True(result.Success);
        Assert.Equal(0, local.Count);
    }

    [Fact]
    public void ContainsInstallerScripts_SetupBundle_ReturnsTrue()
    {
        var dir = Path.Combine(_dir, "setup");
        Directory.CreateDirectory(Path.Combine(dir, "Setup Files"));
        File.WriteAllText(Path.Combine(dir, "Setup Files", "install.ps1"), "");
        File.WriteAllText(Path.Combine(dir, "Install.bat"), "");

        Assert.True(PackageInstallService.ContainsInstallerScripts(dir));
    }

    [Fact]
    public void ContainsInstallerScripts_PackageOnly_ReturnsFalse()
    {
        var dir = Path.Combine(_dir, "pkg");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Game.appx"), "");

        Assert.False(PackageInstallService.ContainsInstallerScripts(dir));
    }

    private byte[] CreateMsixPayload(string identityName, string publisher = "CN=Microsoft Corporation", string version = "1.0.0.0")
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("AppxManifest.xml", CompressionLevel.NoCompression);
            using var sw = new StreamWriter(entry.Open());
            sw.Write($"""<Package><Identity Name="{identityName}" Publisher="{publisher}" Version="{version}"/></Package>""");
        }
        return ms.ToArray();
    }

    [Fact]
    public async Task DownloadAndInstall_SameIdentityDifferentCatalogApp_BlocksBeforeInstall()
    {
        var msixBytes = CreateMsixPayload("Microsoft.MicrosoftEdge");
        var handler = new FlakyHandler(0, () =>
        {
            var resp = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(msixBytes)
            };
            resp.Content.Headers.ContentLength = msixBytes.Length;
            return resp;
        });

        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "scummvm",
                  "packageName": "Microsoft.MicrosoftEdge",
                  "packageFamilyName": "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
                  "current": true
                }
              ]
            }
            """);

        var scummvm = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0" };
        var dosbox = new CatalogItem
        {
            Id = "dosbox",
            Name = "DOSBox Pure",
            Version = "1.0.0",
            DownloadUrl = "https://example.com/dosbox.msix"
        };
        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([scummvm, dosbox]);

        var pkg = new FakePackageService
        {
            PreInstalled =
            [
                new InstalledPackage
                {
                    Name = "Microsoft.MicrosoftEdge",
                    PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
                    Publisher = "CN=Microsoft Corporation",
                    Origin = InstalledPackage.OriginDeveloperSigned
                }
            ]
        };

        var service = new PackageInstallService(
            new CacheService(Path.Combine(_dir, "cache")),
            pkg,
            new HttpClient(handler),
            log: null,
            localOverride: null,
            versionChecker: checker);

        var result = await service.DownloadAndInstallAsync(dosbox);

        Assert.False(result.Success);
        Assert.Equal(InstallFailureStage.Conflict, result.Stage);
        Assert.Contains("ScummVM", result.Message);
        Assert.Empty(pkg.Installed);
    }

    [Fact]
    public async Task DownloadAndInstall_SameIdentitySameCatalogApp_AllowsInPlaceUpdate()
    {
        var msixBytes = CreateMsixPayload("Microsoft.MicrosoftEdge.ScummVM");
        var handler = new FlakyHandler(0, () =>
        {
            var resp = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(msixBytes)
            };
            resp.Content.Headers.ContentLength = msixBytes.Length;
            return resp;
        });

        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "scummvm",
                  "packageName": "Microsoft.MicrosoftEdge.ScummVM",
                  "packageFamilyName": "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
                  "current": true
                }
              ]
            }
            """);

        var scummvm = new CatalogItem
        {
            Id = "scummvm",
            Name = "ScummVM",
            Version = "2.9.1",
            DownloadUrl = "https://example.com/scummvm.msix"
        };
        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([scummvm]);

        var pkg = new FakePackageService
        {
            PreInstalled =
            [
                new InstalledPackage
                {
                    Name = "Microsoft.MicrosoftEdge.ScummVM",
                    PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
                    Publisher = "CN=Microsoft Corporation",
                    Origin = InstalledPackage.OriginDeveloperSigned
                }
            ]
        };

        var service = new PackageInstallService(
            new CacheService(Path.Combine(_dir, "cache")),
            pkg,
            new HttpClient(handler),
            log: null,
            localOverride: null,
            versionChecker: checker);

        var result = await service.DownloadAndInstallAsync(scummvm);

        Assert.True(result.Success);
        Assert.Single(pkg.Installed);
    }

    [Fact]
    public async Task DownloadAndInstall_ManifestVersionLowerThanCatalog_RecordsLocalVersionOverrideAndClearsOutdatedUntilNextRelease()
    {
        // Real-world case: Inferno catalog lists 0.4.2.1, but the MSIX manifest declares 0.4.2.0.
        var msixBytes = CreateMsixPayload("inferno", "CN=danwo", version: "0.4.2.0");
        var handler = new FlakyHandler(0, () =>
        {
            var resp = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(msixBytes)
            };
            resp.Content.Headers.ContentLength = msixBytes.Length;
            return resp;
        });

        var localPath = Path.Combine(_dir, "local-ver-overrides.json");
        using var local = new LocalOverrideService(localPath);
        using var shipped = new PackageOverrideService();
        var inferno = new CatalogItem
        {
            Id = "inferno",
            Name = "Inferno",
            Version = "0.4.2.1",
            DownloadUrl = "https://example.com/inferno-uwp_0.4.2.1_x64.msix"
        };
        var checker = new VersionCheckerService(shipped, cache: null, localOverrideService: local);
        checker.SetCatalog([inferno]);

        var pkgSvc = new FakePackageService();
        var service = new PackageInstallService(
            new CacheService(Path.Combine(_dir, "cache-inferno")),
            pkgSvc,
            new HttpClient(handler),
            log: null,
            localOverride: local,
            versionChecker: checker);

        var result = await service.DownloadAndInstallAsync(inferno);

        Assert.True(result.Success);
        Assert.Equal(1, local.VersionOverrideCount);
        Assert.True(local.TryGetPackageVersion("inferno", "0.4.2.1", out var mapped));
        Assert.Equal("0.4.2.0", mapped);

        // Reload from disk to verify persistence across restarts
        using var reloadedLocal = new LocalOverrideService(localPath);
        reloadedLocal.Load();
        var reloadedChecker = new VersionCheckerService(shipped, cache: null, localOverrideService: reloadedLocal);
        reloadedChecker.SetCatalog([inferno]);

        var installed = new InstalledPackage
        {
            Name = "Inferno",
            PackageFamilyName = "inferno_vfvyvkbgajpwg",
            Version = "0.4.2.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        // Neither FindCatalogMatch nor ResolveInstalledPackages reports a false update
        Assert.False(reloadedChecker.FindCatalogMatch(installed).isOutdated);
        var resolved = reloadedChecker.ResolveInstalledPackages([installed]);
        Assert.True(resolved.ContainsKey("inferno"));
        Assert.False(resolved["inferno"].IsOutdated);

        // When the catalog publishes a genuinely newer release (0.4.3.0), update badge returns!
        inferno.Version = "0.4.3.0";
        Assert.True(reloadedChecker.FindCatalogMatch(installed).isOutdated);
        Assert.True(reloadedChecker.ResolveInstalledPackages([installed])["inferno"].IsOutdated);
    }

    [Fact]
    public async Task DownloadAndInstall_ManifestVersionMatchesCatalog_DoesNotRecordVersionOverride()
    {
        var msixBytes = CreateMsixPayload("CrispyDoom", "CN=danwo", version: "7.2.0.0");
        var handler = new FlakyHandler(0, () =>
        {
            var resp = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(msixBytes)
            };
            resp.Content.Headers.ContentLength = msixBytes.Length;
            return resp;
        });

        using var local = new LocalOverrideService(Path.Combine(_dir, "local-no-ver.json"));
        var item = new CatalogItem
        {
            Id = "crispy-doom",
            Name = "Crispy Doom",
            Version = "7.2.0",
            DownloadUrl = "https://example.com/crispy.msix"
        };
        var service = new PackageInstallService(
            new CacheService(Path.Combine(_dir, "cache-crispy")),
            new FakePackageService(),
            new HttpClient(handler),
            log: null,
            localOverride: local);

        var result = await service.DownloadAndInstallAsync(item);

        Assert.True(result.Success);
        Assert.Equal(0, local.VersionOverrideCount);
    }
}
