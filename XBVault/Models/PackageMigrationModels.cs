#nullable enable

namespace XBVault.Models;

public enum PackageMigrationMode
{
    /// <summary>
    /// New package has a distinct PFN and temporarily coexists with the old
    /// package: backup → install new → restore LocalState → uninstall old.
    /// </summary>
    Coexist,

    /// <summary>
    /// New package uses the exact same PFN as an existing package:
    /// backup → uninstall old → install new → restore LocalState.
    /// Requires explicit user confirmation (<see cref="PackageMigrationRequest.AllowSwap"/>).
    /// </summary>
    Swap
}

public enum PackageMigrationStage
{
    None,
    Preparation,
    Backup,
    UninstallOld,
    InstallNew,
    Restore,
    CleanupOld
}

public sealed class PackageMigrationRequest
{
    public required CatalogItem Item { get; init; }
    public required InstalledPackage OldPackage { get; init; }
    public string? DownloadUrl { get; init; }

    /// <summary>Copy existing LocalState into the new package (default true).</summary>
    public bool CopyExistingData { get; init; } = true;

    /// <summary>
    /// Explicit confirmation required when old and new share the same PFN and
    /// the old package must be uninstalled before installing the new one.
    /// </summary>
    public bool AllowSwap { get; init; }

    /// <summary>Remove the old package after install + restore complete in Coexist mode (default true).</summary>
    public bool RemoveOldPackage { get; init; } = true;
}

public sealed class PackageMigrationResult
{
    public bool Success { get; init; }
    public bool NewPackageInstalled { get; init; }
    public bool OldPackageRemoved { get; init; }
    public bool DataRestored { get; init; }
    public bool RequiresSwapConfirmation { get; init; }
    public PackageMigrationMode Mode { get; init; }
    public PackageMigrationStage FailedStage { get; init; }
    public string? BackupPath { get; init; }
    public string? NewPackageFullName { get; init; }
    public string? Message { get; init; }
}

public sealed record PreparedPackageArtifact(
    string MainPackage,
    string[] Dependencies,
    PackageManifestIdentity? ManifestIdentity);
