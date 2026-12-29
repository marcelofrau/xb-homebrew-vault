using System.IO.Compression;
using System.Net;
using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class PackageMigrationServiceTests : IDisposable
{
    private readonly string _dir;
    private readonly string _backupDir;

    public PackageMigrationServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-migration-p3", Guid.NewGuid().ToString("N"));
        _backupDir = Path.Combine(_dir, "backups");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private sealed class FakePortalAppFilesService : IPortalAppFilesService
    {
        public List<string> Operations { get; } = [];
        public Dictionary<string, string> RemoteFilesToBackup { get; } = new()
        {
            ["scummvm.ini"] = "[scummvm]\nversioninfo=2.8",
            ["saves/monkey.s01"] = "SAVE_DATA_123"
        };
        public Dictionary<string, string> UploadedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> CreatedFolders { get; } = [];
        public bool FailBackup { get; set; }
        public bool FailUpload { get; set; }
        public bool NewPackageHasLocalStateDir { get; set; } = true;

        public Task<List<SftpEntry>> ListDirectoryAsync(string path)
        {
            if (NewPackageHasLocalStateDir)
                return Task.FromResult(new List<SftpEntry> { new() { Name = "LocalState", IsDirectory = true } });
            return Task.FromResult(new List<SftpEntry>());
        }

        public Task DownloadFolderAsZipAsync(SftpEntry folder, string destinationZipPath, IProgress<double>? progress = null)
        {
            Operations.Add("backup");
            if (FailBackup)
                throw new HttpRequestException("Simulated portal backup failure");

            using var fs = File.Create(destinationZipPath);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
            foreach (var (relPath, content) in RemoteFilesToBackup)
            {
                var entry = zip.CreateEntry(relPath);
                using var sw = new StreamWriter(entry.Open());
                sw.Write(content);
            }
            progress?.Report(1.0);
            return Task.CompletedTask;
        }

        public Task CreateFolderAsync(string folderPath, string folderName)
        {
            CreatedFolders.Add($"{folderPath.TrimEnd('\\')}\\{folderName}");
            return Task.CompletedTask;
        }

        public Task UploadTreeAsync(string targetPath, string localFolder, IProgress<double>? progress = null)
        {
            Operations.Add("restore");
            foreach (var file in Directory.EnumerateFiles(localFolder, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(localFolder, file).Replace('\\', '/');
                UploadedFiles[$"{targetPath}|{rel}"] = File.ReadAllText(file);
                if (FailUpload)
                    throw new HttpRequestException("Simulated mid-upload portal failure");
            }
            progress?.Report(1.0);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeMigrationPackageService : IXboxPackageService
    {
        public List<string> Operations { get; }
        public List<InstalledPackage> Installed { get; } = [];
        public InstalledPackage? PackageAddedOnInstall { get; set; }
        public bool InstallSucceeds { get; set; } = true;
        public bool UninstallSucceeds { get; set; } = true;
        public List<string> UninstalledFullNames { get; } = [];

        public FakeMigrationPackageService(List<string> sharedOperations)
        {
            Operations = sharedOperations;
        }

        public Task<List<InstalledPackage>> GetInstalledPackagesAsync()
            => Task.FromResult(Installed.ToList());

        public Task<bool> UninstallPackageAsync(string packageFullName)
        {
            Operations.Add("uninstall");
            UninstalledFullNames.Add(packageFullName);
            if (UninstallSucceeds)
                Installed.RemoveAll(p => string.Equals(p.FullName, packageFullName, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(UninstallSucceeds);
        }

        public Task<bool> InstallPackageAsync(string packagePath, string[] dependencies, IProgress<InstallProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            Operations.Add("install");
            if (InstallSucceeds && PackageAddedOnInstall is not null)
                Installed.Add(PackageAddedOnInstall);
            return Task.FromResult(InstallSucceeds);
        }

        public Task<bool> InstallPackageAsync(string filePath, IProgress<double>? progress = null) => Task.FromResult(InstallSucceeds);
        public Task<(bool Success, string? ErrorMessage)> LaunchPackageAsync(string packageFullName, string packageRelativeId) => Task.FromResult((true, (string?)null));
        public Task<HashSet<string>> GetRunningPackageNamesAsync() => Task.FromResult(new HashSet<string>());
        public Task<bool> SuspendPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> TerminatePackageAsync(string packageFullName) => Task.FromResult(true);
    }

    private sealed class StaticBytesHandler(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            resp.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(resp);
        }
    }

    private static byte[] BuildMsixBytes(string identityName, string publisher = "CN=Microsoft Corporation", string version = "2.9.0.0")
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

    private (PackageMigrationService service, FakePortalAppFilesService portal, FakeMigrationPackageService xbox, LocalOverrideService local) BuildFixture(
        string newManifestName,
        string newPublisher = "CN=Microsoft Corporation")
    {
        var portal = new FakePortalAppFilesService();
        var xbox = new FakeMigrationPackageService(portal.Operations);
        var local = new LocalOverrideService(Path.Combine(_dir, "local-overrides.json"));
        var overrides = new PackageOverrideService();
        var checker = new VersionCheckerService(overrides, cache: null, localOverrideService: local);
        checker.SetCatalog([new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0" }]);

        var http = new HttpClient(new StaticBytesHandler(BuildMsixBytes(newManifestName, newPublisher)));
        var cache = new CacheService(Path.Combine(_dir, "cache"));
        var install = new PackageInstallService(cache, xbox, http, log: null, localOverride: local, versionChecker: checker);
        var migration = new PackageMigrationService(install, xbox, portal, checker, local, _backupDir);
        return (migration, portal, xbox, local);
    }

    [Fact]
    public async Task CoexistMigration_BacksUpInstallsRestoresThenUninstallsOld_AndRetainsBackup()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge.ScummVM");
        portal.NewPackageHasLocalStateDir = false;

        var oldPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            FullName = "ScummVMLauncher_2.8.0.0_x64__oldhash",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);
        xbox.PackageAddedOnInstall = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            FullName = "Microsoft.MicrosoftEdge.ScummVM_2.9.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Version = "2.9.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        var item = new CatalogItem
        {
            Id = "scummvm",
            Name = "ScummVM",
            Version = "2.9.0",
            DownloadUrl = "https://example.com/scummvm-2.9.msix"
        };

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = item,
            OldPackage = oldPkg,
            CopyExistingData = true
        });

        Assert.True(result.Success);
        Assert.Equal(PackageMigrationMode.Coexist, result.Mode);
        Assert.True(result.NewPackageInstalled);
        Assert.True(result.DataRestored);
        Assert.True(result.OldPackageRemoved);
        Assert.Equal(xbox.PackageAddedOnInstall.FullName, result.NewPackageFullName);

        // Strict safety ordering: backup -> install -> restore -> uninstall
        Assert.Equal(["backup", "install", "restore", "uninstall"], portal.Operations);

        // Backup zip retained on disk
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));

        // LocalState folder created and files uploaded to new package
        Assert.Contains(portal.CreatedFolders, f => f.EndsWith(@"\LocalState", StringComparison.OrdinalIgnoreCase));
        var expectedTarget = PortalAppFilesService.BuildLocalStatePath(xbox.PackageAddedOnInstall.FullName);
        Assert.Equal("SAVE_DATA_123", portal.UploadedFiles[$"{expectedTarget}|saves/monkey.s01"]);
        Assert.Single(xbox.UninstalledFullNames, oldPkg.FullName);
    }

    [Fact]
    public async Task CoexistMigration_PartialUploadFailure_LeavesNewInstalledKeepsOldAndPreservesBackup()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge.ScummVM");
        portal.FailUpload = true;

        var oldPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            FullName = "ScummVMLauncher_2.8.0.0_x64__oldhash",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);
        xbox.PackageAddedOnInstall = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            FullName = "Microsoft.MicrosoftEdge.ScummVM_2.9.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg,
            CopyExistingData = true
        });

        Assert.False(result.Success);
        Assert.Equal(PackageMigrationStage.Restore, result.FailedStage);
        Assert.True(result.NewPackageInstalled);
        Assert.False(result.OldPackageRemoved);
        Assert.False(result.DataRestored);
        Assert.Empty(xbox.UninstalledFullNames);

        // Backup must stay intact and its path surfaced to the user
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
        Assert.Contains(result.BackupPath!, result.Message);
    }

    [Fact]
    public async Task CoexistMigration_BackupFailure_AbortsBeforeAnyInstallOrUninstall()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge.ScummVM");
        portal.FailBackup = true;

        var oldPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            FullName = "ScummVMLauncher_2.8.0.0_x64__oldhash",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg,
            CopyExistingData = true
        });

        Assert.False(result.Success);
        Assert.Equal(PackageMigrationStage.Backup, result.FailedStage);
        Assert.Equal(["backup"], portal.Operations);
        Assert.Empty(xbox.UninstalledFullNames);
        Assert.Empty(service.GetBackupsForCatalog("scummvm"));
    }

    [Fact]
    public async Task SwapMigration_WithoutExplicitAllowSwap_IsBlockedBeforeBackupOrUninstall()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge");

        var oldPkg = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            FullName = "Microsoft.MicrosoftEdge_2.8.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg,
            AllowSwap = false
        });

        Assert.False(result.Success);
        Assert.True(result.RequiresSwapConfirmation);
        Assert.Equal(PackageMigrationMode.Swap, result.Mode);
        Assert.Equal(PackageMigrationStage.Preparation, result.FailedStage);
        Assert.Empty(portal.Operations);
        Assert.Empty(xbox.UninstalledFullNames);
    }

    [Fact]
    public async Task SwapMigration_WithAllowSwap_BacksUpBeforeUninstallThenInstallsAndRestores()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge");

        var oldPkg = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            FullName = "Microsoft.MicrosoftEdge_2.8.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);
        xbox.PackageAddedOnInstall = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            FullName = "Microsoft.MicrosoftEdge_2.9.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg,
            CopyExistingData = true,
            AllowSwap = true
        });

        Assert.True(result.Success);
        Assert.Equal(PackageMigrationMode.Swap, result.Mode);
        Assert.True(result.NewPackageInstalled);
        Assert.True(result.OldPackageRemoved);
        Assert.True(result.DataRestored);
        Assert.Equal(["backup", "uninstall", "install", "restore"], portal.Operations);
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
    }

    [Fact]
    public void PruneOldBackups_KeepsNewestCount()
    {
        var (service, _, _, _) = BuildFixture("Microsoft.MicrosoftEdge.ScummVM");
        var dir = service.GetBackupDirectory("scummvm");
        Directory.CreateDirectory(dir);

        var oldest = Path.Combine(dir, "old-1.zip");
        var middle = Path.Combine(dir, "old-2.zip");
        var newest = Path.Combine(dir, "old-3.zip");
        File.WriteAllText(oldest, "1");
        File.SetLastWriteTimeUtc(oldest, DateTime.UtcNow.AddMinutes(-30));
        File.WriteAllText(middle, "2");
        File.SetLastWriteTimeUtc(middle, DateTime.UtcNow.AddMinutes(-20));
        File.WriteAllText(newest, "3");
        File.SetLastWriteTimeUtc(newest, DateTime.UtcNow.AddMinutes(-10));

        var pruned = service.PruneOldBackups("scummvm", keepCount: 2);

        Assert.Equal(1, pruned);
        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(middle));
        Assert.True(File.Exists(newest));
    }

    [Fact]
    public void CustomInstall_CleanInstallGuard_SkipsSilentUninstallForLegacyIdentityAlias()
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

        var legacyPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var normalPkg = new InstalledPackage
        {
            Name = "RetroArch",
            PackageFamilyName = "RetroArch_hash",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        var newManifest = new PackageManifestIdentity("Microsoft.MicrosoftEdge.ScummVM", "CN=Microsoft Corporation");

        Assert.True(CustomInstallViewModel.ShouldSkipCleanUninstallForMigration(legacyPkg, newManifest, checker));
        Assert.False(CustomInstallViewModel.ShouldSkipCleanUninstallForMigration(normalPkg, newManifest, checker));
    }

    [Fact]
    public async Task MigrateAsync_MissingOldFullName_FailsAtPreparationWithoutSideEffects()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge.ScummVM");
        var oldPkg = new InstalledPackage { Name = "ScummVMLauncher", FullName = "" };

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg
        });

        Assert.False(result.Success);
        Assert.Equal(PackageMigrationStage.Preparation, result.FailedStage);
        Assert.Empty(portal.Operations);
        Assert.Empty(xbox.UninstalledFullNames);
    }

    [Fact]
    public async Task CoexistMigration_CollisionWithAnotherApp_BlocksBeforeBackupOrInstall()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge");

        var oldScumm = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            FullName = "ScummVMLauncher_2.8.0.0_x64__oldhash",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var realStoreEdge = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            DisplayName = "Microsoft Edge",
            FullName = "Microsoft.MicrosoftEdge_120.0.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginStore // Store app (3)
        };
        xbox.Installed.Add(oldScumm);
        xbox.Installed.Add(realStoreEdge);

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldScumm
        });

        Assert.False(result.Success);
        Assert.Equal(PackageMigrationStage.Preparation, result.FailedStage);
        Assert.Contains("Microsoft Edge", result.Message);
        Assert.Empty(portal.Operations);
        Assert.Empty(xbox.UninstalledFullNames);
    }

    [Fact]
    public async Task CoexistMigration_EmptyLocalStateBackup_SkipsRestoreAndSucceeds()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge.ScummVM");
        portal.RemoteFilesToBackup.Clear();

        var oldPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            FullName = "ScummVMLauncher_2.8.0.0_x64__oldhash",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);
        xbox.PackageAddedOnInstall = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            FullName = "Microsoft.MicrosoftEdge.ScummVM_2.9.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg,
            CopyExistingData = true
        });

        Assert.True(result.Success);
        Assert.False(result.DataRestored);
        Assert.True(result.OldPackageRemoved);
        Assert.Equal(["backup", "install", "uninstall"], portal.Operations);
    }

    [Fact]
    public async Task CoexistMigration_StartCleanWithoutRemovingOld_SkipsBackupAndKeepsOld()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge.ScummVM");

        var oldPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            FullName = "ScummVMLauncher_2.8.0.0_x64__oldhash",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);
        xbox.PackageAddedOnInstall = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            FullName = "Microsoft.MicrosoftEdge.ScummVM_2.9.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg,
            CopyExistingData = false,
            RemoveOldPackage = false
        });

        Assert.True(result.Success);
        Assert.Null(result.BackupPath);
        Assert.False(result.DataRestored);
        Assert.False(result.OldPackageRemoved);
        Assert.Equal(["install"], portal.Operations);
    }

    [Fact]
    public async Task CoexistMigration_StartCleanWithRemoveOld_StillBacksUpBeforeUninstallingOld()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge.ScummVM");

        var oldPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            FullName = "ScummVMLauncher_2.8.0.0_x64__oldhash",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);
        xbox.PackageAddedOnInstall = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            FullName = "Microsoft.MicrosoftEdge.ScummVM_2.9.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg,
            CopyExistingData = false,
            RemoveOldPackage = true
        });

        Assert.True(result.Success);
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
        Assert.False(result.DataRestored);
        Assert.True(result.OldPackageRemoved);
        Assert.Equal(["backup", "install", "uninstall"], portal.Operations);
    }

    [Fact]
    public async Task CoexistMigration_InstallFails_LeavesOldAndPreservesBackup()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge.ScummVM");
        xbox.InstallSucceeds = false;

        var oldPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            FullName = "ScummVMLauncher_2.8.0.0_x64__oldhash",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg
        });

        Assert.False(result.Success);
        Assert.Equal(PackageMigrationStage.InstallNew, result.FailedStage);
        Assert.False(result.OldPackageRemoved);
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
        Assert.Empty(xbox.UninstalledFullNames);
    }

    [Fact]
    public async Task CoexistMigration_CleanupOldFails_ReportsCleanupStageAndKeepsBackup()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge.ScummVM");
        xbox.UninstallSucceeds = false;

        var oldPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            FullName = "ScummVMLauncher_2.8.0.0_x64__oldhash",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);
        xbox.PackageAddedOnInstall = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            FullName = "Microsoft.MicrosoftEdge.ScummVM_2.9.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg
        });

        Assert.False(result.Success);
        Assert.Equal(PackageMigrationStage.CleanupOld, result.FailedStage);
        Assert.True(result.NewPackageInstalled);
        Assert.True(result.DataRestored);
        Assert.False(result.OldPackageRemoved);
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
    }

    [Fact]
    public async Task SwapMigration_UninstallOldFails_AbortsBeforeInstallAndPreservesBackup()
    {
        var (service, portal, xbox, _) = BuildFixture("Microsoft.MicrosoftEdge");
        xbox.UninstallSucceeds = false;

        var oldPkg = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            FullName = "Microsoft.MicrosoftEdge_2.8.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg,
            AllowSwap = true
        });

        Assert.False(result.Success);
        Assert.Equal(PackageMigrationStage.UninstallOld, result.FailedStage);
        Assert.False(result.OldPackageRemoved);
        Assert.Equal(["backup", "uninstall"], portal.Operations);
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
    }

    [Fact]
    public async Task CoexistMigration_RecordsLocalIdentityAlias_WhenNewIdentityIsUnmatched()
    {
        var (service, _, xbox, local) = BuildFixture("Microsoft.MicrosoftEdge");

        var oldPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            FullName = "ScummVMLauncher_2.8.0.0_x64__oldhash",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);
        xbox.PackageAddedOnInstall = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            FullName = "Microsoft.MicrosoftEdge_2.9.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        var result = await service.MigrateAsync(new PackageMigrationRequest
        {
            Item = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0", DownloadUrl = "https://example.com/scummvm.msix" },
            OldPackage = oldPkg
        });

        Assert.True(result.Success);
        Assert.True(local.TryGetIdentityAlias("Microsoft.MicrosoftEdge_8wekyb3d8bbwe", null, out var recorded));
        Assert.Equal("scummvm", recorded?.CatalogId);
        Assert.True(recorded?.Current);
    }

    [Fact]
    public async Task BrowseViewModel_SwapMigration_PromptsExplicitSwapAndRetriesWithAllowSwap()
    {
        var portal = new FakePortalAppFilesService();
        var xbox = new FakeMigrationPackageService(portal.Operations);
        var local = new LocalOverrideService(Path.Combine(_dir, "local-swap.json"));
        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "scummvm",
                  "packageName": "Microsoft.MicrosoftEdge",
                  "packageFamilyName": "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
                  "current": false
                }
              ]
            }
            """);

        var item = new CatalogItem
        {
            Id = "scummvm",
            Name = "ScummVM",
            Version = "2.9.0",
            DownloadUrl = "https://example.com/scummvm-swap.msix"
        };
        var checker = new VersionCheckerService(overrides, cache: null, localOverrideService: local);
        checker.SetCatalog([item]);

        var oldPkg = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            FullName = "Microsoft.MicrosoftEdge_2.8.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);
        xbox.PackageAddedOnInstall = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            FullName = "Microsoft.MicrosoftEdge_2.9.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Version = "2.9.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        var http = new HttpClient(new StaticBytesHandler(BuildMsixBytes("Microsoft.MicrosoftEdge")));
        var cache = new CacheService(Path.Combine(_dir, "cache-swap"));
        var install = new PackageInstallService(cache, xbox, http, log: null, localOverride: local, versionChecker: checker);
        var migration = new PackageMigrationService(install, xbox, portal, checker, local, _backupDir);

        var auth = new ConnectedAuthStub();
        using var vm = new BrowseViewModel(install, auth, xbox, new CatalogApiService(), overrides, checker, migration);
        var initialConfirmCalls = 0;
        var swapConfirmCalls = 0;
        vm.ConfirmMigrationAsync = (_, _) =>
        {
            initialConfirmCalls++;
            return Task.FromResult((Confirmed: true, CopyExistingData: true, AllowSwap: false));
        };
        vm.ConfirmSwapMigrationAsync = (_, _) =>
        {
            swapConfirmCalls++;
            return Task.FromResult(true);
        };

        vm.SelectedItem = item;
        vm.SelectedInstalledPackage = oldPkg;

        await vm.InstallSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, initialConfirmCalls);
        Assert.Equal(1, swapConfirmCalls);
        Assert.True(vm.InstallComplete);
        Assert.True(vm.InstallSuccess);
        Assert.Equal(["backup", "uninstall", "install", "restore"], portal.Operations);
    }

    [Fact]
    public async Task BrowseViewModel_SwapMigration_DeclinedCancelsCleanlyWithoutUninstall()
    {
        var portal = new FakePortalAppFilesService();
        var xbox = new FakeMigrationPackageService(portal.Operations);
        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "scummvm",
                  "packageName": "Microsoft.MicrosoftEdge",
                  "packageFamilyName": "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
                  "current": false
                }
              ]
            }
            """);

        var item = new CatalogItem
        {
            Id = "scummvm",
            Name = "ScummVM",
            Version = "2.9.0",
            DownloadUrl = "https://example.com/scummvm-swap-cancel.msix"
        };
        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([item]);

        var oldPkg = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            FullName = "Microsoft.MicrosoftEdge_2.8.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        xbox.Installed.Add(oldPkg);

        var http = new HttpClient(new StaticBytesHandler(BuildMsixBytes("Microsoft.MicrosoftEdge")));
        var cache = new CacheService(Path.Combine(_dir, "cache-swap-cancel"));
        var install = new PackageInstallService(cache, xbox, http, log: null, localOverride: null, versionChecker: checker);
        var migration = new PackageMigrationService(install, xbox, portal, checker, null, _backupDir);

        var auth = new ConnectedAuthStub();
        using var vm = new BrowseViewModel(install, auth, xbox, new CatalogApiService(), overrides, checker, migration);
        vm.ConfirmMigrationAsync = (_, _) => Task.FromResult((true, true, false));
        vm.ConfirmSwapMigrationAsync = (_, _) => Task.FromResult(false);

        vm.SelectedItem = item;
        vm.SelectedInstalledPackage = oldPkg;

        await vm.InstallSelectedCommand.ExecuteAsync(null);

        Assert.False(vm.IsInstalling);
        Assert.False(vm.InstallComplete);
        Assert.Empty(portal.Operations);
        Assert.Empty(xbox.UninstalledFullNames);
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
}
