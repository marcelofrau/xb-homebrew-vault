using System.IO.Compression;
using XBVault.Helpers;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.Tests;

public class PackageIdentityComparerTests : IDisposable
{
    private readonly string _dir;

    public PackageIdentityComparerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-identity-p2", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private string WriteArchive(string extension, string entryPath, string xml)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}{extension}");
        using (var fs = File.Create(path))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry(entryPath);
            using var sw = new StreamWriter(entry.Open());
            sw.Write(xml);
        }
        return path;
    }

    [Fact]
    public void ParseMsixIdentity_ExtractsNamePublisherAndVersion_FromAppxManifest()
    {
        var path = WriteArchive(".msix", "AppxManifest.xml",
            """
            <Package>
              <Identity Version="2.9.0.0"
                        Publisher="CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"
                        Name="Microsoft.MicrosoftEdge.ScummVM" />
            </Package>
            """);

        var id = XboxResponseParser.ParseMsixIdentity(path);

        Assert.NotNull(id);
        Assert.Equal("Microsoft.MicrosoftEdge.ScummVM", id!.Name);
        Assert.Equal("CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", id.Publisher);
        Assert.Equal("2.9.0.0", id.Version);
    }

    [Fact]
    public void ParseMsixIdentity_ExtractsIdentity_FromBundleManifest()
    {
        var path = WriteArchive(".msixbundle", "AppxMetadata/AppxBundleManifest.xml",
            """<Bundle><Identity Name="ScummVM.Bundle" Publisher="CN=ScummVM &amp; Friends" Version="2.9.1.0"/></Bundle>""");

        var id = XboxResponseParser.ParseMsixIdentity(path);

        Assert.NotNull(id);
        Assert.Equal("ScummVM.Bundle", id!.Name);
        Assert.Equal("CN=ScummVM & Friends", id.Publisher);
        Assert.Equal("2.9.1.0", id.Version);
    }

    [Fact]
    public void IsSameIdentity_MatchesNormalizedPublisherAndCaseInsensitiveName()
    {
        var manifest = new PackageManifestIdentity(
            "Microsoft.MicrosoftEdge.ScummVM",
            "CN=Microsoft Corporation,O=Microsoft Corporation,C=US");
        var installed = new InstalledPackage
        {
            Name = "ScummVM Display",
            PackageFamilyName = "microsoft.microsoftedge.scummvm_8wekyb3d8bbwe",
            Publisher = "CN = Microsoft Corporation, O = Microsoft Corporation, C = US"
        };

        Assert.True(PackageIdentityComparer.IsSameIdentity(manifest, installed));
    }

    [Fact]
    public void IsSameIdentity_DifferentPublisher_ReturnsFalse()
    {
        var manifest = new PackageManifestIdentity("ScummVM", "CN=Microsoft Corporation");
        var installed = new InstalledPackage
        {
            Name = "ScummVM",
            PackageFamilyName = "ScummVM_oldhash",
            Publisher = "CN=ScummVM Team"
        };

        Assert.False(PackageIdentityComparer.IsSameIdentity(manifest, installed));
    }

    [Fact]
    public void NeedsIdentityMigration_TrueOnlyWhenIdentityDiffersAndVersionIsNewer()
    {
        var item = new CatalogItem
        {
            Id = "scummvm",
            Name = "ScummVM",
            Version = "2.9.0",
            PackageIdentity = new CatalogPackageIdentity
            {
                Name = "Microsoft.MicrosoftEdge.ScummVM",
                Publisher = "CN=Microsoft Corporation"
            }
        };
        var oldInstalled = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        Assert.True(PackageIdentityComparer.NeedsIdentityMigration(item, oldInstalled));

        // Same version -> no migration triggered
        oldInstalled.Version = "2.9.0.0";
        Assert.False(PackageIdentityComparer.NeedsIdentityMigration(item, oldInstalled));

        // Newer version installed -> no migration triggered
        oldInstalled.Version = "3.0.0.0";
        Assert.False(PackageIdentityComparer.NeedsIdentityMigration(item, oldInstalled));

        // Same identity + older version -> normal update, not migration
        var sameIdentityOlder = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        Assert.False(PackageIdentityComparer.NeedsIdentityMigration(item, sameIdentityOlder));
    }

    [Fact]
    public void NeedsIdentityMigration_DetectsLegacyAliasWhenCatalogVersionIsNewer()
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
        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([item]);

        var legacyPkg = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var currentPkg = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };

        Assert.True(PackageIdentityComparer.NeedsIdentityMigration(item, legacyPkg, checker));
        Assert.False(PackageIdentityComparer.NeedsIdentityMigration(item, currentPkg, checker));
    }

    [Fact]
    public void EvaluateInstallCompatibility_BlocksSameIdentityBelongingToDifferentCatalogApp()
    {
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
        var dosbox = new CatalogItem { Id = "dosbox", Name = "DOSBox Pure", Version = "1.0.0" };
        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([scummvm, dosbox]);

        var installedScummvm = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Version = "2.9.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var dosboxManifest = new PackageManifestIdentity("Microsoft.MicrosoftEdge", "CN=Microsoft Corporation", "1.0.0.0");

        var check = PackageIdentityComparer.EvaluateInstallCompatibility(
            dosbox, dosboxManifest, [installedScummvm], checker);

        Assert.Equal(InstallCompatibilityOutcome.IdentityCollision, check.Outcome);
        Assert.Same(scummvm, check.ConflictingCatalogItem);
        Assert.Contains("ScummVM", check.Reason);
    }

    [Fact]
    public void EvaluateInstallCompatibility_AllowsSameIdentityInPlaceUpdate()
    {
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

        var scummvm = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.1" };
        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([scummvm]);

        var installed = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge.ScummVM",
            PackageFamilyName = "Microsoft.MicrosoftEdge.ScummVM_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Version = "2.9.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var manifest = new PackageManifestIdentity("Microsoft.MicrosoftEdge.ScummVM", "CN=Microsoft Corporation", "2.9.1.0");

        var check = PackageIdentityComparer.EvaluateInstallCompatibility(
            scummvm, manifest, [installed], checker);

        Assert.Equal(InstallCompatibilityOutcome.InPlaceUpdate, check.Outcome);
        Assert.Same(installed, check.InstalledPackage);
    }

    [Fact]
    public void EvaluateInstallCompatibility_BlocksCollisionWithStoreOrSystemApp()
    {
        var scummvm = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0" };
        var realEdge = new InstalledPackage
        {
            Name = "Microsoft.MicrosoftEdge",
            DisplayName = "Microsoft Edge",
            PackageFamilyName = "Microsoft.MicrosoftEdge_8wekyb3d8bbwe",
            Publisher = "CN=Microsoft Corporation",
            Origin = InstalledPackage.OriginStore // Store (3)
        };
        var manifest = new PackageManifestIdentity("Microsoft.MicrosoftEdge", "CN=Microsoft Corporation");

        var check = PackageIdentityComparer.EvaluateInstallCompatibility(
            scummvm, manifest, [realEdge]);

        Assert.Equal(InstallCompatibilityOutcome.IdentityCollision, check.Outcome);
        Assert.Contains("Microsoft Edge", check.Reason);
    }

    [Fact]
    public void EvaluateInstallCompatibility_DetectsIdentityMigrationForLegacyAlias()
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

        var scummvm = new CatalogItem { Id = "scummvm", Name = "ScummVM", Version = "2.9.0" };
        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([scummvm]);

        var installedLegacy = new InstalledPackage
        {
            Name = "ScummVMLauncher",
            PackageFamilyName = "ScummVMLauncher_oldhash",
            Publisher = "CN=OldDev",
            Version = "2.8.0.0",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var newManifest = new PackageManifestIdentity("Microsoft.MicrosoftEdge.ScummVM", "CN=Microsoft Corporation", "2.9.0.0");

        var check = PackageIdentityComparer.EvaluateInstallCompatibility(
            scummvm, newManifest, [installedLegacy], checker);

        Assert.Equal(InstallCompatibilityOutcome.IdentityMigration, check.Outcome);
        Assert.Same(installedLegacy, check.InstalledPackage);
    }
}
