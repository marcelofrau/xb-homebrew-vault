using System.Net;

namespace XBVault.Tests;

public class GitHubReleaseCheckerServiceTests
{
    [Theory]
    [InlineData(null, "1.0.0", false)]
    [InlineData("", "1.0.0", false)]
    [InlineData("v1.0.0", "0.9.0", true)]
    [InlineData("1.0.0", "0.9.0", true)]
    [InlineData("v1.0.0", "1.0.0", false)]
    [InlineData("v1.0.0", "1.1.0", false)]
    [InlineData("v1.0.0+abcdef", "0.9.0", true)]
    [InlineData("v1.0.0-beta.1", "0.9.0", true)]
    [InlineData("not-a-version", "1.0.0", false)]
    [InlineData("v0.0.0", "0.0.0", false)]
    public void IsNewerVersion_Compares(string? tag, string current, bool expected)
    {
        Assert.Equal(expected, GitHubReleaseCheckerService.IsNewerVersion(tag, current));
    }

    [Theory]
    [InlineData("1.2.0", "1.2.0", false)]
    [InlineData("1.2.1", "1.2.0", true)]
    [InlineData("1.2.0+build", "1.2.0", false)]
    [InlineData("v1.2.0", "1.2.0", false)]
    public void IsNewerVersion_SameOrOlder_ReturnsFalse(string tag, string current, bool expected)
    {
        Assert.Equal(expected, GitHubReleaseCheckerService.IsNewerVersion(tag, current));
    }

    [Fact]
    public async Task CheckLatestReleaseAsync_ReturnsParsedRelease()
    {
        var handler = StubHttpMessageHandler.Json(
            """{"tag_name":"v1.2.0","html_url":"https://github.com/x/releases/tag/v1.2.0"}""");
        using var http = new HttpClient(handler);
        using var service = new GitHubReleaseCheckerService(http);

        var release = await service.CheckLatestReleaseAsync();

        Assert.NotNull(release);
        Assert.Equal("v1.2.0", release!.TagName);
        Assert.Equal("https://github.com/x/releases/tag/v1.2.0", release.HtmlUrl);
    }

    [Fact]
    public async Task CheckLatestReleaseAsync_ParsesAssets()
    {
        var handler = StubHttpMessageHandler.Json(
            """{"tag_name":"v2.0.4","html_url":"https://github.com/x/releases/tag/v2.0.4","assets":[{"name":"XBVault-v2.0.4-win-x64.zip","browser_download_url":"https://github.com/x/releases/download/v2.0.4/XBVault-v2.0.4-win-x64.zip"},{"name":"android-arm64.apk","browser_download_url":"https://github.com/x/releases/download/v2.0.4/android-arm64.apk"}]}""");
        using var http = new HttpClient(handler);
        using var service = new GitHubReleaseCheckerService(http);

        var release = await service.CheckLatestReleaseAsync();

        Assert.NotNull(release);
        Assert.Equal(2, release!.Assets.Count);
        Assert.Equal("XBVault-v2.0.4-win-x64.zip", release.Assets[0].Name);
        Assert.Equal("https://github.com/x/releases/download/v2.0.4/XBVault-v2.0.4-win-x64.zip", release.Assets[0].Url);
    }

    [Fact]
    public void GetZipDownloadUrl_SelectsTheOfficialAssetForThisRuntime()
    {
        var url = AppUrls.GitHubReleases + "/download/v2.0.8/XBVault-v2.0.8-win-x64.zip";
        var release = new GitHubReleaseCheckerService.GitHubRelease
        {
            Assets =
            [
                new() { Name = "XBVault-v2.0.8-win-x64.zip", Url = "https://example.com/update.zip" },
                new() { Name = "XBVault-v2.0.8-win-x64.zip", Url = url },
                new() { Name = "android-arm64.apk", Url = AppUrls.GitHubReleases + "/download/v2.0.8/android-arm64.apk" }
            ]
        };

        Assert.Equal(url, GitHubReleaseCheckerService.GetZipDownloadUrl(release, "win-x64"));
        Assert.Null(GitHubReleaseCheckerService.GetZipDownloadUrl(release, "linux-x64"));
    }

    [Fact]
    public async Task CheckLatestReleaseAsync_OnHttpError_ReturnsNull()
    {
        var handler = StubHttpMessageHandler.Json("", HttpStatusCode.NotFound);
        using var http = new HttpClient(handler);
        using var service = new GitHubReleaseCheckerService(http);

        var release = await service.CheckLatestReleaseAsync();

        Assert.Null(release);
    }

    [Fact]
    public async Task CheckLatestReleaseAsync_SetsUserAgent()
    {
        var handler = StubHttpMessageHandler.Json("""{"tag_name":"v1.0.0"}""");
        using var http = new HttpClient(handler);
        using var service = new GitHubReleaseCheckerService(http);

        await service.CheckLatestReleaseAsync();

        Assert.NotEmpty(handler.Requests);
        Assert.Contains("XBVault", handler.Requests[0].Headers.UserAgent.ToString());
    }
}
