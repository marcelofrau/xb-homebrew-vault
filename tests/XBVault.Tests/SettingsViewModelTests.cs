using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

[Collection("GlobalSettings")]
public class SettingsViewModelTests : IDisposable
{
    private readonly string _dir;
    private readonly double _origUiScale;
    private readonly string _origMinLogLevel;
    private readonly bool _origAutoConnect;
    private readonly int _origUpdateInterval;
    private readonly string _origLanguage;
    private readonly LogLevel _origLoggerMinLevel;

    public SettingsViewModelTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-settings-vm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);

        var cur = SettingsService.Current;
        _origUiScale = cur.UiScale;
        _origMinLogLevel = cur.MinLogLevel;
        _origAutoConnect = cur.AutoConnect;
        _origUpdateInterval = cur.UpdateCheckIntervalMinutes;
        _origLanguage = cur.Language;
        _origLoggerMinLevel = Logger.MinLevel;
    }

    public void Dispose()
    {
        var cur = SettingsService.Current;
        cur.UiScale = _origUiScale;
        cur.MinLogLevel = _origMinLogLevel;
        cur.AutoConnect = _origAutoConnect;
        cur.UpdateCheckIntervalMinutes = _origUpdateInterval;
        cur.Language = _origLanguage;
        Logger.MinLevel = _origLoggerMinLevel;

        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private sealed class FakeAuth : IXboxAuthService
    {
        public bool IsConfigured { get; set; }
        public bool IsConnected { get; set; }
        public ConnectionTestResult TestResult { get; set; } = new(true, 200, null);
        public bool ThrowOnTest { get; set; }
        public string? ConfiguredBaseUrl { get; private set; }
        public string? SmbPassword => null;
        public string? Host => "192.168.0.1";
#pragma warning disable CS0067
        public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067
        public void Configure(string baseUrl, string username, string password) => ConfiguredBaseUrl = baseUrl;
        public SshConnectionInfo GetSshCredentials() => new("localhost", 22, "user", "pass");
        public Task<string?> FetchSmbPasswordAsync() => Task.FromResult<string?>(null);
        public string? GetDevPortalUrl() => null;
        public void MarkConnected() { }
        public void Disconnect() { }
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(IsConnected);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
        {
            if (ThrowOnTest) throw new HttpRequestException("simulated failure");
            return Task.FromResult(TestResult);
        }
        public void Dispose() { }
    }

    [Fact]
    public void DesktopStartup_ForcesAutoconnectWhileSelected()
    {
        var cache = new CacheService(Path.Combine(_dir, "cache"));
        var vm = new SettingsViewModel(new FakeAuth(), cache);
        vm.AutoConnect = false;

        vm.StartDesktopAtLogin = true;
        vm.DesktopAutoConnect = false;

        Assert.True(vm.DesktopAutoConnect);
        Assert.False(vm.CanChangeDesktopAutoConnect);

        vm.StartDesktopAtLogin = false;
        Assert.True(vm.CanChangeDesktopAutoConnect);
        Assert.False(vm.DesktopAutoConnect);
    }

    [Fact]
    public void Validation_FlagsInvalidPortAndAddress_AndTracksUnsavedChanges()
    {
        var cache = new CacheService(Path.Combine(_dir, "cache"));
        var vm = new SettingsViewModel(new FakeAuth(), cache);

        Assert.False(vm.HasUnsavedChanges);

        vm.Port = "99999";
        Assert.False(string.IsNullOrEmpty(vm.PortError));
        Assert.True(vm.HasUnsavedChanges);

        vm.Port = "11443";
        Assert.True(string.IsNullOrEmpty(vm.PortError));

        vm.Address = "not a valid host !!!";
        Assert.False(string.IsNullOrEmpty(vm.AddressError));

        vm.Address = "192.168.1.50";
        Assert.True(string.IsNullOrEmpty(vm.AddressError));
    }

    [Fact]
    public async Task TestConnection_FallbackPath_ValidatesAndRecoversFromException()
    {
        var auth = new FakeAuth();
        var cache = new CacheService(Path.Combine(_dir, "cache"));
        var vm = new SettingsViewModel(auth, cache);

        vm.Address = "";
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal("Enter an address first", vm.ConnectionStatus);

        vm.Address = "192.168.1.50";
        vm.Username = "";
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal("Enter a username first", vm.ConnectionStatus);

        vm.Username = "DevToolsUser";
        vm.Port = "invalid";
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.Equal("Enter a valid port", vm.ConnectionStatus);

        // Success path
        vm.Port = "11443";
        vm.Password = "secret";
        vm.UseHttps = true;
        auth.TestResult = new ConnectionTestResult(true, 200, null);
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);
        Assert.Equal("Connected", vm.ConnectionStatus);
        Assert.Equal("https://192.168.1.50:11443", auth.ConfiguredBaseUrl);
        Assert.False(vm.IsTestingConnection);

        // Failure path
        auth.TestResult = new ConnectionTestResult(false, 401, "Unauthorized");
        await vm.TestConnectionCommand.ExecuteAsync(null);
        Assert.False(vm.IsConnected);
        Assert.Equal("Connection failed", vm.ConnectionStatus);

        // Regression: exception in TestConnectionAsync still resets IsTestingConnection
        auth.ThrowOnTest = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => vm.TestConnectionCommand.ExecuteAsync(null));
        Assert.False(vm.IsTestingConnection);
    }

    [Fact]
    public async Task ClearCache_RespectsConfirmationAndUpdatesCacheSize()
    {
        var cacheDir = Path.Combine(_dir, "cache-clear");
        var cache = new CacheService(cacheDir);
        var appDir = cache.GetAppCacheDir("scummvm");
        File.WriteAllBytes(Path.Combine(appDir, "payload.bin"), new byte[4096]);

        var vm = new SettingsViewModel(new FakeAuth(), cache);
        Assert.True(vm.CacheSizeBytes >= 4096);

        // Cancelled confirmation keeps cache intact
        vm.ShowConfirmAsync = (_, _, _, _, _, _) => Task.FromResult(false);
        await vm.ClearCacheCommand.ExecuteAsync(null);
        Assert.True(vm.CacheSizeBytes >= 4096);

        // Confirmed clears cache
        vm.ShowConfirmAsync = (_, _, _, _, _, _) => Task.FromResult(true);
        await vm.ClearCacheCommand.ExecuteAsync(null);
        Assert.Equal(0, vm.CacheSizeBytes);
        Assert.Equal("Cache cleared", vm.ConnectionStatus);
    }

    [Fact]
    public async Task UtilityCommands_InvokeDelegatesAndResetToDefaults()
    {
        var cache = new CacheService(Path.Combine(_dir, "cache-util"));
        var vm = new SettingsViewModel(new FakeAuth(), cache);

        var logsOpened = false;
        var reconfigCalled = false;
        vm.ShowLogsAction = () => logsOpened = true;
        vm.ReconfigureCredentialsRequested = () => { reconfigCalled = true; return Task.CompletedTask; };

        vm.GoToLogsCommand.Execute(null);
        vm.ReconfigureCredentialsCommand.Execute(null);
        Assert.True(logsOpened);
        Assert.True(reconfigCalled);

        vm.ResetToDefaultsCommand.Execute(null);
        Assert.True(vm.ShowSavedNotification);
        Assert.Contains("reset to defaults", vm.SavedNotificationText, StringComparison.OrdinalIgnoreCase);

        vm.DismissSavedNotificationCommand.Execute(null);
        Assert.False(vm.ShowSavedNotification);
    }
}
