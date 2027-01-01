#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace XBVault.Services;

/// <summary>
/// Resolves hosting-service URLs (GitHub Releases, GoFile, Google Drive, OneDrive) to direct download links.
/// </summary>
public static partial class UrlResolverService
{
    internal readonly record struct GitHubReleaseTarget(string Owner, string Repo, string? Tag, bool IsLatest);
    internal readonly record struct GitHubReleaseAsset(string Name, string DownloadUrl);
    private static readonly HttpClient SharedClient = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        MaxAutomaticRedirections = 10
    })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private static readonly string[] DirectExtensions =
        [".appx", ".appxbundle", ".msix", ".msixbundle", ".zip", ".xvc", ".eappx", ".eappxbundle", ".emsix", ".emsixbundle"];

    /// <summary>
    /// Returns true if the URL already points to a downloadable package file (has a known extension).
    /// </summary>
    public static bool IsDirectLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        var ext = Path.GetExtension(uri.AbsolutePath);
        return Array.Exists(DirectExtensions, e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Attempts to resolve a hosting-service URL to a direct download link.
    /// Returns (resolvedUrl, suggestedFileName).
    /// If the URL is already a direct link, returns it unchanged.
    /// </summary>
    public static Task<(string Url, string? FileName)> ResolveAsync(string url, CancellationToken ct = default)
        => ResolveAsync(url, SharedClient, ct);

    internal static async Task<(string Url, string? FileName)> ResolveAsync(string url, HttpClient client, CancellationToken ct = default)
    {
        url = url.Trim();

        if (IsDirectLink(url))
        {
            Logger.Debug($"UrlResolverService: URL is already direct — {url}");
            return (url, null);
        }

        var uri = new Uri(url);
        var host = uri.Host.ToLowerInvariant();

        if (TryParseGitHubReleaseUrl(uri, out var ghTarget))
            return await ResolveGitHubReleaseAsync(ghTarget, client, ct);

        try
        {
            if (host.Contains("gofile.io"))
                return await ResolveGoFileAsync(uri, client, ct);

            if (host.Contains("drive.google.com"))
                return ResolveGoogleDrive(uri);

            if (host.Contains("1drv.ms") || host.Contains("onedrive.live.com") || host.Contains("sharepoint.com"))
                return await ResolveOneDriveAsync(url, client, ct);

            return await ResolveGenericAsync(url, client, ct);
        }
        catch (Exception ex)
        {
            Logger.Warn($"UrlResolverService: resolution failed for {host} — {ex.Message}, falling back to original URL");
            return (url, null);
        }
    }

    internal static bool TryParseGitHubReleaseUrl(Uri uri, out GitHubReleaseTarget target)
    {
        target = default;
        var host = uri.Host;
        if (!host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
            !host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var segments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString)
            .ToArray();

        if (segments.Length < 2)
            return false;

        var owner = segments[0];
        var repo = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase)
            ? segments[1][..^4]
            : segments[1];

        if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo))
            return false;

        // https://github.com/{owner}/{repo}
        if (segments.Length == 2)
        {
            target = new GitHubReleaseTarget(owner, repo, Tag: null, IsLatest: true);
            return true;
        }

        if (!segments[2].Equals("releases", StringComparison.OrdinalIgnoreCase))
            return false;

        // https://github.com/{owner}/{repo}/releases
        if (segments.Length == 3)
        {
            target = new GitHubReleaseTarget(owner, repo, Tag: null, IsLatest: true);
            return true;
        }

        // https://github.com/{owner}/{repo}/releases/latest
        if (segments.Length == 4 && segments[3].Equals("latest", StringComparison.OrdinalIgnoreCase))
        {
            target = new GitHubReleaseTarget(owner, repo, Tag: null, IsLatest: true);
            return true;
        }

        // https://github.com/{owner}/{repo}/releases/tag/{tag...}
        if (segments.Length >= 5 && segments[3].Equals("tag", StringComparison.OrdinalIgnoreCase))
        {
            var tag = string.Join("/", segments[4..]);
            if (string.IsNullOrWhiteSpace(tag))
                return false;

            target = new GitHubReleaseTarget(owner, repo, Tag: tag, IsLatest: false);
            return true;
        }

        return false;
    }

    private static async Task<(string Url, string? FileName)> ResolveGitHubReleaseAsync(
        GitHubReleaseTarget target,
        HttpClient client,
        CancellationToken ct)
    {
        var label = target.Tag is not null ? $"{target.Owner}/{target.Repo}@{target.Tag}" : $"{target.Owner}/{target.Repo}@latest";
        Logger.Info($"UrlResolverService: resolving GitHub release — {label}");

        var assets = await FetchGitHubReleaseAssetsAsync(target, client, ct);
        if (assets.Count == 0)
            throw new InvalidOperationException($"GitHub release '{label}' has no downloadable assets.");

        var selected = SelectBestGitHubAsset(assets);
        if (selected is null)
        {
            var names = string.Join(", ", assets.Select(a => a.Name).Take(5));
            throw new InvalidOperationException(
                $"No Xbox/UWP package (.msix, .appx, .msixbundle, .appxbundle, or .zip) found in GitHub release '{label}' (found: {names}).");
        }

        Logger.Info($"UrlResolverService: GitHub release resolved — {selected.Value.Name} → {selected.Value.DownloadUrl}");
        return (selected.Value.DownloadUrl, selected.Value.Name);
    }

    private static async Task<List<GitHubReleaseAsset>> FetchGitHubReleaseAssetsAsync(
        GitHubReleaseTarget target,
        HttpClient client,
        CancellationToken ct)
    {
        if (target.Tag is not null)
        {
            var apiUrl = AppUrls.GitHubReleaseByTag(target.Owner, target.Repo, target.Tag);
            using var resp = await SendGitHubApiRequestAsync(apiUrl, client, ct);
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync(ct);
                return ParseGitHubReleaseJson(json);
            }

            if (resp.StatusCode == HttpStatusCode.NotFound)
                throw new InvalidOperationException($"GitHub release '{target.Owner}/{target.Repo}@{target.Tag}' was not found.");

            // Fallback to expanded_assets HTML when GitHub API rate-limits unauthenticated requests (403/429)
            Logger.Warn($"UrlResolverService: GitHub API returned {(int)resp.StatusCode}, trying expanded_assets HTML fallback");
            return await FetchGitHubExpandedAssetsHtmlAsync(target.Owner, target.Repo, target.Tag, client, ct);
        }

        var latestUrl = AppUrls.GitHubReleaseLatest(target.Owner, target.Repo);
        using var latestResp = await SendGitHubApiRequestAsync(latestUrl, client, ct);
        if (latestResp.IsSuccessStatusCode)
        {
            var json = await latestResp.Content.ReadAsStringAsync(ct);
            return ParseGitHubReleaseJson(json);
        }

        if (latestResp.StatusCode == HttpStatusCode.NotFound)
        {
            // Repos with only prereleases return 404 on /releases/latest — fall back to most recent release
            var listUrl = AppUrls.GitHubReleasesList(target.Owner, target.Repo);
            using var listResp = await SendGitHubApiRequestAsync(listUrl, client, ct);
            if (listResp.IsSuccessStatusCode)
            {
                var json = await listResp.Content.ReadAsStringAsync(ct);
                return ParseGitHubReleasesArrayJson(json);
            }

            throw new InvalidOperationException($"No releases found for GitHub repository '{target.Owner}/{target.Repo}'.");
        }

        // Rate-limited on /releases/latest — resolve tag via redirect on github.com then scrape expanded_assets
        Logger.Warn($"UrlResolverService: GitHub API returned {(int)latestResp.StatusCode}, trying HTML redirect fallback");
        var webLatest = $"https://github.com/{Uri.EscapeDataString(target.Owner)}/{Uri.EscapeDataString(target.Repo)}/releases/latest";
        using var redirectReq = new HttpRequestMessage(HttpMethod.Get, webLatest);
        redirectReq.Headers.TryAddWithoutValidation("User-Agent", BuildUserAgent());
        using var redirectResp = await client.SendAsync(redirectReq, HttpCompletionOption.ResponseHeadersRead, ct);
        var location = redirectResp.Headers.Location?.ToString()
            ?? redirectResp.RequestMessage?.RequestUri?.ToString();

        if (!string.IsNullOrEmpty(location) &&
            Uri.TryCreate(location, UriKind.Absolute, out var resolvedUri) &&
            TryParseGitHubReleaseUrl(resolvedUri, out var resolvedTarget) &&
            resolvedTarget.Tag is not null)
        {
            return await FetchGitHubExpandedAssetsHtmlAsync(resolvedTarget.Owner, resolvedTarget.Repo, resolvedTarget.Tag, client, ct);
        }

        throw new InvalidOperationException($"GitHub API returned HTTP {(int)latestResp.StatusCode} for '{target.Owner}/{target.Repo}'.");
    }

    private static Task<HttpResponseMessage> SendGitHubApiRequestAsync(string apiUrl, HttpClient client, CancellationToken ct)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        req.Headers.TryAddWithoutValidation("User-Agent", BuildUserAgent());
        req.Headers.Add("Accept", "application/vnd.github+json");
        return client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static string BuildUserAgent()
    {
        var raw = BuildInfo.DisplayVersion.TrimStart('v', 'V');
        var clean = new string(raw.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());
        return string.IsNullOrEmpty(clean) ? "XBVault/3.0" : $"XBVault/{clean}";
    }

    private static async Task<List<GitHubReleaseAsset>> FetchGitHubExpandedAssetsHtmlAsync(
        string owner,
        string repo,
        string tag,
        HttpClient client,
        CancellationToken ct)
    {
        var url = AppUrls.GitHubExpandedAssets(owner, repo, tag);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", BuildUserAgent());
        using var resp = await client.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub release assets page returned HTTP {(int)resp.StatusCode}.");

        var html = await resp.Content.ReadAsStringAsync(ct);
        return ParseGitHubExpandedAssetsHtml(html);
    }

    internal static List<GitHubReleaseAsset> ParseGitHubReleaseJson(string json)
    {
        var assets = new List<GitHubReleaseAsset>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("assets", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return assets;

        foreach (var el in arr.EnumerateArray())
        {
            var name = el.TryGetProperty("name", out var n) ? n.GetString() : null;
            var dl = el.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(dl))
                assets.Add(new GitHubReleaseAsset(name, dl));
        }
        return assets;
    }

    internal static List<GitHubReleaseAsset> ParseGitHubReleasesArrayJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            return [];

        return ParseGitHubReleaseJson(doc.RootElement[0].GetRawText());
    }

    internal static List<GitHubReleaseAsset> ParseGitHubExpandedAssetsHtml(string html)
    {
        var assets = new List<GitHubReleaseAsset>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in GitHubReleaseDownloadHrefRegex().Matches(html))
        {
            var href = match.Groups[1].Value;
            var fullUrl = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? href
                : $"https://github.com{href}";

            if (!seen.Add(fullUrl))
                continue;

            var lastSlash = fullUrl.LastIndexOf('/');
            if (lastSlash < 0 || lastSlash >= fullUrl.Length - 1)
                continue;

            var name = Uri.UnescapeDataString(fullUrl[(lastSlash + 1)..]);
            if (!string.IsNullOrWhiteSpace(name))
                assets.Add(new GitHubReleaseAsset(name, fullUrl));
        }

        return assets;
    }

    internal static GitHubReleaseAsset? SelectBestGitHubAsset(IReadOnlyList<GitHubReleaseAsset> assets)
    {
        var candidates = assets
            .Where(a => HasSupportedAssetExtension(a.Name))
            .ToList();

        if (candidates.Count == 0)
            return null;

        var hasStandaloneDepAsset = candidates.Any(a => IsDependencyAssetName(a.Name));

        GitHubReleaseAsset? best = null;
        var bestScore = int.MinValue;

        foreach (var asset in candidates)
        {
            var score = ScoreGitHubAsset(asset.Name, hasStandaloneDepAsset);
            if (score > bestScore)
            {
                bestScore = score;
                best = asset;
            }
        }

        return bestScore >= 0 ? best : null;
    }

    private static bool HasSupportedAssetExtension(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return Array.Exists(DirectExtensions, e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsDependencyAssetName(string fileName) =>
        DependencyAssetRegex().IsMatch(fileName);

    private static int ScoreGitHubAsset(string fileName, bool hasStandaloneDepAsset)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var isXboxOrUwp = XboxOrUwpAssetRegex().IsMatch(fileName);

        var score = ext switch
        {
            ".msixbundle" or ".appxbundle" or ".emsixbundle" or ".eappxbundle" => 100,
            ".msix" or ".appx" or ".emsix" or ".eappx" or ".xvc" => 95,
            ".zip" => 60,
            _ => -1000
        };

        if (isXboxOrUwp)
            score += 40;

        // If a release ships both an Xbox/UWP zip bundle and separate dependency appx files,
        // the zip typically bundles the main package + Dependencies/ folder together.
        if (ext == ".zip" && isXboxOrUwp && hasStandaloneDepAsset)
            score += 60;

        if (X64ArchRegex().IsMatch(fileName))
            score += 15;
        else if (fileName.Contains("neutral", StringComparison.OrdinalIgnoreCase))
            score += 10;

        if (IsDependencyAssetName(fileName))
            score -= 150;

        if (NonXboxOsRegex().IsMatch(fileName))
            score -= 200;

        if (NonPackageZipContentRegex().IsMatch(fileName))
            score -= 100;

        if (NonX64ArchRegex().IsMatch(fileName) && !X64ArchRegex().IsMatch(fileName))
            score -= 40;

        return score;
    }

    /// <summary>
    /// GoFile: extract content ID, use API to get download URL.
    /// https://gofile.io/d/{contentId} or https://gofile.io/download/{contentId}
    /// </summary>
    private static async Task<(string Url, string? FileName)> ResolveGoFileAsync(Uri uri, HttpClient client, CancellationToken ct)
    {
        Logger.Info($"UrlResolverService: resolving GoFile URL — {uri}");

        // Extract content ID from path
        var path = uri.AbsolutePath.Trim('/');
        string? contentId = null;
        if (path.StartsWith("d/", StringComparison.OrdinalIgnoreCase))
            contentId = path["d/".Length..];
        else if (path.StartsWith("download/", StringComparison.OrdinalIgnoreCase))
            contentId = path["download/".Length..];

        if (string.IsNullOrEmpty(contentId))
            throw new InvalidOperationException("Could not extract GoFile content ID from URL");

        Logger.Debug($"UrlResolverService: GoFile contentId={contentId}");

        // Step 1: Get available server
        var serverResponse = await client.GetStringAsync(AppUrls.GoFileServers, ct);
        using var serverDoc = JsonDocument.Parse(serverResponse);
        var servers = serverDoc.RootElement.GetProperty("data").GetProperty("servers");
        if (servers.GetArrayLength() == 0)
            throw new InvalidOperationException("No GoFile servers available");
        var server = servers[0].GetProperty("name").GetString() ??
            throw new InvalidOperationException("GoFile server has no name");

        // Step 2: Get content info
        var contentUrl = AppUrls.GoFileContents(server, contentId);
        Logger.Debug($"UrlResolverService: GoFile content API — {contentUrl}");
        var contentResponse = await client.GetStringAsync(contentUrl, ct);
        using var contentDoc = JsonDocument.Parse(contentResponse);
        var data = contentDoc.RootElement.GetProperty("data");

        // Step 3: Extract download link — files are nested under data.children
        if (data.TryGetProperty("children", out var children) && children.EnumerateObject().MoveNext())
        {
            var firstChild = children.EnumerateObject().First().Value;
            var fileName = firstChild.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
            var downloadLink = firstChild.TryGetProperty("link", out var linkProp) ? linkProp.GetString() : null;

            if (!string.IsNullOrEmpty(downloadLink))
            {
                Logger.Info($"UrlResolverService: GoFile resolved — {fileName} → {downloadLink}");
                return (downloadLink, fileName);
            }
        }

        throw new InvalidOperationException("Could not extract download link from GoFile response");
    }

    /// <summary>
    /// Google Drive: extract file ID, construct direct download URL.
    /// https://drive.google.com/file/d/{fileId}/... or https://drive.google.com/open?id={fileId}
    /// </summary>
    private static (string Url, string? FileName) ResolveGoogleDrive(Uri uri)
    {
        Logger.Info($"UrlResolverService: resolving Google Drive URL — {uri}");

        string? fileId = null;

        // Pattern: /file/d/{fileId}/...
        var match = GDriveFileIdRegex().Match(uri.AbsolutePath);
        if (match.Success)
            fileId = match.Groups[1].Value;

        // Pattern: ?id={fileId}
        if (fileId is null)
        {
            foreach (var param in uri.Query.TrimStart('?').Split('&'))
            {
                var kv = param.Split('=', 2);
                if (kv.Length == 2 && kv[0] == "id")
                {
                    fileId = Uri.UnescapeDataString(kv[1]);
                    break;
                }
            }
        }

        if (string.IsNullOrEmpty(fileId))
            throw new InvalidOperationException("Could not extract Google Drive file ID from URL");

        var directUrl = AppUrls.DriveDownload(fileId);
        Logger.Info($"UrlResolverService: Google Drive resolved — fileId={fileId}");
        return (directUrl, null);
    }

    /// <summary>
    /// OneDrive: follow redirects to get direct download link.
    /// 1drv.ms/*, onedrive.live.com/*, *.sharepoint.com/*
    /// </summary>
    private static async Task<(string Url, string? FileName)> ResolveOneDriveAsync(string url, HttpClient client, CancellationToken ct)
    {
        Logger.Info($"UrlResolverService: resolving OneDrive URL — {url}");

        // Try with ?download=1 appended
        var separator = url.Contains('?') ? '&' : '?';
        var downloadUrl = $"{url}{separator}download=1";

        var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
        request.Headers.Add("User-Agent", "Mozilla/5.0");

        using var response = await client.SendAsync(request, ct);

        // If we got a redirect (3xx), the final Location is the direct link
        if (response.StatusCode is >= HttpStatusCode.MovedPermanently and < (HttpStatusCode)400)
        {
            var location = response.Headers.Location?.ToString();
            if (!string.IsNullOrEmpty(location))
            {
                Logger.Info($"UrlResolverService: OneDrive resolved via redirect — {location}");
                return (location, null);
            }
        }

        // If the response itself is the file (200 with binary content), use the download URL
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
        if (!contentType.Contains("html"))
        {
            Logger.Info($"UrlResolverService: OneDrive resolved — content type {contentType}");
            return (downloadUrl, null);
        }

        // Fallback: return the download URL and let the caller handle it
        Logger.Debug("UrlResolverService: OneDrive redirect did not yield direct link, returning download URL");
        return (downloadUrl, null);
    }

    /// <summary>
    /// Generic: follow redirects, check Content-Type. If it's a binary, return the URL.
    /// If HTML, try to find a download link in the page.
    /// </summary>
    private static async Task<(string Url, string? FileName)> ResolveGenericAsync(string url, HttpClient client, CancellationToken ct)
    {
        Logger.Debug($"UrlResolverService: attempting generic resolution — {url}");

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "";

        // If the final URL is different, we resolved via redirect
        var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? url;
        var fileName = response.Content.Headers.ContentDisposition?.FileName?.Trim('"');

        if (!contentType.Contains("html"))
        {
            Logger.Info($"UrlResolverService: generic resolved — type={contentType}, final={finalUrl}");
            return (finalUrl, fileName);
        }

        // HTML page — try to extract a download link
        Logger.Debug("UrlResolverService: generic — got HTML, scanning for download link");
        var html = await response.Content.ReadAsStringAsync(ct);
        var linkMatch = AnchorDownloadRegex().Match(html);
        if (linkMatch.Success)
        {
            var href = linkMatch.Groups[1].Value;
            if (!href.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                var baseUri = new Uri(finalUrl);
                href = new Uri(baseUri, href).ToString();
            }
            Logger.Info($"UrlResolverService: generic — found download link in HTML: {href}");
            return (href, null);
        }

        Logger.Warn("UrlResolverService: generic — HTML page with no download link found");
        return (url, null);
    }

    [GeneratedRegex(@"/file/d/([^/]+)")]
    private static partial Regex GDriveFileIdRegex();

    [GeneratedRegex("href\\s*=\\s*[\"']([^\"']*download[^\"']*)[\"']", RegexOptions.IgnoreCase)]
    private static partial Regex AnchorDownloadRegex();

    [GeneratedRegex("href\\s*=\\s*[\"']([^\"']*/releases/download/[^\"']+)[\"']", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubReleaseDownloadHrefRegex();

    [GeneratedRegex(@"(?:^|[._\-])(xbox|uwp)(?:$|[._\-])", RegexOptions.IgnoreCase)]
    private static partial Regex XboxOrUwpAssetRegex();

    [GeneratedRegex(@"(?:^|[._\-])(x64|amd64|x86_64)(?:$|[._\-])", RegexOptions.IgnoreCase)]
    private static partial Regex X64ArchRegex();

    [GeneratedRegex(@"(?:^|[._\-])(arm64|arm32|armv7|arm|win32|x86)(?:$|[._\-])", RegexOptions.IgnoreCase)]
    private static partial Regex NonX64ArchRegex();

    [GeneratedRegex(@"(microsoft\.(vclibs|net\.|ui\.xaml|services\.store|windowsappruntime|directx|webview2)|vclibs|\.net\.native|\.net\.core|ui\.xaml|windowsappsdk|directx|webview2|(?:^|[._\-])(dependencies|deps)(?:$|[._\-]))", RegexOptions.IgnoreCase)]
    private static partial Regex DependencyAssetRegex();

    [GeneratedRegex(@"(?:^|[._\-])(linux|macos|osx|darwin|android|ios|flatpak|appimage|freebsd|switch|vita|ps4|ps5|wiiu|3ds|steamdeck|ubuntu|debian|fedora)(?:$|[._\-])", RegexOptions.IgnoreCase)]
    private static partial Regex NonXboxOsRegex();

    [GeneratedRegex(@"(?:^|[._\-])(symbols|pdb|debug|source|src|assets|shaders|overlays|cheats|bios|docs|checksums?)(?:$|[._\-])", RegexOptions.IgnoreCase)]
    private static partial Regex NonPackageZipContentRegex();
}
