using System.Net;
using System.Net.Http;
using System.Text;
using XBVault.Services;

namespace XBVault.Tests;

public class UrlResolverServiceTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<string> RequestedUrls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUrls.Add(request.RequestUri?.ToString() ?? "");
            return Task.FromResult(responder(request));
        }
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage HtmlResponse(string html, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(html, Encoding.UTF8, "text/html") };
    [Theory]
    [InlineData("https://example.com/game.appx", true)]
    [InlineData("https://example.com/game.appxbundle", true)]
    [InlineData("https://example.com/game.msix", true)]
    [InlineData("https://example.com/game.msixbundle", true)]
    [InlineData("https://example.com/game.zip", true)]
    [InlineData("https://example.com/game.xvc", true)]
    [InlineData("https://example.com/game.eappx", true)]
    [InlineData("https://example.com/game.html", false)]
    [InlineData("https://example.com/game.txt", false)]
    [InlineData("https://gofile.io/d/AbCdEf", false)]
    [InlineData("https://drive.google.com/file/d/1abc/view", false)]
    public void IsDirectLink_KnownExtensions_ReturnsCorrectly(string url, bool expected)
    {
        Assert.Equal(expected, UrlResolverService.IsDirectLink(url));
    }

    [Fact]
    public async Task ResolveAsync_DirectLink_ReturnsUnchanged()
    {
        var url = "https://example.com/game.appx";
        var (resolved, fileName) = await UrlResolverService.ResolveAsync(url);
        Assert.Equal(url, resolved);
        Assert.Null(fileName);
    }

    [Theory]
    [InlineData("https://gofile.io/d/AbCdEf")]
    [InlineData("https://gofile.io/download/AbCdEf")]
    [InlineData("https://www.gofile.io/d/XyZ123")]
    [InlineData("https://drive.google.com/file/d/1abcDeFgHiJ/view?usp=sharing")]
    [InlineData("https://drive.google.com/open?id=1abcDeFgHiJ")]
    [InlineData("https://1drv.ms/u/s!abc123")]
    [InlineData("https://onedrive.live.com/redir?resid=123")]
    [InlineData("https://example.sharepoint.com/:w:/s/drive/Efg123")]
    public async Task ResolveAsync_KnownHosts_DoesNotThrow(string url)
    {
        // These will fail at the HTTP level (no network in tests) but should not throw
        // pattern-matching or parsing errors
        try
        {
            await UrlResolverService.ResolveAsync(url);
        }
        catch (HttpRequestException)
        {
            // Expected — no network access in tests
        }
        catch (InvalidOperationException)
        {
            // Expected — API calls will fail but pattern matching should succeed
        }
    }

    [Fact]
    public async Task ResolveAsync_UnknownHost_FallsBackToOriginal()
    {
        // An unknown host should fall through to generic resolver and return the original URL
        try
        {
            var url = "https://unknown-host.example.com/file";
            var (resolved, _) = await UrlResolverService.ResolveAsync(url);
            Assert.Equal(url, resolved);
        }
        catch (HttpRequestException)
        {
            // Expected — no network access in tests
        }
    }

    [Theory]
    [InlineData("https://github.com/marcelofrau/gopher64/releases/tag/uwp-v1.2.6.924", "marcelofrau", "gopher64", "uwp-v1.2.6.924", false)]
    [InlineData("https://github.com/marcelofrau/gopher64/releases/tag/uwp-v1.2.6.924/", "marcelofrau", "gopher64", "uwp-v1.2.6.924", false)]
    [InlineData("https://www.github.com/owner/repo/releases/latest", "owner", "repo", null, true)]
    [InlineData("https://github.com/owner/repo/releases", "owner", "repo", null, true)]
    [InlineData("https://github.com/owner/repo", "owner", "repo", null, true)]
    [InlineData("https://github.com/owner/repo.git", "owner", "repo", null, true)]
    public void TryParseGitHubReleaseUrl_ParsesValidUrls(string url, string owner, string repo, string? tag, bool isLatest)
    {
        Assert.True(UrlResolverService.TryParseGitHubReleaseUrl(new Uri(url), out var target));
        Assert.Equal(owner, target.Owner);
        Assert.Equal(repo, target.Repo);
        Assert.Equal(tag, target.Tag);
        Assert.Equal(isLatest, target.IsLatest);
    }

    [Theory]
    [InlineData("https://github.com/owner/repo/issues/7")]
    [InlineData("https://github.com/owner/repo/blob/main/README.md")]
    [InlineData("https://github.com/owner/repo/releases/download/v1.0/app.zip")]
    [InlineData("https://gitlab.com/owner/repo/releases/tag/v1.0")]
    public void TryParseGitHubReleaseUrl_RejectsNonReleaseUrls(string url)
    {
        Assert.False(UrlResolverService.TryParseGitHubReleaseUrl(new Uri(url), out _));
    }

    [Fact]
    public async Task ResolveAsync_GitHubTagRelease_ResolvesUwpZipOverOtherPlatforms()
    {
        var handler = new StubHttpHandler(req =>
        {
            Assert.Contains("api.github.com/repos/marcelofrau/gopher64/releases/tags/uwp-v1.2.6.924", req.RequestUri!.ToString());
            return JsonResponse("""
                {
                  "assets": [
                    { "name": "gopher64-linux-x86_64.tar.gz", "browser_download_url": "https://github.com/marcelofrau/gopher64/releases/download/uwp-v1.2.6.924/gopher64-linux-x86_64.tar.gz" },
                    { "name": "gopher64-win64.zip", "browser_download_url": "https://github.com/marcelofrau/gopher64/releases/download/uwp-v1.2.6.924/gopher64-win64.zip" },
                    { "name": "gopher64-uwp-1.2.6.924-x64.zip", "browser_download_url": "https://github.com/marcelofrau/gopher64/releases/download/uwp-v1.2.6.924/gopher64-uwp-1.2.6.924-x64.zip" }
                  ]
                }
                """);
        });
        using var client = new HttpClient(handler);

        var (resolvedUrl, fileName) = await UrlResolverService.ResolveAsync(
            "https://github.com/marcelofrau/gopher64/releases/tag/uwp-v1.2.6.924",
            client);

        Assert.Equal("https://github.com/marcelofrau/gopher64/releases/download/uwp-v1.2.6.924/gopher64-uwp-1.2.6.924-x64.zip", resolvedUrl);
        Assert.Equal("gopher64-uwp-1.2.6.924-x64.zip", fileName);
    }

    [Fact]
    public async Task ResolveAsync_GitHubTagRelease_PrefersMsixOverDesktopZip_AndSkipsVCLibsDependency()
    {
        var handler = new StubHttpHandler(_ => JsonResponse("""
            {
              "assets": [
                { "name": "Microsoft.VCLibs.x64.14.00.appx", "browser_download_url": "https://example.com/vclibs.appx" },
                { "name": "app-windows-x64.zip", "browser_download_url": "https://example.com/win.zip" },
                { "name": "Microsoft.MicrosoftEdge.ScummVM_2.9.0.0_x64.msix", "browser_download_url": "https://example.com/scummvm.msix" }
              ]
            }
            """));
        using var client = new HttpClient(handler);

        var (resolvedUrl, fileName) = await UrlResolverService.ResolveAsync(
            "https://github.com/owner/scummvm/releases/tag/v2.9.0",
            client);

        Assert.Equal("https://example.com/scummvm.msix", resolvedUrl);
        Assert.Equal("Microsoft.MicrosoftEdge.ScummVM_2.9.0.0_x64.msix", fileName);
    }

    [Fact]
    public async Task ResolveAsync_GitHubLatest_FallsBackToPrereleaseListWhenLatestReturns404()
    {
        var handler = new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.EndsWith("/releases/latest", StringComparison.Ordinal))
                return JsonResponse("{}", HttpStatusCode.NotFound);

            return JsonResponse("""
                [
                  {
                    "assets": [
                      { "name": "emulator-xbox-x64.msixbundle", "browser_download_url": "https://example.com/emulator.msixbundle" }
                    ]
                  }
                ]
                """);
        });
        using var client = new HttpClient(handler);

        var (resolvedUrl, fileName) = await UrlResolverService.ResolveAsync(
            "https://github.com/owner/emulator/releases/latest",
            client);

        Assert.Equal("https://example.com/emulator.msixbundle", resolvedUrl);
        Assert.Equal("emulator-xbox-x64.msixbundle", fileName);
    }

    [Fact]
    public async Task ResolveAsync_GitHubRateLimited_FallsBackToExpandedAssetsHtml()
    {
        var handler = new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("api.github.com", StringComparison.Ordinal))
                return JsonResponse("{\"message\":\"API rate limit exceeded\"}", HttpStatusCode.Forbidden);

            return HtmlResponse("""
                <ul>
                  <li><a href="/marcelofrau/gopher64/releases/download/uwp-v1.2.6.924/gopher64-uwp_1.2.6.924_x64.zip">zip</a></li>
                  <li><a href="/marcelofrau/gopher64/releases/download/uwp-v1.2.6.924/checksums.txt">txt</a></li>
                </ul>
                """);
        });
        using var client = new HttpClient(handler);

        var (resolvedUrl, fileName) = await UrlResolverService.ResolveAsync(
            "https://github.com/marcelofrau/gopher64/releases/tag/uwp-v1.2.6.924",
            client);

        Assert.Equal("https://github.com/marcelofrau/gopher64/releases/download/uwp-v1.2.6.924/gopher64-uwp_1.2.6.924_x64.zip", resolvedUrl);
        Assert.Equal("gopher64-uwp_1.2.6.924_x64.zip", fileName);
    }

    [Fact]
    public async Task ResolveAsync_GitHubReleaseWithNoXboxAssets_ThrowsClearError()
    {
        var handler = new StubHttpHandler(_ => JsonResponse("""
            {
              "assets": [
                { "name": "app-linux-x64.tar.gz", "browser_download_url": "https://example.com/linux.tar.gz" },
                { "name": "app-macos-arm64.zip", "browser_download_url": "https://example.com/mac.zip" }
              ]
            }
            """));
        using var client = new HttpClient(handler);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UrlResolverService.ResolveAsync("https://github.com/owner/app/releases/tag/v1.0", client));

        Assert.Contains("No Xbox/UWP package", ex.Message);
    }
}
