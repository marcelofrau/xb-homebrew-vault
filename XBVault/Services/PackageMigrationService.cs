#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XBVault.Helpers;
using XBVault.Models;

namespace XBVault.Services;

/// <summary>
/// Orchestrates identity-change migrations for Xbox UWP packages:
/// <list type="bullet">
///   <item><description><b>Coexist mode</b> (distinct PFN): backup LocalState → install new → restore LocalState → uninstall old.</description></item>
///   <item><description><b>Swap mode</b> (same PFN, explicit confirmation): backup LocalState → uninstall old → install new → restore LocalState.</description></item>
/// </list>
/// Non-negotiable safety invariants: never uninstall before backing up, never
/// uninstall old before installing new in Coexist mode, and never discard the
/// backup zip on restore failure or completion.
/// </summary>
public sealed class PackageMigrationService
{
    private static readonly string DefaultBackupRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "XBVault",
        "backups");

    private readonly PackageInstallService _installService;
    private readonly IXboxPackageService _packageService;
    private readonly IPortalAppFilesService _portal;
    private readonly VersionCheckerService? _versionChecker;
    private readonly LocalOverrideService? _localOverride;
    private readonly string _backupRootDir;
    private readonly IAppLogger _log;

    public PackageMigrationService(
        PackageInstallService installService,
        IXboxPackageService packageService,
        IPortalAppFilesService portal,
        VersionCheckerService? versionChecker = null,
        LocalOverrideService? localOverride = null,
        string? backupRootDir = null,
        IAppLogger? log = null)
    {
        _installService = installService;
        _packageService = packageService;
        _portal = portal;
        _versionChecker = versionChecker;
        _localOverride = localOverride;
        _backupRootDir = string.IsNullOrWhiteSpace(backupRootDir) ? DefaultBackupRoot : backupRootDir;
        _log = log ?? new SerilogAdapter();
    }

    public string GetBackupDirectory(string catalogId)
        => Path.Combine(_backupRootDir, SanitizePathSegment(catalogId));

    public IReadOnlyList<string> GetBackupsForCatalog(string catalogId)
    {
        var dir = GetBackupDirectory(catalogId);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*.zip")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();
    }

    public int PruneOldBackups(string catalogId, int keepCount = 2)
    {
        if (keepCount < 1) keepCount = 1;
        var backups = GetBackupsForCatalog(catalogId);
        var removed = 0;
        for (var i = keepCount; i < backups.Count; i++)
        {
            try
            {
                File.Delete(backups[i]);
                removed++;
            }
            catch (Exception ex)
            {
                _log.Warn($"Migration backup prune skipped '{backups[i]}': {ex.Message}");
            }
        }
        return removed;
    }

    public async Task<PackageMigrationResult> MigrateAsync(
        PackageMigrationRequest request,
        IProgress<InstallProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var item = request.Item;
        var oldPkg = request.OldPackage;
        if (string.IsNullOrWhiteSpace(oldPkg.FullName))
        {
            return new PackageMigrationResult
            {
                Success = false,
                FailedStage = PackageMigrationStage.Preparation,
                Message = "Cannot migrate: installed package FullName is missing."
            };
        }

        // Step 1: Download, extract, classify and parse artifact manifest
        var prepareProgress = new Progress<InstallProgressInfo>(p =>
            progress?.Report(new InstallProgressInfo { Total = p.Total * 0.30, File = p.File, Status = p.Status, CurrentFile = p.CurrentFile }));
        var (artifact, prepFailure) = await _installService.PreparePackageAsync(item, request.DownloadUrl, prepareProgress, cancellationToken);
        if (prepFailure is not null || artifact is null)
        {
            return new PackageMigrationResult
            {
                Success = false,
                FailedStage = PackageMigrationStage.Preparation,
                Message = prepFailure?.Message ?? "Failed to prepare package for migration."
            };
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Step 2: Inspect installed packages to determine Coexist vs Swap mode and guard collisions
        var preInstall = await _packageService.GetInstalledPackagesAsync();
        var isSamePfnWithOld = artifact.ManifestIdentity is not null &&
                               PackageIdentityComparer.IsSameIdentity(artifact.ManifestIdentity, oldPkg);
        var mode = isSamePfnWithOld ? PackageMigrationMode.Swap : PackageMigrationMode.Coexist;

        if (mode == PackageMigrationMode.Swap && !request.AllowSwap)
        {
            return new PackageMigrationResult
            {
                Success = false,
                RequiresSwapConfirmation = true,
                Mode = mode,
                FailedStage = PackageMigrationStage.Preparation,
                Message = $"The new package uses the same identity as '{oldPkg.DisplayName ?? oldPkg.Name}'. Explicit swap confirmation is required before uninstalling the existing app."
            };
        }

        // Check for collision against any OTHER installed package (excluding OldPackage in Swap mode)
        var others = preInstall
            .Where(p => !string.Equals(p.FullName, oldPkg.FullName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var collisionCheck = PackageIdentityComparer.EvaluateInstallCompatibility(
            item, artifact.ManifestIdentity, others, _versionChecker);
        if (collisionCheck.Outcome == InstallCompatibilityOutcome.IdentityCollision)
        {
            return new PackageMigrationResult
            {
                Success = false,
                Mode = mode,
                FailedStage = PackageMigrationStage.Preparation,
                Message = collisionCheck.Reason ?? "Package identity collides with another installed app."
            };
        }

        // Step 3: Backup LocalState BEFORE any uninstall (mandatory for Swap and whenever CopyExistingData or RemoveOldPackage is on)
        string? backupPath = null;
        var hasBackupContent = false;
        var shouldBackup = request.CopyExistingData || mode == PackageMigrationMode.Swap || request.RemoveOldPackage;
        if (shouldBackup)
        {
            progress?.Report(new InstallProgressInfo { Total = 0.35, Status = $"Backing up {oldPkg.DisplayName ?? oldPkg.Name} LocalState..." });
            var (savedPath, hasFiles, backupError) = await BackupLocalStateAsync(
                item.Id, oldPkg.FullName,
                new Progress<double>(p => progress?.Report(new InstallProgressInfo { Total = 0.35 + (p * 0.20), Status = "Backing up LocalState..." })),
                cancellationToken);

            if (backupError is not null)
            {
                return new PackageMigrationResult
                {
                    Success = false,
                    Mode = mode,
                    FailedStage = PackageMigrationStage.Backup,
                    Message = $"Backup failed before any package was modified: {backupError}"
                };
            }

            backupPath = savedPath;
            hasBackupContent = hasFiles;
        }

        // Step 4: Execute Swap or Coexist deployment sequence
        var oldRemoved = false;
        if (mode == PackageMigrationMode.Swap)
        {
            progress?.Report(new InstallProgressInfo { Total = 0.56, Status = $"Uninstalling {oldPkg.DisplayName ?? oldPkg.Name}..." });
            var uninstalled = await _packageService.UninstallPackageAsync(oldPkg.FullName);
            if (!uninstalled)
            {
                return new PackageMigrationResult
                {
                    Success = false,
                    Mode = mode,
                    FailedStage = PackageMigrationStage.UninstallOld,
                    BackupPath = backupPath,
                    Message = $"Could not uninstall '{oldPkg.DisplayName ?? oldPkg.Name}' for swap. Backup preserved at: {backupPath ?? "(none)"}"
                };
            }
            oldRemoved = true;
        }

        progress?.Report(new InstallProgressInfo { Total = 0.60, Status = $"Installing {item.Name}..." });
        var installProgress = new Progress<InstallProgressInfo>(p =>
            progress?.Report(new InstallProgressInfo { Total = 0.60 + (p.Total * 0.20), File = p.File, Status = p.Status, CurrentFile = p.CurrentFile }));
        var installedOk = await _packageService.InstallPackageAsync(
            artifact.MainPackage, artifact.Dependencies, installProgress, cancellationToken);

        if (!installedOk)
        {
            return new PackageMigrationResult
            {
                Success = false,
                Mode = mode,
                OldPackageRemoved = oldRemoved,
                FailedStage = PackageMigrationStage.InstallNew,
                BackupPath = backupPath,
                Message = backupPath is not null
                    ? $"Failed to install new package for {item.Name}. Backup preserved at: {backupPath}"
                    : $"Failed to install new package for {item.Name}."
            };
        }

        // Step 5: Discover the new package's FullName on console
        var postInstall = await _packageService.GetInstalledPackagesAsync();
        var newPkg = FindNewInstalledPackage(postInstall, preInstall, oldPkg, artifact.ManifestIdentity, mode);
        var newFullName = newPkg?.FullName;

        // Record local identity alias + version override if needed so future scans
        // resolve the new identity and manifest version immediately without false updates.
        RecordNewIdentityAliasIfNeeded(item, newPkg);
        RecordVersionOverrideIfNeeded(item, newPkg?.Version ?? artifact.ManifestIdentity?.Version);

        // Step 6: Restore LocalState into the new package (if requested and backup has files)
        var dataRestored = false;
        if (request.CopyExistingData && hasBackupContent && backupPath is not null)
        {
            if (string.IsNullOrWhiteSpace(newFullName))
            {
                return new PackageMigrationResult
                {
                    Success = false,
                    Mode = mode,
                    NewPackageInstalled = true,
                    OldPackageRemoved = oldRemoved,
                    FailedStage = PackageMigrationStage.Restore,
                    BackupPath = backupPath,
                    Message = $"New package was installed, but its FullName could not be located to restore LocalState. Backup preserved at: {backupPath}"
                };
            }

            progress?.Report(new InstallProgressInfo { Total = 0.82, Status = "Restoring LocalState to new package..." });
            var restoreError = await RestoreLocalStateAsync(
                newFullName, backupPath,
                new Progress<double>(p => progress?.Report(new InstallProgressInfo { Total = 0.82 + (p * 0.13), Status = "Restoring LocalState..." })),
                cancellationToken);

            if (restoreError is not null)
            {
                // Safety rule 4: keep new package installed, preserve backup zip,
                // and do NOT uninstall the old package in Coexist mode.
                return new PackageMigrationResult
                {
                    Success = false,
                    Mode = mode,
                    NewPackageInstalled = true,
                    OldPackageRemoved = oldRemoved,
                    DataRestored = false,
                    FailedStage = PackageMigrationStage.Restore,
                    BackupPath = backupPath,
                    NewPackageFullName = newFullName,
                    Message = $"New package was installed, but restoring LocalState failed ({restoreError}). Your backup is preserved at: {backupPath}"
                };
            }

            dataRestored = true;
        }

        // Step 7: In Coexist mode, uninstall old package ONLY after install + restore succeeded
        if (mode == PackageMigrationMode.Coexist && request.RemoveOldPackage)
        {
            progress?.Report(new InstallProgressInfo { Total = 0.96, Status = $"Removing old package ({oldPkg.DisplayName ?? oldPkg.Name})..." });
            oldRemoved = await _packageService.UninstallPackageAsync(oldPkg.FullName);
            if (!oldRemoved)
            {
                return new PackageMigrationResult
                {
                    Success = false,
                    Mode = mode,
                    NewPackageInstalled = true,
                    OldPackageRemoved = false,
                    DataRestored = dataRestored,
                    FailedStage = PackageMigrationStage.CleanupOld,
                    BackupPath = backupPath,
                    NewPackageFullName = newFullName,
                    Message = $"New package installed and migrated, but removing the old package '{oldPkg.FullName}' failed. You can remove it from the Installed tab. Backup preserved at: {backupPath ?? "(none)"}"
                };
            }
        }

        progress?.Report(new InstallProgressInfo { Total = 1.0, Status = "Migration complete!" });
        return new PackageMigrationResult
        {
            Success = true,
            Mode = mode,
            NewPackageInstalled = true,
            OldPackageRemoved = oldRemoved,
            DataRestored = dataRestored,
            BackupPath = backupPath,
            NewPackageFullName = newFullName,
            Message = backupPath is not null
                ? $"Migration complete. Backup kept at: {backupPath}"
                : "Migration complete."
        };
    }

    private async Task<(string? BackupPath, bool HasFiles, string? Error)> BackupLocalStateAsync(
        string catalogId,
        string oldPackageFullName,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var backupDir = GetBackupDirectory(catalogId);
        Directory.CreateDirectory(backupDir);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var zipPath = Path.Combine(backupDir, $"{SanitizePathSegment(oldPackageFullName)}-{stamp}.zip");

        try
        {
            ct.ThrowIfCancellationRequested();
            var localStatePath = PortalAppFilesService.BuildLocalStatePath(oldPackageFullName);
            var folderEntry = new SftpEntry
            {
                Name = "LocalState",
                FullPath = localStatePath,
                IsDirectory = true,
                IsPortal = true
            };

            await _portal.DownloadFolderAsZipAsync(folderEntry, zipPath, progress);

            var hasFiles = false;
            if (File.Exists(zipPath))
            {
                using var archive = ZipFile.OpenRead(zipPath);
                hasFiles = archive.Entries.Any(e => !string.IsNullOrEmpty(e.Name));
            }

            _log.Info($"Migration backup created: '{zipPath}' (hasFiles={hasFiles})");
            return (zipPath, hasFiles, null);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, $"Migration backup failed for '{oldPackageFullName}'");
            try
            {
                if (File.Exists(zipPath))
                    File.Delete(zipPath);
            }
            catch (Exception cleanupEx)
            {
                _log.Debug($"Incomplete backup cleanup failed: {cleanupEx.Message}");
            }
            return (null, false, ex.Message);
        }
    }

    private async Task<string?> RestoreLocalStateAsync(
        string newPackageFullName,
        string backupZipPath,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var tempExtract = Path.Combine(Path.GetTempPath(), "XBVault", "migration-restore", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempExtract);

        try
        {
            ct.ThrowIfCancellationRequested();
            ZipFile.ExtractToDirectory(backupZipPath, tempExtract);

            // Ensure LocalState folder exists on the new package (some freshly installed
            // packages don't create LocalState until first launch).
            var pkgDataPath = PortalAppFilesService.BuildPackageDataPath(newPackageFullName);
            try
            {
                var topEntries = await _portal.ListDirectoryAsync(pkgDataPath);
                if (!topEntries.Any(e => e.IsDirectory && e.Name.Equals("LocalState", StringComparison.OrdinalIgnoreCase)))
                    await _portal.CreateFolderAsync(pkgDataPath, "LocalState");
            }
            catch (Exception ex)
            {
                _log.Debug($"Ensure LocalState directory check skipped/retried: {ex.Message}");
            }

            var targetLocalState = PortalAppFilesService.BuildLocalStatePath(newPackageFullName);
            await _portal.UploadTreeAsync(targetLocalState, tempExtract, progress);
            _log.Info($"Migration restore uploaded to '{targetLocalState}'");
            return null;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, $"Migration restore failed for '{newPackageFullName}' (backup preserved at '{backupZipPath}')");
            return ex.Message;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempExtract))
                    Directory.Delete(tempExtract, true);
            }
            catch (Exception ex)
            {
                _log.Debug($"Migration restore temp cleanup failed: {ex.Message}");
            }
        }
    }

    private static InstalledPackage? FindNewInstalledPackage(
        List<InstalledPackage> postInstall,
        List<InstalledPackage> preInstall,
        InstalledPackage oldPkg,
        PackageManifestIdentity? manifestIdentity,
        PackageMigrationMode mode)
    {
        if (manifestIdentity is not null)
        {
            var byManifest = postInstall.FirstOrDefault(p =>
                (mode == PackageMigrationMode.Swap || !string.Equals(p.FullName, oldPkg.FullName, StringComparison.OrdinalIgnoreCase)) &&
                PackageIdentityComparer.IsSameIdentity(manifestIdentity, p));
            if (byManifest is not null)
                return byManifest;
        }

        var preFullNames = preInstall
            .Select(p => p.FullName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return postInstall.FirstOrDefault(p =>
            !string.IsNullOrWhiteSpace(p.FullName) &&
            !preFullNames.Contains(p.FullName));
    }

    private void RecordNewIdentityAliasIfNeeded(CatalogItem item, InstalledPackage? newPkg)
    {
        if (_localOverride is null || newPkg is null || string.IsNullOrWhiteSpace(item.Id))
            return;

        if (_versionChecker is not null &&
            _versionChecker.ResolveCatalogMatch(newPkg) is { } resolved &&
            resolved.Item.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase))
            return;

        if (VersionCheckerService.IsPackageMatchBasic(item, newPkg))
            return;

        _localOverride.AddOrUpdateAlias(new PackageIdentityAlias
        {
            CatalogId = item.Id,
            PackageName = string.IsNullOrWhiteSpace(newPkg.Name) ? null : newPkg.Name,
            PackageFamilyName = string.IsNullOrWhiteSpace(newPkg.PackageFamilyName) ? null : newPkg.PackageFamilyName,
            Current = true
        });
    }

    private void RecordVersionOverrideIfNeeded(CatalogItem item, string? installedVersion)
    {
        if (_localOverride is null ||
            string.IsNullOrWhiteSpace(item.Id) ||
            string.IsNullOrWhiteSpace(item.Version) ||
            string.IsNullOrWhiteSpace(installedVersion))
            return;

        if (!VersionComparison.IsNewer(item.Version, installedVersion))
            return;

        _log.Info($"Migration version override: recording '{item.Id}' catalog v{item.Version} → package v{installedVersion}");
        _localOverride.AddOrUpdateVersionOverride(item.Id, item.Version, installedVersion);
    }

    private static string SanitizePathSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "unknown" : cleaned;
    }
}
