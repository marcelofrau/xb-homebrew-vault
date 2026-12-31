using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class CompanionRelayServiceTests
{
    private sealed class FakeAuth : IXboxAuthService
    {
        public bool IsConfigured { get; set; } = true;
        public bool IsConnected { get; set; }
        public string? SmbPassword => null;
        public string? Host { get; set; } = "127.0.0.1";
        public event Action<bool>? ConnectionChanged;

        public void SetConnected(bool connected)
        {
            IsConnected = connected;
            ConnectionChanged?.Invoke(connected);
        }

        public void Configure(string baseUrl, string username, string password) { }
        public SshConnectionInfo GetSshCredentials() => new("127.0.0.1", 22, "u", "p");
        public Task<string?> FetchSmbPasswordAsync() => Task.FromResult<string?>(null);
        public string? GetDevPortalUrl() => null;
        public void MarkConnected() => SetConnected(true);
        public void Disconnect() => SetConnected(false);
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(IsConnected);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
            => Task.FromResult(new ConnectionTestResult(true, 200, null));
        public void Dispose() { }
    }

    [Theory]
    [InlineData("GET", "/api/app/packagemanager/packages", true)]
    [InlineData("GET", "/api/app/packagemanager/state", true)]
    [InlineData("POST", "/api/app/packagemanager/package?package=App.msix", true)]
    [InlineData("DELETE", "/api/app/packagemanager/package?package=App_1.0_x64__abc", true)]
    [InlineData("POST", "/api/taskmanager/app?appid=abc&package=def", true)]
    [InlineData("GET", "/api/filesystem/apps/knownfolders", true)]
    [InlineData("GET", "/api/filesystem/apps/files?knownfolderid=LocalAppData&packagefullname=App&path=%5CSettings%5CSub", true)]
    [InlineData("GET", "/api/filesystem/apps/file?knownfolderid=LocalAppData&filename=save.bin&packagefullname=App&path=%5C", true)]
    [InlineData("POST", "/api/filesystem/apps/file?knownfolderid=LocalAppData&packagefullname=App&path=%5C&extract=false", true)]
    [InlineData("DELETE", "/api/filesystem/apps/file?knownfolderid=LocalAppData&filename=save.bin&packagefullname=App&path=%5C", true)]
    [InlineData("POST", "/api/filesystem/apps/rename?knownfolderid=LocalAppData&filename=a.txt&newfilename=b.txt&packagefullname=App&path=%5C", true)]
    [InlineData("POST", "/api/filesystem/apps/folder?knownfolderid=LocalAppData&newfoldername=Sub&packagefullname=App&path=%5C", true)]
    [InlineData("GET", "/ext/smb/developerfolder", true)]
    [InlineData("GET", "/api/os/info", true)]
    [InlineData("POST", "/api/control/restart", true)]
    [InlineData("PUT", "/api/filesystem/apps/file", true)]
    [InlineData("HEAD", "/api/filesystem/apps/file", true)]
    [InlineData("GET", "//evil.com/path", false)]
    [InlineData("GET", "/http://evil.com/path", false)]
    [InlineData("GET", "no-leading-slash", false)]
    [InlineData("TRACE", "/api/os/info", false)]
    public void WdpTargetValidation_AllowsFullDevicePortalAndBlocksOpenProxy(string method, string path, bool expected)
    {
        Assert.Equal(expected, CompanionRelayService.IsAllowedWdpRequest(method, path));
    }

    [Fact]
    public async Task Relay_StartsAutomaticallyOnConnect_AuthenticatesAndProxiesStreamingPost()
    {
        var auth = new FakeAuth();
        string? capturedTarget = null;
        string? capturedContentType = null;
        byte[]? capturedBody = null;

        using var relay = new CompanionRelayService(
            auth,
            preferredTcpPort: 0,
            udpDiscoveryPort: 0,
            enablePushRegistration: false,
            wdpOverride: async (method, target, body, contentType, contentLength, ct) =>
            {
                capturedTarget = target;
                capturedContentType = contentType;
                if (body is not null)
                {
                    using var ms = new MemoryStream();
                    await body.CopyToAsync(ms, ct);
                    capturedBody = ms.ToArray();
                }

                if (method == HttpMethod.Get && target == "/api/app/packagemanager/packages")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"InstalledPackages\":[]}", Encoding.UTF8, "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"Success\":true,\"Code\":0}", Encoding.UTF8, "application/json")
                };
            });

        Assert.False(relay.IsRunning);

        // Connecting Xbox auto-starts the Relay
        auth.SetConnected(true);
        Assert.True(relay.IsRunning);
        Assert.True(relay.BoundPort > 0);
        Assert.False(string.IsNullOrEmpty(relay.Token));

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{relay.BoundPort}") };

        // 1) Missing token -> 401
        using (var unauth = await http.GetAsync("/relay/ping"))
            Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // 2) Valid token ping -> 200 with xboxConnected=true
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/relay/ping"))
        {
            req.Headers.Add("X-Relay-Token", relay.Token);
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("xboxConnected").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("fullWdp").GetBoolean());
            var caps = doc.RootElement.GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Contains("packages", caps);
            Assert.Contains("filesystem", caps);
        }

        // 3) Open-proxy scheme injection -> 400 Bad Request
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/relay/wdp//evil.example/secret"))
        {
            req.Headers.Add("X-Relay-Token", relay.Token);
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        }

        // 3b) X-Files User Folders route preserves %5C backslashes verbatim in query string
        const string xfilesTarget = "/api/filesystem/apps/files?knownfolderid=LocalAppData&packagefullname=App&path=%5CSettings%5CSub";
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/relay/wdp" + xfilesTarget))
        {
            req.Headers.Add("X-Relay-Token", relay.Token);
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal(xfilesTarget, capturedTarget);
        }

        // 3c) X-Files empty-body POST routes (rename & folder) forward verbatim query strings cleanly
        const string renameTarget = "/api/filesystem/apps/rename?knownfolderid=LocalAppData&filename=a.txt&newfilename=b.txt&packagefullname=App&path=%5C";
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/relay/wdp" + renameTarget))
        {
            req.Headers.Add("X-Relay-Token", relay.Token);
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal(renameTarget, capturedTarget);
        }

        const string mkdirTarget = "/api/filesystem/apps/folder?knownfolderid=LocalAppData&newfoldername=NewDir&packagefullname=App&path=%5C";
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/relay/wdp" + mkdirTarget))
        {
            req.Headers.Add("X-Relay-Token", relay.Token);
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal(mkdirTarget, capturedTarget);
        }

        // 4) Allowed GET packages -> 200
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/relay/wdp/api/app/packagemanager/packages"))
        {
            req.Headers.Add("X-Relay-Token", relay.Token);
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Contains("InstalledPackages", await resp.Content.ReadAsStringAsync());
        }

        // 5) Streaming POST package upload preserves exact bytes and content-type
        var payload = new byte[128 * 1024 + 37];
        Random.Shared.NextBytes(payload);
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/relay/wdp/api/app/packagemanager/package?package=Test.msix"))
        {
            req.Headers.Add("X-Relay-Token", relay.Token);
            req.Content = new ByteArrayContent(payload);
            req.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("multipart/form-data; boundary=abc");
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        Assert.Equal("/api/app/packagemanager/package?package=Test.msix", capturedTarget);
        Assert.Equal("multipart/form-data; boundary=abc", capturedContentType);
        Assert.Equal(payload, capturedBody);
        Assert.True(relay.XboxPaired);
        Assert.True(relay.RequestsServed >= 3);

        // Disconnecting Xbox auto-stops the Relay
        auth.SetConnected(false);
        Assert.False(relay.IsRunning);
        Assert.False(relay.XboxPaired);
    }

    [Fact]
    public async Task Relay_AnswersUdpDiscoveryPackets()
    {
        var auth = new FakeAuth { IsConnected = true };
        var udpPort = FindFreeUdpPort();

        using var relay = new CompanionRelayService(
            auth,
            preferredTcpPort: 0,
            udpDiscoveryPort: udpPort,
            enablePushRegistration: false);

        Assert.True(relay.IsRunning);

        using var probe = new UdpClient(0);
        // Test xboxPort=0 (X-Files / secondary UWP clients that do not open :8765)
        var discover = Encoding.UTF8.GetBytes("{\"type\":\"xbv-discover\",\"xboxPort\":0,\"version\":\"1.0.0\"}");
        await probe.SendAsync(discover, discover.Length, new IPEndPoint(IPAddress.Loopback, udpPort));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var reply = await probe.ReceiveAsync(cts.Token);
        var text = Encoding.UTF8.GetString(reply.Buffer);

        using var doc = JsonDocument.Parse(text);
        Assert.Equal("xbv-relay-offer", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(relay.Token, doc.RootElement.GetProperty("token").GetString());
        Assert.Equal(relay.RelayUrl, doc.RootElement.GetProperty("relayUrl").GetString());
        Assert.True(doc.RootElement.GetProperty("fullWdp").GetBoolean());
        Assert.Equal("3.0.0", doc.RootElement.GetProperty("version").GetString());
        Assert.True(CompanionRelayService.TryParseDiscoverPacket("{\"type\":\"xbv-discover\",\"xboxPort\":0}", out var parsedZero) && parsedZero == 0);
        Assert.True(CompanionRelayService.TryParseDiscoverPacket("{\"type\":\"xbv-discover\",\"xboxPort\":8765}", out var parsedPort) && parsedPort == 8765);
    }

    [Fact]
    public void MainViewModel_ReflectsRelayActiveState()
    {
        var auth = new FakeAuth();
        using var relay = new CompanionRelayService(
            auth,
            preferredTcpPort: 0,
            udpDiscoveryPort: 0,
            enablePushRegistration: false);
        var vm = new MainViewModel(auth, relay);

        Assert.False(vm.IsRelayActive);
        auth.SetConnected(true);
        Assert.True(relay.IsRunning);
    }

    private static int FindFreeUdpPort()
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)s.LocalEndPoint!).Port;
    }
}
