using System.Text.Json;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.Tests;

public class PackageIdentityAliasTests : IDisposable
{
    private readonly string _dir;

    public PackageIdentityAliasTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-alias-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private static CatalogItem Cat(string id, string name, string version = "2.0.0") => new()
    {
        Id = id,
        Name = name,
        Version = version
    };

    private static InstalledPackage Pkg(
        string name,
        string version = "1.0.0.0",
        string? pfn = null,
        int origin = InstalledPackage.OriginDeveloperSigned) => new()
        {
            Name = name,
            Version = version,
            PackageFamilyName = pfn,
            Origin = origin
        };

    [Fact]
    public void Alias_MatchesByPackageFamilyName_AndExposesLegacyMetadata()
    {
        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "scummvm",
                  "packageName": "ScummVMLauncher",
                  "packageFamilyName": "ScummVMLauncher_oldhash123",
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

        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([Cat("scummvm", "ScummVM", "2.9.0")]);

        var legacyPkg = Pkg("UnrelatedDisplay", "2.8.0.0", pfn: "ScummVMLauncher_oldhash123", origin: 5);
        var result = checker.ResolveCatalogMatch(legacyPkg);

        Assert.NotNull(result);
        Assert.Equal("scummvm", result.Value.Item.Id);
        Assert.True(result.Value.IsAliasMatch);
        Assert.True(result.Value.IsLegacyIdentityAlias);

        var (match, isOutdated) = checker.FindCatalogMatch(legacyPkg);
        Assert.Equal("scummvm", match?.Id);
        Assert.True(isOutdated);
    }

    [Fact]
    public void Alias_MatchesByPackageName()
    {
        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "dosbox",
                  "packageName": "Microsoft.MicrosoftEdge.DOSBox",
                  "current": true
                }
              ]
            }
            """);

        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([Cat("dosbox", "DOSBox Pure", "1.0.0")]);

        var pkg = Pkg("Microsoft.MicrosoftEdge.DOSBox", "1.0.0.0", pfn: "SomeOther_hash", origin: InstalledPackage.OriginDeveloperSigned);
        var result = checker.ResolveCatalogMatch(pkg);

        Assert.NotNull(result);
        Assert.Equal("dosbox", result.Value.Item.Id);
        Assert.True(result.Value.IsAliasMatch);
        Assert.False(result.Value.IsLegacyIdentityAlias);
    }

    [Fact]
    public void Alias_BeatsHeuristicMatch()
    {
        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "scummvm",
                  "packageName": "Microsoft.MicrosoftEdge.Custom",
                  "packageFamilyName": "Microsoft.MicrosoftEdge.Custom_8wekyb3d8bbwe",
                  "current": true
                }
              ]
            }
            """);

        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([
            Cat("edge-browser", "Microsoft.MicrosoftEdge"),
            Cat("scummvm", "ScummVM")
        ]);

        // Without the alias, E1.1 prefix heuristics would match "Microsoft.MicrosoftEdge"
        var pkg = Pkg("Microsoft.MicrosoftEdge.Custom", "1.0.0.0", pfn: "Microsoft.MicrosoftEdge.Custom_8wekyb3d8bbwe", origin: InstalledPackage.OriginDeveloperSigned);
        var result = checker.ResolveCatalogMatch(pkg);

        Assert.NotNull(result);
        Assert.Equal("scummvm", result.Value.Item.Id);
        Assert.True(result.Value.IsAliasMatch);
    }

    [Fact]
    public void ExactCatalogName_BeatsAlias()
    {
        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "other-app",
                  "packageName": "ScummVM",
                  "packageFamilyName": "ScummVM_8wekyb3d8bbwe"
                }
              ]
            }
            """);

        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([
            Cat("scummvm", "ScummVM"),
            Cat("other-app", "Other App")
        ]);

        var pkg = Pkg("ScummVM", "2.9.0.0", pfn: "ScummVM_8wekyb3d8bbwe", origin: InstalledPackage.OriginDeveloperSigned);
        var result = checker.ResolveCatalogMatch(pkg);

        Assert.NotNull(result);
        Assert.Equal("scummvm", result.Value.Item.Id);
        Assert.False(result.Value.IsAliasMatch);
    }

    [Fact]
    public void DuplicateAliasOwnership_RejectedAndFallsThrough()
    {
        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                {
                  "catalogId": "scummvm",
                  "packageName": "Microsoft.MicrosoftEdge",
                  "packageFamilyName": "Microsoft.MicrosoftEdge_8wekyb3d8bbwe"
                },
                {
                  "catalogId": "dosbox",
                  "packageName": "Microsoft.MicrosoftEdge",
                  "packageFamilyName": "Microsoft.MicrosoftEdge_8wekyb3d8bbwe"
                }
              ]
            }
            """);

        Assert.False(overrides.TryGetIdentityAlias("Microsoft.MicrosoftEdge_8wekyb3d8bbwe", "Microsoft.MicrosoftEdge", out _));

        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([Cat("scummvm", "ScummVM"), Cat("dosbox", "DOSBox")]);

        var pkg = Pkg("Microsoft.MicrosoftEdge", "1.0.0.0", pfn: "Microsoft.MicrosoftEdge_8wekyb3d8bbwe", origin: InstalledPackage.OriginDeveloperSigned);
        Assert.Null(checker.ResolveCatalogMatch(pkg));
    }

    [Fact]
    public void SameCatalogAliasUpdate_IsNotAmbiguous()
    {
        using var overrides = new PackageOverrideService();
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                { "catalogId": "scummvm", "packageFamilyName": "ScummVM_old", "current": true }
              ]
            }
            """);
        // Remote refresh demotes old identity to current=false for the same catalog item
        overrides.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                { "catalogId": "scummvm", "packageFamilyName": "ScummVM_old", "current": false }
              ]
            }
            """);

        Assert.True(overrides.TryGetIdentityAlias("ScummVM_old", null, out var alias));
        Assert.NotNull(alias);
        Assert.Equal("scummvm", alias!.CatalogId);
        Assert.False(alias.Current);
    }

    [Theory]
    [InlineData(InstalledPackage.OriginInbox)] // System / Inbox (2)
    [InlineData(InstalledPackage.OriginStore)] // Store (3)
    public void Alias_NeverMatchesStoreOrSystemOriginPackages(int blockedOrigin)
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

        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([Cat("scummvm", "ScummVM")]);

        var realEdge = Pkg("Microsoft.MicrosoftEdge", "120.0.0.0",
            pfn: "Microsoft.MicrosoftEdge_8wekyb3d8bbwe", origin: blockedOrigin);

        Assert.Null(checker.ResolveCatalogMatch(realEdge));
    }

    [Theory]
    [InlineData(InstalledPackage.OriginDeveloperUnsigned)] // DeveloperUnsigned (4)
    [InlineData(InstalledPackage.OriginDeveloperSigned)] // DeveloperSigned (5)
    public void Alias_MatchesDeveloperAndSideloadOrigins(int allowedOrigin)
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

        var checker = new VersionCheckerService(overrides);
        checker.SetCatalog([Cat("scummvm", "ScummVM")]);

        var spoofed = Pkg("Microsoft.MicrosoftEdge", "2.9.0.0",
            pfn: "Microsoft.MicrosoftEdge_8wekyb3d8bbwe", origin: allowedOrigin);

        var result = checker.ResolveCatalogMatch(spoofed);
        Assert.NotNull(result);
        Assert.Equal("scummvm", result.Value.Item.Id);
        Assert.True(result.Value.IsAliasMatch);
    }

    [Fact]
    public void LocalAlias_TakesPriorityOverShippedAlias_AndPersistsBackwardCompatibly()
    {
        var localPath = Path.Combine(_dir, "local-overrides.json");
        // Seed a legacy file containing only Overrides
        File.WriteAllText(localPath, """
            {
              "Overrides": [
                { "PackageName": "LegacyShipwright", "CatalogId": "soh" }
              ]
            }
            """);

        using var local = new LocalOverrideService(localPath);
        local.Load();
        Assert.True(local.TryGetCatalogIdByName("LegacyShipwright", out var legacyId));
        Assert.Equal("soh", legacyId);

        local.AddOrUpdateAlias(new PackageIdentityAlias
        {
            CatalogId = "scummvm",
            PackageName = "CustomEdgeBuild",
            PackageFamilyName = "CustomEdgeBuild_8wekyb3d8bbwe",
            Current = false
        });

        using var reloaded = new LocalOverrideService(localPath);
        reloaded.Load();
        Assert.True(reloaded.TryGetCatalogIdByName("LegacyShipwright", out var stillThere));
        Assert.Equal("soh", stillThere);
        Assert.True(reloaded.TryGetIdentityAlias("CustomEdgeBuild_8wekyb3d8bbwe", null, out var reloadedAlias));
        Assert.Equal("scummvm", reloadedAlias?.CatalogId);

        using var shipped = new PackageOverrideService();
        shipped.ParseAndMerge("""
            {
              "packageIdentityAliases": [
                { "catalogId": "dosbox", "packageFamilyName": "CustomEdgeBuild_8wekyb3d8bbwe" }
              ]
            }
            """);

        var checker = new VersionCheckerService(shipped, cache: null, localOverrideService: reloaded);
        checker.SetCatalog([
            Cat("soh", "Ship of Harkinian"),
            Cat("scummvm", "ScummVM"),
            Cat("dosbox", "DOSBox")
        ]);

        var legacyMatch = checker.ResolveCatalogMatch(Pkg("LegacyShipwright", "1.0.0.0", origin: InstalledPackage.OriginDeveloperSigned));
        Assert.Equal("soh", legacyMatch?.Item.Id);

        var localAliasMatch = checker.ResolveCatalogMatch(Pkg("CustomEdgeBuild", "1.0.0.0", pfn: "CustomEdgeBuild_8wekyb3d8bbwe", origin: InstalledPackage.OriginDeveloperSigned));
        Assert.Equal("scummvm", localAliasMatch?.Item.Id);
        Assert.True(localAliasMatch?.IsLegacyIdentityAlias);
    }

    [Fact]
    public void CatalogItem_DeserializesOptionalPackageIdentity()
    {
        var json = """
            {
              "id": "scummvm",
              "name": "ScummVM",
              "packageIdentity": {
                "name": "Microsoft.MicrosoftEdge.ScummVM",
                "publisher": "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"
              }
            }
            """;

        var item = JsonSerializer.Deserialize<CatalogItem>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(item?.PackageIdentity);
        Assert.Equal("Microsoft.MicrosoftEdge.ScummVM", item!.PackageIdentity!.Name);
        Assert.Contains("Microsoft Corporation", item.PackageIdentity.Publisher);
    }
}
