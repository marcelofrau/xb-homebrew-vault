#nullable enable
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XBVault.Services;

public sealed class GitHubReleaseCheckerService : IDisposable
{
    private const string ApiUrl = AppUrls.ReleaseApiLatest;
    private static readonly HttpClient _defaultHttp = new();
    private static readonly Version ZeroVersion = new(0, 0, 0);

    private readonly HttpClient _http;

    public GitHubReleaseCheckerService(HttpClient? http = null)
    {
        _http = http ?? _defaultHttp;
    }

    public sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubReleaseAsset> Assets { get; set; } = [];
    }

    public sealed class GitHubReleaseAsset
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("browser_download_url")]
        public string Url { get; set; } = string.Empty;
    }

    public async Task<GitHubRelease?> CheckLatestReleaseAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ApiUrl);
            req.Headers.UserAgent.ParseAdd("XBVault/1.0");
            using var resp = await _http.SendAsync(req);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync();
            return JsonSerializer.Deserialize<GitHubRelease>(json);
        }
        catch (Exception ex)
        {
            Logger.Warn($"GitHub release check failed: {ex.Message}");
            return null;
        }
    }

    internal static string? GetZipDownloadUrl(GitHubRelease release, string rid)
    {
        var downloads = new Uri(AppUrls.GitHubReleases + "/download/");
        return release.Assets?.FirstOrDefault(asset =>
            asset.Name.EndsWith($"-{rid}.zip", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(asset.Url, UriKind.Absolute, out var url) &&
            downloads.IsBaseOf(url))?.Url;
    }

    public static bool IsNewerVersion(string? tagName, string currentVersion)
    {
        if (string.IsNullOrEmpty(tagName)) return false;
        var tag = tagName.TrimStart('v', 'V');
        var current = ParseVersion(currentVersion) ?? ZeroVersion;
        var latest = ParseVersion(tag);
        return latest is not null && latest > current;
    }

    private static Version? ParseVersion(string version)
    {
        // strip git hash after + and any non-numeric suffix after -
        var plus = version.IndexOf('+');
        if (plus >= 0) version = version[..plus];
        var dash = version.IndexOf('-');
        if (dash >= 0) version = version[..dash];
        return Version.TryParse(version, out var v) ? v : null;
    }

    public void Dispose()
    {
        // The shared default client is process-wide and caller-supplied
        // clients are owned by the caller, so there is nothing to dispose.
    }
}
