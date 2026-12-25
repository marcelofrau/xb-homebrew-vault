using System.Net;
using System.Text;
using System.Text.Json;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.Tests;

public class CatalogApiServiceTests : IDisposable
{
    private readonly string _dir;

    public CatalogApiServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-catalog-api-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private sealed class NullLogger : IAppLogger
    {
        public void Trace(string message) { }
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warn(string message) { }
        public void LogError(string message) { }
        public void LogError(Exception ex, string? context = null) { }
        public void Fatal(string message) { }
        public void Fatal(Exception ex, string? context = null) { }
    }

    private string CachePath => Path.Combine(_dir, "catalog-api.json");

    private static string SampleApiJson(int schemaVersion = 1, string version = "2.9.0") => $$"""
        {
          "schemaVersion": {{schemaVersion}},
          "generatedAt": "2026-12-25T10:00:00Z",
          "items": [
            {
              "id": "scummvm",
              "appId": "ScummVM",
              "title": "ScummVM",
              "description": "Classic adventure games",
              "version": "{{version}}",
              "releaseDate": "2026-12-01",
              "firstReleaseDate": "2024-01-01",
              "category": "Emulators",
              "contributors": {
                "developers": [{ "name": "ScummVM Team", "github": "https://github.com/scummvm" }],
                "porters": [{ "name": "XboxPorter" }],
                "maintainers": [{ "name": "VaultMaintainer" }]
              },
              "downloads": [
                { "label": "Main", "url": "https://example.com/scummvm.msix" },
                { "label": "Dependency", "url": "https://example.com/Microsoft.VCLibs.x64.appx" }
              ]
            }
          ]
        }
        """;

    [Theory]
    [InlineData("Main", "https://example.com/app.msix", DownloadType.MainPackage)]
    [InlineData("Bundle", "https://example.com/app.msixbundle", DownloadType.MainPackage)]
    [InlineData("Archive", "https://example.com/app.zip", DownloadType.MainPackage)]
    [InlineData("Dependency pack", "https://example.com/foo.zip", DownloadType.Dependency)]
    [InlineData("Runtime", "https://example.com/Microsoft.VCLibs.x64.appx", DownloadType.Dependency)]
    [InlineData("Mod Link", "https://example.com/mods/hd", DownloadType.ModLink)]
    [InlineData("Textures", "https://www.moddb.com/mods/hd-pack", DownloadType.ModLink)]
    [InlineData("Repo", "https://github.com/org/repo", DownloadType.BrowseLink)]
    [InlineData("Web", "https://example.com/download-page", DownloadType.BrowseLink)]
    public void ClassifyDownload_DetectsExpectedDownloadType(string label, string url, DownloadType expected)
    {
        var asset = new DownloadAsset { Label = label, Url = url };
        Assert.Equal(expected, CatalogApiService.ClassifyDownload(asset));
    }

    [Fact]
    public void ClassifyDownloads_AllDependencies_DoesNotThrowAndPromotesFirstToMain()
    {
        // Regression test: previously called .First(d => d.DownloadType != Dependency),
        // throwing InvalidOperationException when every asset was classified as Dependency.
        var item = new CatalogItem
        {
            Id = "vclibs-only",
            Name = "Runtime Pack",
            Downloads =
            [
                new DownloadAsset { Label = "Dep 1", Url = "https://example.com/Microsoft.VCLibs.x64.appx" },
                new DownloadAsset { Label = "Dep 2", Url = "https://example.com/Microsoft.UI.Xaml.appx" }
            ]
        };

        CatalogApiService.ClassifyDownloads(item);

        Assert.Equal(DownloadType.MainPackage, item.Downloads[0].DownloadType);
        Assert.Equal(DownloadType.Dependency, item.Downloads[1].DownloadType);
    }

    [Fact]
    public void ClassifyDownloads_OnlyBrowseLinks_PromotesFirstNonDepToMain()
    {
        var item = new CatalogItem
        {
            Id = "browse-only",
            Name = "Browse App",
            Downloads =
            [
                new DownloadAsset { Label = "Dep", Url = "https://example.com/Microsoft.VCLibs.appx" },
                new DownloadAsset { Label = "Website", Url = "https://example.com/releases" }
            ]
        };

        CatalogApiService.ClassifyDownloads(item);

        Assert.Equal(DownloadType.Dependency, item.Downloads[0].DownloadType);
        Assert.Equal(DownloadType.MainPackage, item.Downloads[1].DownloadType);
    }

    [Fact]
    public async Task FetchCatalogAsync_FetchesFromApi_SavesCache_AndReusesFreshCache()
    {
        var httpCalls = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            Interlocked.Increment(ref httpCalls);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(SampleApiJson(), Encoding.UTF8, "application/json")
            };
        });

        var svc = new CatalogApiService(new HttpClient(handler), new NullLogger(), CachePath);

        var first = await svc.FetchCatalogAsync();
        Assert.Single(first);
        Assert.Equal("scummvm", first[0].Id);
        Assert.Equal("ScummVM Team", first[0].Developer);
        Assert.Equal("XboxPorter", first[0].UwpPortBy);
        Assert.Equal("VaultMaintainer", first[0].MaintainedBy);
        Assert.Equal(DownloadType.MainPackage, first[0].Downloads[0].DownloadType);
        Assert.Equal(DownloadType.Dependency, first[0].Downloads[1].DownloadType);
        Assert.Equal(1, httpCalls);
        Assert.True(File.Exists(CachePath));

        // Second call hits fresh cache without touching HTTP
        var second = await svc.FetchCatalogAsync();
        Assert.Single(second);
        Assert.Equal("ScummVM Team", second[0].Developer);
        Assert.Equal("XboxPorter", second[0].UwpPortBy);
        Assert.Equal("VaultMaintainer", second[0].MaintainedBy);
        Assert.Equal(1, httpCalls);
    }

    [Fact]
    public async Task FetchCatalogAsync_ExpiredCache_RefetchesOrFallsBackToStaleOnApiError()
    {
        var staleCache = new CatalogCache
        {
            FetchedAt = DateTime.UtcNow.AddHours(-12),
            Source = "json_api",
            Data = JsonSerializer.Deserialize<CatalogApiResponse>(SampleApiJson(version: "2.8.0"))
        };
        File.WriteAllText(CachePath, JsonSerializer.Serialize(staleCache));

        var status = HttpStatusCode.ServiceUnavailable;
        var httpCalls = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            Interlocked.Increment(ref httpCalls);
            if (status == HttpStatusCode.OK)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(SampleApiJson(version: "2.9.0"), Encoding.UTF8, "application/json")
                };
            return new HttpResponseMessage(status);
        });

        var svc = new CatalogApiService(new HttpClient(handler), new NullLogger(), CachePath);

        // API fails -> falls back to stale cache
        var fallback = await svc.FetchCatalogAsync();
        Assert.Single(fallback);
        Assert.Equal("2.8.0", fallback[0].Version);
        Assert.Equal(1, httpCalls);

        // API recovers -> forceRefresh or expired fetch updates to 2.9.0
        status = HttpStatusCode.OK;
        var fresh = await svc.FetchCatalogAsync(forceRefresh: true);
        Assert.Single(fresh);
        Assert.Equal("2.9.0", fresh[0].Version);
        Assert.Equal(2, httpCalls);
    }

    [Fact]
    public async Task FetchCatalogAsync_ApiInvalidJsonAndNoCache_ReturnsEmpty()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{not valid json", Encoding.UTF8, "application/json")
        });

        var svc = new CatalogApiService(new HttpClient(handler), new NullLogger(), CachePath);
        var items = await svc.FetchCatalogAsync();

        Assert.Empty(items);
    }
}
