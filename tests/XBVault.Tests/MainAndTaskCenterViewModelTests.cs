using Avalonia.Threading;
using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

[Collection("GlobalSettings")]
public class MainAndTaskCenterViewModelTests
{
    private sealed class FakeAuth : IXboxAuthService
    {
        public bool IsConfigured { get; set; }
        public bool IsConnected { get; set; }
        public int MarkConnectedCalls { get; private set; }
        public int DisconnectCalls { get; private set; }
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
        public string? GetDevPortalUrl() => null;
        public void MarkConnected() => MarkConnectedCalls++;
        public void Disconnect()
        {
            DisconnectCalls++;
            IsConfigured = false;
            IsConnected = false;
        }
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(IsConnected);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
            => Task.FromResult(new ConnectionTestResult(true, 200, null));
        public void Dispose() { }
    }

    private sealed class InlineTaskService : BackgroundTaskService
    {
        protected override void PostToUi(Action action) => action();
        protected override DispatcherTimer? CreateElapsedTimer() => null;
    }

    [Fact]
    public void MainViewModel_TabSwitchingAndBoundsGuard()
    {
        var vm = new MainViewModel(new FakeAuth());
        var switched = new List<int>();
        vm.OnTabChanged = switched.Add;

        Assert.True(vm.IsBrowseActive);

        vm.ActiveViewIndex = 4;
        Assert.Equal(4, vm.SelectedTab);
        Assert.True(vm.IsInspectorActive);
        Assert.False(vm.IsBrowseActive);
        Assert.Equal([4], switched);

        // Out-of-bounds indices are ignored
        vm.ActiveViewIndex = -1;
        vm.ActiveViewIndex = 99;
        Assert.Equal(4, vm.SelectedTab);
    }

    [Fact]
    public async Task MainViewModel_ConnectDisconnectAndExceptionRecovery()
    {
        var conn = SettingsService.Current.XboxConnection;
        var origAddress = conn.Address;
        var origUser = conn.Username;
        var origPass = conn.EncryptedPassword;
        try
        {
            conn.Address = "192.168.0.1";
            conn.Username = "xbox";
            conn.EncryptedPassword = CryptoService.Obfuscate("pass");

            var auth = new FakeAuth { IsConfigured = true };
            var vm = new MainViewModel(auth);

            var aboutOpened = false;
            vm.ShowAboutAction = () => aboutOpened = true;
            vm.OpenAboutCommand.Execute(null);
            Assert.True(aboutOpened);

            // Connect succeeds
            vm.ShowConnectAction = () => Task.FromResult(true);
            await vm.ConnectCommand.ExecuteAsync(null);
            Assert.True(vm.IsXboxConnected);
            Assert.False(vm.IsConnecting);
            Assert.Equal("Connected", vm.ConnectionStatusText);
            Assert.Equal(1, auth.MarkConnectedCalls);

            // Disconnect clears state
            vm.DisconnectCommand.Execute(null);
            Assert.Equal(1, auth.DisconnectCalls);
            Assert.False(vm.IsXboxConnected);

            // ConnectionChanged event updates status
            auth.RaiseConnectionChanged(true);
            Assert.True(vm.IsXboxConnected);
            Assert.Equal("Connected", vm.ConnectionStatusText);
            auth.RaiseConnectionChanged(false);
            Assert.False(vm.IsXboxConnected);
            Assert.Equal("Disconnected", vm.ConnectionStatusText);

            // Regression: exception in ShowConnectAction must still clear IsConnecting via finally
            vm.ShowConnectAction = () => Task.FromException<bool>(new InvalidOperationException("dialog crashed"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => vm.ConnectCommand.ExecuteAsync(null));
            Assert.False(vm.IsConnecting);
            Assert.True(vm.CanConnect);
        }
        finally
        {
            conn.Address = origAddress;
            conn.Username = origUser;
            conn.EncryptedPassword = origPass;
        }
    }

    [Fact]
    public async Task TaskCenterViewModel_TracksActiveCountToggleCancelAndRunNow()
    {
        var svc = new InlineTaskService();
        svc.Start();
        var vm = new TaskCenterViewModel(svc);

        Assert.False(vm.IsOpen);
        vm.ToggleCommand.Execute(null);
        Assert.True(vm.IsOpen);
        vm.ToggleCommand.Execute(null);
        Assert.False(vm.IsOpen);

        Assert.Equal(0, vm.ActiveCount);

        // RunNow returns false when JobKey is missing
        var adhoc = new BackgroundTask("ad-hoc", BackgroundTaskKind.OneShot, canCancel: false, jobKey: null, marshal: a => a());
        Assert.False(vm.RunNow(adhoc));

        // Scheduled job can be triggered via RunNow
        var jobRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        svc.RegisterJob("test-job", () => TimeSpan.FromHours(1), (_, _) =>
        {
            jobRan.TrySetResult();
            return Task.CompletedTask;
        });
        var scheduled = Assert.Single(vm.Scheduled);
        Assert.True(vm.RunNow(scheduled));
        await jobRan.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var settleDeadline = DateTime.UtcNow.AddSeconds(5);
        while (vm.ActiveCount > 0 && DateTime.UtcNow < settleDeadline)
            await Task.Delay(10);
        Assert.Equal(0, vm.ActiveCount);

        // Running task updates ActiveCount and Cancel cancels it
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bgTask = svc.RunAsync("Long Task", async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, vm.ActiveCount);

        var active = Assert.Single(vm.Running);
        vm.Cancel(active);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!bgTask.IsFinished && DateTime.UtcNow < deadline)
            await Task.Delay(15);
        Assert.True(bgTask.IsFinished);
        Assert.Equal(0, vm.ActiveCount);
        svc.Stop();
    }
}
