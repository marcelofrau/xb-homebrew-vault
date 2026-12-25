using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class ConnectionAndScreenshotViewModelTests
{
    private sealed class FakeAuth : IXboxAuthService
    {
        public bool IsConfigured => true;
        public bool IsConnected => false;
        public string? SmbPassword => null;
        public string? Host => "192.168.0.1";
#pragma warning disable CS0067
        public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067
        public void Configure(string baseUrl, string username, string password) { }
        public SshConnectionInfo GetSshCredentials() => new("localhost", 22, "user", "pass");
        public Task<string?> FetchSmbPasswordAsync() => Task.FromResult<string?>(null);
        public string? GetDevPortalUrl() => null;
        public void MarkConnected() { }
        public void Disconnect() { }
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
            => Task.FromResult(new ConnectionTestResult(false, null, "timed out"));
        public void Dispose() { }
    }

    private sealed class FakeNetwork : IXboxNetworkService
    {
        public Task<string?> GetNetworkConfigAsync() => Task.FromResult<string?>(null);
        public Task<string?> GetWifiInterfacesAsync() => Task.FromResult<string?>(null);
        public Task<string?> GetWifiNetworksAsync(string guid) => Task.FromResult<string?>(null);
    }

    private sealed class FakeSystem : IXboxSystemService
    {
        public byte[]? ScreenshotBytes { get; set; }
        public Task<byte[]?> CaptureScreenshotAsync(CancellationToken ct = default) => Task.FromResult(ScreenshotBytes);
        public Task<string?> GetSystemInfoAsync() => Task.FromResult<string?>(null);
        public Task<ConsoleInfo?> GetConsoleInfoAsync() => Task.FromResult<ConsoleInfo?>(null);
        public Task<string?> GetMachineNameAsync() => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<XboxSetting>> GetXboxSettingsAsync() => Task.FromResult<IReadOnlyList<XboxSetting>>([]);
        public Task<string?> GetCrashDumpsAsync() => Task.FromResult<string?>(null);
        public Task<bool> DeleteCrashDumpAsync(string filename) => Task.FromResult(true);
        public Task<string?> GetCrashControlAsync() => Task.FromResult<string?>(null);
        public Task<bool> SetCrashControlAsync(bool enabled) => Task.FromResult(true);
        public Task<bool> RestartXboxAsync() => Task.FromResult(true);
        public Task<bool> ShutdownXboxAsync() => Task.FromResult(true);
    }

    [Theory]
    [InlineData("Connection timed out", "NO ANSWER")]
    [InlineData("Connection refused by host", "BUSY SIGNAL")]
    [InlineData("Host unreachable", "NUMBER DISCONNECTED")]
    [InlineData("DNS lookup failed", "INVALID NUMBER")]
    [InlineData("Could not resolve host", "INVALID NUMBER")]
    [InlineData("HTTP 401 Unauthorized", "PASSWORD REJECTED")]
    [InlineData("HTTP 403 Forbidden", "ACCESS DENIED")]
    [InlineData("HTTP 404 Not Found", "NOT FOUND")]
    [InlineData("Something unexpected", "NO CARRIER")]
    public void ConnectionViewModel_MapDialupError_CoversAllCases(string detail, string expected)
    {
        Assert.Equal(expected, ConnectionViewModel.MapDialupError(detail));
    }

    [Fact]
    public void ConnectionViewModel_IdleCancel_SetsIsCancelledAndInvokesCloseAction()
    {
        using var vm = new ConnectionViewModel(new FakeAuth(), new FakeNetwork()) { AutoStartOnOpen = true };
        var closed = false;
        vm.CloseAction = () => closed = true;

        Assert.True(vm.IsActive);
        Assert.True(vm.AutoStartOnOpen);

        vm.CancelCommand.Execute(null);

        Assert.True(vm.IsCancelled);
        Assert.False(vm.IsActive);
        Assert.True(closed);
        Assert.Contains(vm.OutputLines, l => l.Contains("CANCELLED"));
    }

    [Fact]
    public async Task ScreenshotViewModel_NullData_SetsInfoStatusAndDerivedVisualProps()
    {
        using var vm = new ScreenshotViewModel(new FakeSystem { ScreenshotBytes = null });

        Assert.False(vm.HasScreenshot);
        Assert.False(vm.HasStatus);
        Assert.Equal("Start Live", vm.LiveButtonText);

        await vm.CaptureScreenshotCommand.ExecuteAsync(null);

        Assert.False(vm.IsCapturing);
        Assert.True(vm.HasStatus);
        Assert.True(vm.IsStatusInfo);
        Assert.False(vm.IsStatusError);
        Assert.Contains("not available", vm.StatusMessage);
        Assert.Equal("#3399FF", vm.StatusForeground);
        Assert.Contains("status-info", vm.StatusIconPath);
    }

    [Fact]
    public async Task ScreenshotViewModel_CorruptImageBytes_SetsErrorStatus()
    {
        using var vm = new ScreenshotViewModel(new FakeSystem { ScreenshotBytes = [1, 2, 3, 4] });

        await vm.CaptureScreenshotCommand.ExecuteAsync(null);

        Assert.False(vm.IsCapturing);
        Assert.True(vm.IsStatusError);
        Assert.Equal("Screenshot failed", vm.StatusMessage);
        Assert.Equal("#FF5555", vm.StatusForeground);
    }

    [Fact]
    public async Task ScreenshotViewModel_SaveWithoutImage_IsNoOp()
    {
        using var vm = new ScreenshotViewModel(new FakeSystem());
        var dialogCalled = false;
        vm.SaveScreenshotDialog = _ => { dialogCalled = true; return Task.FromResult<string?>("out.png"); };

        await vm.SaveScreenshotCommand.ExecuteAsync(null);

        Assert.False(dialogCalled);
    }
}
