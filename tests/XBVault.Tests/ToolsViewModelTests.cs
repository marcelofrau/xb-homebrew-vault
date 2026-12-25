using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class ToolsViewModelTests
{
    private sealed class FakeAuth : IXboxAuthService
    {
        public bool IsConfigured => true;
        public bool IsConnected { get; set; }
        public bool EnsureConnectedResult { get; set; }
        public string? DevPortalUrl { get; set; }
        public int MarkConnectedCalls { get; private set; }
        public string? SmbPassword => null;
        public string? Host => "192.168.0.1";
        public event Action<bool>? ConnectionChanged;

        public void RaiseConnectionChanged(bool connected)
        {
            IsConnected = connected;
            ConnectionChanged?.Invoke(connected);
        }

        public void Configure(string baseUrl, string username, string password) { }
        public SshConnectionInfo GetSshCredentials() => new("localhost", 22, "user", "pass");
        public Task<string?> FetchSmbPasswordAsync() => Task.FromResult<string?>(null);
        public string? GetDevPortalUrl() => DevPortalUrl;
        public void MarkConnected() => MarkConnectedCalls++;
        public void Disconnect() { }
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(EnsureConnectedResult);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
            => Task.FromResult(new ConnectionTestResult(true, 200, null));
        public void Dispose() { }
    }

    private sealed class FakeSystem : IXboxSystemService
    {
        public bool RestartResult { get; set; } = true;
        public bool ShutdownResult { get; set; } = true;
        public int RestartCalls { get; private set; }
        public int ShutdownCalls { get; private set; }

        public Task<byte[]?> CaptureScreenshotAsync(CancellationToken ct = default) => Task.FromResult<byte[]?>(null);
        public Task<string?> GetSystemInfoAsync() => Task.FromResult<string?>(null);
        public Task<ConsoleInfo?> GetConsoleInfoAsync() => Task.FromResult<ConsoleInfo?>(null);
        public Task<string?> GetMachineNameAsync() => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<XboxSetting>> GetXboxSettingsAsync() => Task.FromResult<IReadOnlyList<XboxSetting>>([]);
        public Task<string?> GetCrashDumpsAsync() => Task.FromResult<string?>(null);
        public Task<bool> DeleteCrashDumpAsync(string filename) => Task.FromResult(true);
        public Task<string?> GetCrashControlAsync() => Task.FromResult<string?>(null);
        public Task<bool> SetCrashControlAsync(bool enabled) => Task.FromResult(true);
        public Task<bool> RestartXboxAsync() { RestartCalls++; return Task.FromResult(RestartResult); }
        public Task<bool> ShutdownXboxAsync() { ShutdownCalls++; return Task.FromResult(ShutdownResult); }
    }

    [Fact]
    public async Task ToolOpenCommands_RequireConnectionAndInvokeDelegatesWhenConnected()
    {
        var auth = new FakeAuth { IsConnected = false, EnsureConnectedResult = false };
        var vm = new ToolsViewModel(auth, new FakeSystem());
        var opened = new List<string>();
        vm.ShowScreenshotAction = () => opened.Add("screenshot");
        vm.ShowSystemInfoAction = () => opened.Add("sysinfo");
        vm.ShowProcessesAction = () => opened.Add("processes");
        vm.ShowNetworkInfoAction = () => opened.Add("network");
        vm.ShowPerformanceAction = () => opened.Add("perf");
        vm.ShowCustomInstallAction = () => opened.Add("custom");
        vm.ShowCrashDataAction = () => opened.Add("crash");
        vm.OpenLoopbackExemptAction = () => opened.Add("loopback");
        vm.OpenLoopbackExemptQuickAction = () => opened.Add("loopback-quick");

        Assert.True(vm.ShowDisconnected);
        Assert.False(vm.ShowContent);

        // Disconnected -> blocked with status message
        await vm.OpenScreenshotCommand.ExecuteAsync(null);
        Assert.Empty(opened);
        Assert.Contains("Not connected", vm.StatusMessage);

        // Connected -> every delegate fires
        auth.RaiseConnectionChanged(true);
        auth.EnsureConnectedResult = true;
        Assert.False(vm.ShowDisconnected);
        Assert.True(vm.ShowContent);

        await vm.OpenScreenshotCommand.ExecuteAsync(null);
        await vm.OpenSystemInfoCommand.ExecuteAsync(null);
        await vm.OpenProcessesCommand.ExecuteAsync(null);
        await vm.OpenNetworkInfoCommand.ExecuteAsync(null);
        await vm.OpenPerformanceCommand.ExecuteAsync(null);
        await vm.OpenCustomInstallCommand.ExecuteAsync(null);
        await vm.OpenCrashDataCommand.ExecuteAsync(null);
        await vm.OpenLoopbackExemptCommand.ExecuteAsync(null);
        await vm.OpenLoopbackExemptQuickCommand.ExecuteAsync(null);

        Assert.Equal(
            ["screenshot", "sysinfo", "processes", "network", "perf", "custom", "crash", "loopback", "loopback-quick"],
            opened);
    }

    [Fact]
    public async Task OpenDevPortal_UsesConfiguredUrlOrShowsMissingUrlStatus()
    {
        var auth = new FakeAuth { EnsureConnectedResult = true, DevPortalUrl = null };
        var vm = new ToolsViewModel(auth, new FakeSystem());
        string? launchedUrl = null;
        vm.OpenUrlAction = u => launchedUrl = u;

        await vm.OpenDevPortalCommand.ExecuteAsync(null);
        Assert.Null(launchedUrl);
        Assert.Equal("No Xbox URL configured", vm.StatusMessage);

        auth.DevPortalUrl = "https://192.168.1.50:11443";
        await vm.OpenDevPortalCommand.ExecuteAsync(null);
        Assert.Equal("https://192.168.1.50:11443", launchedUrl);
    }

    [Fact]
    public async Task RestartAndShutdown_RespectConfirmationAndReportResult()
    {
        var auth = new FakeAuth { EnsureConnectedResult = true };
        var sys = new FakeSystem();
        var vm = new ToolsViewModel(auth, sys);

        // Declined -> never calls system service
        vm.ShowConfirmAsync = (_, _, _, _, _, _) => Task.FromResult(false);
        await vm.RestartXboxCommand.ExecuteAsync(null);
        await vm.ShutdownXboxCommand.ExecuteAsync(null);
        Assert.Equal(0, sys.RestartCalls);
        Assert.Equal(0, sys.ShutdownCalls);

        // Confirmed -> executes and sets status
        vm.ShowConfirmAsync = (_, _, _, _, _, _) => Task.FromResult(true);
        await vm.RestartXboxCommand.ExecuteAsync(null);
        Assert.Equal(1, sys.RestartCalls);
        Assert.Equal("Restart command sent", vm.StatusMessage);

        sys.ShutdownResult = false;
        await vm.ShutdownXboxCommand.ExecuteAsync(null);
        Assert.Equal(1, sys.ShutdownCalls);
        Assert.Equal("Shutdown failed", vm.StatusMessage);
    }

    [Fact]
    public async Task ConnectCommand_MarksAuthConnectedWhenDialogSucceeds()
    {
        var auth = new FakeAuth();
        var vm = new ToolsViewModel(auth, new FakeSystem());
        vm.ShowConnectAction = () => Task.FromResult(true);

        await vm.ConnectCommand.ExecuteAsync(null);

        Assert.Equal(1, auth.MarkConnectedCalls);
    }
}
