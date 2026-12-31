#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XBVault.Helpers;

namespace XBVault.Services;

/// <summary>
/// Cross-platform Companion Relay server (Windows, Linux, macOS, and Android) that
/// bridges Xbox UWP apps (<c>xb-homebrew-vault-uwp</c>, <c>x-files-uwp</c>, etc.)
/// to the console's Xbox Device Portal over the local network.
///
/// Uses raw <see cref="TcpListener"/> + <see cref="UdpClient"/> so no OS URL-ACL or
/// admin elevation is required on Windows, and the exact same code runs on Android.
/// Proxies the full Xbox Device Portal REST API (packages, User Folders / filesystem,
/// SMB credentials, processes, system info, etc.) with streaming uploads &amp; downloads,
/// authenticated over LAN with a per-session random <c>X-Relay-Token</c>.
/// </summary>
public sealed class CompanionRelayService : IDisposable
{
    public const int DefaultTcpPort = 8766;
    public const int DefaultUdpDiscoveryPort = 8767;
    public const int DefaultXboxProbePort = 8765;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly IXboxAuthService _auth;
    private readonly Func<HttpMethod, string, Stream?, string?, long?, CancellationToken, Task<HttpResponseMessage>>? _wdpOverride;
    private readonly HttpClient _pushClient;
    private readonly int _preferredTcpPort;
    private readonly int _udpDiscoveryPort;
    private readonly int _xboxProbePort;
    private readonly bool _enablePushRegistration;
    private readonly object _gate = new();

    private TcpListener? _tcpListener;
    private UdpClient? _udpListener;
    private CancellationTokenSource? _cts;
    private Task? _tcpLoop;
    private Task? _udpLoop;
    private Task? _pushLoop;
    private string _token = string.Empty;
    private string _relayUrl = string.Empty;
    private string _lastXboxIp = string.Empty;
    private int _boundPort;
    private bool _isRunning;
    private bool _xboxPaired;
    private long _requestsServed;
    private bool _disposed;

    public event Action? StateChanged;

    public bool IsRunning => _isRunning;
    public bool XboxPaired => _xboxPaired;
    public int BoundPort => _boundPort;
    internal bool IsUdpDiscoveryActive => _udpListener is not null;
    public string RelayUrl => _relayUrl;
    public string Token => _token;
    public long RequestsServed => Interlocked.Read(ref _requestsServed);
    public string HostName { get; }
    public string PlatformName { get; }
    public string AppVersion { get; }

    public CompanionRelayService(
        IXboxAuthService auth,
        int preferredTcpPort = DefaultTcpPort,
        int udpDiscoveryPort = DefaultUdpDiscoveryPort,
        int xboxProbePort = DefaultXboxProbePort,
        bool enablePushRegistration = true,
        Func<HttpMethod, string, Stream?, string?, long?, CancellationToken, Task<HttpResponseMessage>>? wdpOverride = null,
        HttpClient? pushClient = null)
    {
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        _preferredTcpPort = preferredTcpPort;
        _udpDiscoveryPort = udpDiscoveryPort;
        _xboxProbePort = xboxProbePort;
        _enablePushRegistration = enablePushRegistration;
        _wdpOverride = wdpOverride;
        _pushClient = pushClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

        HostName = ResolveFriendlyHostName();
        PlatformName = OperatingSystem.IsAndroid() ? "android" : "desktop";
        var v = typeof(CompanionRelayService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? BuildInfo.Version;
        var plus = v.IndexOf('+');
        AppVersion = plus >= 0 ? v[..plus] : v;

        _auth.ConnectionChanged += OnXboxConnectionChanged;
        if (_auth.IsConnected)
            Start();
    }

    private void OnXboxConnectionChanged(bool connected)
    {
        if (connected)
            Start();
        else
            Stop();
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _isRunning) return;

            var xboxIp = _auth.Host ?? string.Empty;
            var localIp = ResolveLanIpForTarget(xboxIp);

            TcpListener? listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Any, _preferredTcpPort);
                listener.Start();
            }
            catch (SocketException) when (_preferredTcpPort != 0)
            {
                // Preferred port busy — fall back to an ephemeral port (auto-discovered via push/UDP).
                listener = new TcpListener(IPAddress.Any, 0);
                listener.Start();
            }

            _tcpListener = listener;
            _boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            _relayUrl = $"http://{localIp}:{_boundPort}";
            _lastXboxIp = xboxIp;
            _xboxPaired = false;
            _cts = new CancellationTokenSource();
            var sessionToken = _cts.Token;
            _isRunning = true;

            if (_udpDiscoveryPort > 0)
            {
                try
                {
                    var udp = new UdpClient();
                    udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    udp.Client.Bind(new IPEndPoint(IPAddress.Any, _udpDiscoveryPort));
                    _udpListener = udp;
                    _udpLoop = Task.Run(() => UdpDiscoveryLoopAsync(udp, sessionToken));
                }
                catch (Exception ex)
                {
                    Logger.Warn($"CompanionRelay: UDP discovery listener on port {_udpDiscoveryPort} unavailable: {ex.Message}");
                }
            }

            _tcpLoop = Task.Run(() => TcpAcceptLoopAsync(listener, sessionToken));
            if (_enablePushRegistration && !string.IsNullOrWhiteSpace(xboxIp))
                _pushLoop = Task.Run(() => PushRegistrationLoopAsync(xboxIp, sessionToken));

            Logger.Info($"CompanionRelay: started at {_relayUrl} (host='{HostName}', platform={PlatformName}, xbox={xboxIp})");
        }

        StateChanged?.Invoke();
    }

    public void Stop()
    {
        string prevXboxIp;
        string prevToken;
        CancellationTokenSource? cts;
        TcpListener? tcp;
        UdpClient? udp;

        lock (_gate)
        {
            if (!_isRunning) return;
            _isRunning = false;
            _xboxPaired = false;
            prevXboxIp = _lastXboxIp;
            prevToken = _token;
            cts = _cts;
            tcp = _tcpListener;
            udp = _udpListener;
            _cts = null;
            _tcpListener = null;
            _udpListener = null;
            _boundPort = 0;
            _relayUrl = string.Empty;
        }

        try { cts?.Cancel(); } catch { /* ignore */ }
        try { tcp?.Stop(); } catch { /* ignore */ }
        try { udp?.Close(); udp?.Dispose(); } catch { /* ignore */ }
        cts?.Dispose();

        if (_enablePushRegistration && !string.IsNullOrWhiteSpace(prevXboxIp) && !string.IsNullOrWhiteSpace(prevToken))
        {
            _ = Task.Run(() => SendUnregisterBestEffortAsync(prevXboxIp, prevToken));
        }

        Logger.Info("CompanionRelay: stopped");
        StateChanged?.Invoke();
    }

    private static readonly string[] RelayCapabilities = ["packages", "filesystem", "wdp-full", "streaming", "smb"];

    /// <summary>
    /// Validates whether a requested WDP path + HTTP method is structurally valid for
    /// transparent LAN Device Portal forwarding (all <c>/api/*</c>, <c>/ext/*</c>, and
    /// Device Portal routes are allowed for Xbox UWP apps such as XB Homebrew Vault and X-Files).
    /// </summary>
    internal static bool IsAllowedWdpRequest(string method, string wdpPath)
    {
        if (string.IsNullOrWhiteSpace(method) || string.IsNullOrEmpty(wdpPath))
            return false;

        var validMethod = method.Equals("GET", StringComparison.OrdinalIgnoreCase)
            || method.Equals("HEAD", StringComparison.OrdinalIgnoreCase)
            || method.Equals("POST", StringComparison.OrdinalIgnoreCase)
            || method.Equals("PUT", StringComparison.OrdinalIgnoreCase)
            || method.Equals("DELETE", StringComparison.OrdinalIgnoreCase)
            || method.Equals("PATCH", StringComparison.OrdinalIgnoreCase)
            || method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase);
        if (!validMethod) return false;

        // Must be a relative path on the configured Xbox Device Portal (never an absolute URL / open proxy).
        if (!wdpPath.StartsWith('/') || wdpPath.StartsWith("//", StringComparison.Ordinal))
            return false;
        if (wdpPath.Contains('\r') || wdpPath.Contains('\n'))
            return false;

        var q = wdpPath.IndexOf('?');
        var pathOnly = q >= 0 ? wdpPath[..q] : wdpPath;
        if (pathOnly.Contains("://", StringComparison.Ordinal))
            return false;

        return true;
    }

    internal string BuildOfferPayloadJson(string type = "xbv-relay-offer")
    {
        var payload = new
        {
            type,
            relayUrl = _relayUrl,
            token = _token,
            hostName = HostName,
            platform = PlatformName,
            version = AppVersion,
            xboxIp = _auth.Host ?? _lastXboxIp,
            fullWdp = true,
            mode = "full-wdp",
            capabilities = RelayCapabilities
        };
        return JsonSerializer.Serialize(payload, JsonOpts);
    }

    private async Task PushRegistrationLoopAsync(string xboxIp, CancellationToken ct)
    {
        // Push immediately on connect. UDP discovery still answers immediately while the
        // desktop backs off periodic pushes to a console whose UWP app is not open.
        const int initialRetrySeconds = 8;
        var retrySeconds = initialRetrySeconds;
        var maxRetrySeconds = OperatingSystem.IsAndroid() ? initialRetrySeconds : 60;
        while (!ct.IsCancellationRequested)
        {
            var ok = await TryPushRegisterAsync(xboxIp, ct);
            if (ct.IsCancellationRequested)
                break;

            if (ok != _xboxPaired)
            {
                _xboxPaired = ok;
                StateChanged?.Invoke();
            }

            try
            {
                var delay = TimeSpan.FromSeconds(ok ? 25 : retrySeconds);
                retrySeconds = ok ? initialRetrySeconds : Math.Min(maxRetrySeconds, retrySeconds * 2);
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<bool> TryPushRegisterAsync(string xboxIp, CancellationToken ct)
    {
        try
        {
            var url = $"http://{xboxIp}:{_xboxProbePort}/api/relay/register";
            var json = BuildOfferPayloadJson("xbv-relay-register");
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await _pushClient.PostAsync(url, content, ct);
            if (resp.IsSuccessStatusCode)
            {
                if (!_xboxPaired)
                    Logger.Info($"CompanionRelay: paired with Xbox UWP at {xboxIp}:{_xboxProbePort}");
                return true;
            }
            return false;
        }
        catch
        {
            // Expected when Xbox UWP isn't open yet.
            return false;
        }
    }

    private async Task SendUnregisterBestEffortAsync(string xboxIp, string token)
    {
        try
        {
            var url = $"http://{xboxIp}:{_xboxProbePort}/api/relay/unregister";
            var json = JsonSerializer.Serialize(new { token }, JsonOpts);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _pushClient.PostAsync(url, content, cts.Token);
        }
        catch
        {
            // Best-effort cleanup on disconnect/exit.
        }
    }

    private async Task UdpDiscoveryLoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(ct);
                var text = Encoding.UTF8.GetString(result.Buffer);
                if (!TryParseDiscoverPacket(text, out var requesterPort)) continue;

                var offer = BuildOfferPayloadJson("xbv-relay-offer");
                var bytes = Encoding.UTF8.GetBytes(offer);
                await udp.SendAsync(bytes, bytes.Length, result.RemoteEndPoint);
                Logger.Debug($"CompanionRelay: answered UDP discovery from {result.RemoteEndPoint} (xboxPort={requesterPort}) with {_relayUrl}");

                // Other UWP apps (e.g. X-Files) send xboxPort=0 so they don't collide with XBVault's :8765.
                // Only push HTTP /api/relay/register when the requester explicitly advertised a port > 0.
                if (_enablePushRegistration && requesterPort > 0)
                {
                    var senderIp = result.RemoteEndPoint.Address.ToString();
                    _ = Task.Run(() => TryPushRegisterToPortAsync(senderIp, requesterPort, ct), ct);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                Logger.Debug($"CompanionRelay: UDP loop notice: {ex.Message}");
            }
        }
    }

    private async Task TryPushRegisterToPortAsync(string targetIp, int port, CancellationToken ct)
    {
        try
        {
            var url = $"http://{targetIp}:{port}/api/relay/register";
            var json = BuildOfferPayloadJson("xbv-relay-register");
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            await _pushClient.PostAsync(url, content, ct);
        }
        catch { /* best effort */ }
    }

    internal static bool IsDiscoverPacket(string text) => TryParseDiscoverPacket(text, out _);

    internal static bool TryParseDiscoverPacket(string text, out int xboxPort)
    {
        xboxPort = 0;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("type", out var t)
                || t.ValueKind != JsonValueKind.String
                || !string.Equals(t.GetString(), "xbv-discover", StringComparison.Ordinal))
                return false;

            if (doc.RootElement.TryGetProperty("xboxPort", out var p)
                && p.ValueKind == JsonValueKind.Number
                && p.TryGetInt32(out var portVal)
                && portVal is >= 0 and <= 65535)
            {
                xboxPort = portVal;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task TcpAcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct);
                // Always enter the handler so it disposes the accepted client during shutdown.
                _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Logger.Warn($"CompanionRelay: accept error: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.NoDelay = true;
            using var netStream = client.GetStream();

            try
            {
                var parsed = await ReadHttpRequestHeadAsync(netStream, ct);
                if (parsed is null) return;
                ct.ThrowIfCancellationRequested();

                // Validate X-Relay-Token in constant time
                if (!parsed.Headers.TryGetValue("x-relay-token", out var providedToken)
                    || !TokensMatch(providedToken, _token))
                {
                    await WriteSimpleResponseAsync(netStream, 401, "Unauthorized",
                        "{\"ok\":false,\"error\":\"invalid or missing X-Relay-Token\"}", "application/json", ct);
                    return;
                }

                Interlocked.Increment(ref _requestsServed);
                if (!_xboxPaired)
                {
                    _xboxPaired = true;
                    StateChanged?.Invoke();
                }

                if (parsed.Method.Equals("GET", StringComparison.OrdinalIgnoreCase)
                    && parsed.Target.Equals("/relay/ping", StringComparison.OrdinalIgnoreCase))
                {
                    var pingJson = JsonSerializer.Serialize(new
                    {
                        ok = true,
                        xboxConnected = _auth.IsConnected,
                        hostName = HostName,
                        platform = PlatformName,
                        version = AppVersion,
                        xboxIp = _auth.Host ?? _lastXboxIp,
                        fullWdp = true,
                        mode = "full-wdp",
                        capabilities = RelayCapabilities
                    }, JsonOpts);
                    await WriteSimpleResponseAsync(netStream, 200, "OK", pingJson, "application/json", ct);
                    return;
                }

                const string wdpPrefix = "/relay/wdp";
                if (!parsed.Target.StartsWith(wdpPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    await WriteSimpleResponseAsync(netStream, 404, "Not Found",
                        "{\"ok\":false,\"error\":\"unknown relay route\"}", "application/json", ct);
                    return;
                }

                var wdpTarget = parsed.Target[wdpPrefix.Length..];
                if (string.IsNullOrEmpty(wdpTarget)) wdpTarget = "/";
                if (!IsAllowedWdpRequest(parsed.Method, wdpTarget))
                {
                    Logger.Warn($"CompanionRelay: rejected invalid WDP request {parsed.Method} {wdpTarget}");
                    await WriteSimpleResponseAsync(netStream, 400, "Bad Request",
                        "{\"ok\":false,\"error\":\"invalid relay target or HTTP method\"}", "application/json", ct);
                    return;
                }

                if (!_auth.IsConnected && _wdpOverride is null)
                {
                    await WriteSimpleResponseAsync(netStream, 503, "Service Unavailable",
                        "{\"ok\":false,\"error\":\"companion is not connected to Xbox Device Portal\"}", "application/json", ct);
                    return;
                }

                parsed.Headers.TryGetValue("content-type", out var contentType);
                long? contentLength = null;
                if (parsed.Headers.TryGetValue("content-length", out var clRaw)
                    && long.TryParse(clRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var clVal)
                    && clVal >= 0)
                {
                    contentLength = clVal;
                }

                // Forward safe passthrough request headers (Range, Accept, conditional requests for X-Files).
                Dictionary<string, string>? passHeaders = null;
                foreach (var hk in new[] { "range", "accept", "if-none-match", "if-modified-since" })
                {
                    if (parsed.Headers.TryGetValue(hk, out var hv) && !string.IsNullOrEmpty(hv))
                    {
                        passHeaders ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        passHeaders[hk] = hv;
                    }
                }

                // Stream the request body (without loading large MSIX/file uploads into RAM)
                Stream? bodyStream = null;
                if (contentLength is > 0)
                    bodyStream = new PrefixedBoundedStream(parsed.InitialBodyBytes, netStream, contentLength.Value);

                var method = new HttpMethod(parsed.Method.ToUpperInvariant());
                Logger.Info($"CompanionRelay: proxying {method} {wdpTarget}" +
                            (contentLength is > 0 ? $" ({contentLength.Value / (1024.0 * 1024.0):F2} MB)" : ""));

                using var wdpResp = await ForwardToWdpAsync(method, wdpTarget, bodyStream, contentType, contentLength, passHeaders, ct);
                await StreamWdpResponseAsync(netStream, method, wdpResp, ct);
            }
            catch (OperationCanceledException)
            {
                // Shutdown
            }
            catch (Exception ex)
            {
                Logger.Warn($"CompanionRelay: request failed: {ex.Message}");
                try
                {
                    var errJson = JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOpts);
                    await WriteSimpleResponseAsync(netStream, 502, "Bad Gateway", errJson, "application/json", CancellationToken.None);
                }
                catch { /* socket already closed */ }
            }
        }
    }

    private async Task<HttpResponseMessage> ForwardToWdpAsync(
        HttpMethod method,
        string wdpTarget,
        Stream? bodyStream,
        string? contentType,
        long? contentLength,
        IReadOnlyDictionary<string, string>? passHeaders,
        CancellationToken ct)
    {
        if (_wdpOverride is not null)
            return await _wdpOverride(method, wdpTarget, bodyStream, contentType, contentLength, ct);

        if (_auth is not XboxAuthService concreteAuth)
            throw new InvalidOperationException("CompanionRelay requires XboxAuthService for Device Portal forwarding");

        HttpContent? content = null;
        if (bodyStream is not null)
        {
            content = new StreamContent(bodyStream, bufferSize: 128 * 1024);
            if (!string.IsNullOrWhiteSpace(contentType)
                && MediaTypeHeaderValue.TryParse(contentType, out var mt))
            {
                content.Headers.ContentType = mt;
            }
            if (contentLength.HasValue)
                content.Headers.ContentLength = contentLength.Value;
        }

        return await concreteAuth.RelayForwardAsync(method, wdpTarget, content, passHeaders, ct);
    }

    private static async Task StreamWdpResponseAsync(
        Stream clientStream, HttpMethod reqMethod, HttpResponseMessage wdpResp, CancellationToken ct)
    {
        var statusCode = (int)wdpResp.StatusCode;
        var reason = string.IsNullOrWhiteSpace(wdpResp.ReasonPhrase) ? "OK" : wdpResp.ReasonPhrase;
        var contentType = wdpResp.Content.Headers.ContentType?.ToString();
        var contentLen = wdpResp.Content.Headers.ContentLength;

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {statusCode} {reason}\r\n");
        if (!string.IsNullOrEmpty(contentType))
            sb.Append(CultureInfo.InvariantCulture, $"Content-Type: {contentType}\r\n");
        if (contentLen.HasValue)
            sb.Append(CultureInfo.InvariantCulture, $"Content-Length: {contentLen.Value}\r\n");
        if (wdpResp.Content.Headers.ContentDisposition is { } disp)
            sb.Append(CultureInfo.InvariantCulture, $"Content-Disposition: {disp}\r\n");
        if (wdpResp.Content.Headers.ContentRange is { } cr)
            sb.Append(CultureInfo.InvariantCulture, $"Content-Range: {cr}\r\n");
        if (wdpResp.Headers.TryGetValues("Accept-Ranges", out var ar))
            sb.Append(CultureInfo.InvariantCulture, $"Accept-Ranges: {string.Join(", ", ar)}\r\n");
        if (wdpResp.Headers.ETag is { } etag)
            sb.Append(CultureInfo.InvariantCulture, $"ETag: {etag}\r\n");
        sb.Append("Connection: close\r\n\r\n");

        var headBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await clientStream.WriteAsync(headBytes, ct);

        if (reqMethod != HttpMethod.Head && statusCode != 204 && statusCode != 304)
        {
            await using var wdpStream = await wdpResp.Content.ReadAsStreamAsync(ct);
            await wdpStream.CopyToAsync(clientStream, 128 * 1024, ct);
        }

        await clientStream.FlushAsync(ct);
    }

    private static bool TokensMatch(string provided, string expected)
    {
        if (string.IsNullOrEmpty(provided) || string.IsNullOrEmpty(expected)) return false;
        var a = Encoding.UTF8.GetBytes(provided.Trim());
        var b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private sealed record ParsedRequestHead(
        string Method,
        string Target,
        Dictionary<string, string> Headers,
        byte[] InitialBodyBytes);

    private static async Task<ParsedRequestHead?> ReadHttpRequestHeadAsync(Stream stream, CancellationToken ct)
    {
        const int maxHeadBytes = 64 * 1024;
        using var ms = new MemoryStream();
        var buf = new byte[4096];
        int headerEnd = -1;

        while (ms.Length < maxHeadBytes)
        {
            var n = await stream.ReadAsync(buf, ct);
            if (n <= 0) break;
            ms.Write(buf, 0, n);

            var span = ms.GetBuffer().AsSpan(0, (int)ms.Length);
            headerEnd = span.IndexOf("\r\n\r\n"u8);
            if (headerEnd >= 0) break;
        }

        if (headerEnd < 0) return null;

        var rawBuf = ms.GetBuffer();
        var headText = Encoding.ASCII.GetString(rawBuf, 0, headerEnd);
        var bodyStart = headerEnd + 4;
        var remaining = (int)ms.Length - bodyStart;
        var initialBody = remaining > 0 ? rawBuf.AsSpan(bodyStart, remaining).ToArray() : Array.Empty<byte>();

        var lines = headText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return null;
        var parts = lines[0].Split(' ');
        if (parts.Length < 2) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            var k = lines[i][..colon].Trim();
            var v = lines[i][(colon + 1)..].Trim();
            headers[k] = v;
        }

        return new ParsedRequestHead(parts[0], parts[1], headers, initialBody);
    }

    private static Task WriteSimpleResponseAsync(
        Stream stream, int statusCode, string reason, string body, string contentType, CancellationToken ct)
        => WriteRawResponseAsync(stream, statusCode, reason, Encoding.UTF8.GetBytes(body), contentType, ct);

    private static async Task WriteRawResponseAsync(
        Stream stream, int statusCode, string reason, byte[] body, string contentType, CancellationToken ct)
    {
        var head = $"HTTP/1.1 {statusCode} {reason}\r\n" +
                   $"Content-Type: {contentType}\r\n" +
                   $"Content-Length: {body.Length}\r\n" +
                   $"Connection: close\r\n\r\n";
        var headBytes = Encoding.ASCII.GetBytes(head);
        await stream.WriteAsync(headBytes, ct);
        if (body.Length > 0)
            await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    private static string ResolveFriendlyHostName()
    {
        try
        {
            var name = Environment.MachineName;
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        catch { /* Android sandbox may restrict MachineName */ }
        return OperatingSystem.IsAndroid() ? "Android" : "XBVault-PC";
    }

    internal static string ResolveLanIpForTarget(string targetIp)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(targetIp))
            {
                using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                sock.Connect(targetIp, 11443);
                if (sock.LocalEndPoint is IPEndPoint ep && !IPAddress.IsLoopback(ep.Address))
                    return ep.Address.ToString();
            }
        }
        catch { /* fall through */ }

        try
        {
            using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            sock.Connect("1.1.1.1", 80);
            if (sock.LocalEndPoint is IPEndPoint ep && !IPAddress.IsLoopback(ep.Address))
                return ep.Address.ToString();
        }
        catch { /* fall through */ }

        return "127.0.0.1";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _auth.ConnectionChanged -= OnXboxConnectionChanged;
        Stop();
        _pushClient.Dispose();
    }

    /// <summary>
    /// Reads up to <c>_remaining</c> bytes by first draining the bytes already read past
    /// <c>\r\n\r\n</c>, then streaming directly from the underlying TCP socket.
    /// </summary>
    private sealed class PrefixedBoundedStream : Stream
    {
        private readonly byte[] _prefix;
        private int _prefixOffset;
        private readonly Stream _inner;
        private long _remaining;

        public PrefixedBoundedStream(byte[] prefix, Stream inner, long totalLength)
        {
            _prefix = prefix;
            _inner = inner;
            _remaining = totalLength;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
            => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_remaining <= 0 || buffer.Length == 0) return 0;
            var toRead = (int)Math.Min(buffer.Length, _remaining);

            if (_prefixOffset < _prefix.Length)
            {
                var avail = _prefix.Length - _prefixOffset;
                var take = Math.Min(avail, toRead);
                _prefix.AsSpan(_prefixOffset, take).CopyTo(buffer.Span);
                _prefixOffset += take;
                _remaining -= take;
                return take;
            }

            var n = await _inner.ReadAsync(buffer[..toRead], cancellationToken);
            _remaining -= n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
