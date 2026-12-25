using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class CrashDataViewModelTests
{
    private sealed class FakeAuth : IXboxAuthService
    {
        public bool IsConfigured => true;
        public bool IsConnected { get; set; } = true;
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
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(IsConnected);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
            => Task.FromResult(new ConnectionTestResult(true, 200, null));
        public void Dispose() { }
    }

    private sealed class FakeSystem : IXboxSystemService
    {
        public string? CrashControlJson { get; set; }
        public string? CrashDumpsJson { get; set; }
        public bool SetCrashControlResult { get; set; } = true;
        public bool ThrowOnSetCrashControl { get; set; }
        public Func<string, bool> DeleteHandler { get; set; } = _ => true;
        public List<string> DeletedFiles { get; } = [];
        public List<bool> SetControlCalls { get; } = [];

        public Task<byte[]?> CaptureScreenshotAsync(CancellationToken ct = default) => Task.FromResult<byte[]?>(null);
        public Task<string?> GetSystemInfoAsync() => Task.FromResult<string?>(null);
        public Task<ConsoleInfo?> GetConsoleInfoAsync() => Task.FromResult<ConsoleInfo?>(null);
        public Task<string?> GetMachineNameAsync() => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<XboxSetting>> GetXboxSettingsAsync() => Task.FromResult<IReadOnlyList<XboxSetting>>([]);
        public Task<string?> GetCrashDumpsAsync() => Task.FromResult(CrashDumpsJson);
        public Task<string?> GetCrashControlAsync() => Task.FromResult(CrashControlJson);
        public Task<bool> RestartXboxAsync() => Task.FromResult(true);
        public Task<bool> ShutdownXboxAsync() => Task.FromResult(true);

        public Task<bool> SetCrashControlAsync(bool enabled)
        {
            SetControlCalls.Add(enabled);
            if (ThrowOnSetCrashControl) throw new HttpRequestException("boom");
            return Task.FromResult(SetCrashControlResult);
        }

        public Task<bool> DeleteCrashDumpAsync(string filename)
        {
            DeletedFiles.Add(filename);
            return Task.FromResult(DeleteHandler(filename));
        }
    }

    [Fact]
    public async Task Refresh_LoadsControlAndSortsDumpsNewestFirst()
    {
        var sys = new FakeSystem
        {
            CrashControlJson = """{"CrashDumpEnabled":true}""",
            CrashDumpsJson = """
                {
                  "CrashDumps": [
                    { "FileName": "old.dmp", "CreatedAt": "2026-01-01T10:00:00Z", "FileSize": 1024 },
                    { "FileName": "new.dmp", "CreatedAt": "2026-12-25T10:00:00Z", "FileSize": 2048 }
                  ]
                }
                """
        };
        var vm = new CrashDataViewModel(new FakeAuth(), sys);

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.True(vm.CrashDumpEnabled);
        Assert.True(vm.HasCrashDumps);
        Assert.Null(vm.StatusMessage);
        Assert.Equal(["new.dmp", "old.dmp"], vm.CrashDumps.Select(d => d.FileName));
    }

    [Fact]
    public async Task Refresh_NullOrEmptyDumps_SetsInformativeStatus()
    {
        var sys = new FakeSystem { CrashControlJson = "{bad json", CrashDumpsJson = null };
        var vm = new CrashDataViewModel(new FakeAuth(), sys);

        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.False(vm.CrashDumpEnabled);
        Assert.False(vm.HasCrashDumps);
        Assert.Contains("Failed to get crash dumps", vm.StatusMessage);

        sys.CrashDumpsJson = """{"CrashDumps":[]}""";
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("No crash dumps found", vm.StatusMessage);
    }

    [Fact]
    public void SelectedCrashDump_NotifiesIsCrashDumpSelected()
    {
        var vm = new CrashDataViewModel(new FakeAuth(), new FakeSystem());
        var changedProps = new List<string?>();
        vm.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        Assert.False(vm.IsCrashDumpSelected);
        vm.SelectedCrashDump = new CrashDumpInfo { FileName = "a.dmp" };

        Assert.True(vm.IsCrashDumpSelected);
        Assert.Contains(nameof(CrashDataViewModel.IsCrashDumpSelected), changedProps);
    }

    [Fact]
    public async Task ToggleCrashDump_HandlesSuccessFailureAndException()
    {
        var sys = new FakeSystem { SetCrashControlResult = true };
        var vm = new CrashDataViewModel(new FakeAuth(), sys);

        await vm.ToggleCrashDumpCommand.ExecuteAsync(null);
        Assert.True(vm.CrashDumpEnabled);
        Assert.Equal("Crash dumps enabled", vm.StatusMessage);
        Assert.Equal([true], sys.SetControlCalls);

        sys.SetCrashControlResult = false;
        await vm.ToggleCrashDumpCommand.ExecuteAsync(null);
        Assert.True(vm.CrashDumpEnabled); // unchanged on failure
        Assert.Equal("Failed to toggle crash dump setting", vm.StatusMessage);

        sys.ThrowOnSetCrashControl = true;
        await vm.ToggleCrashDumpCommand.ExecuteAsync(null);
        Assert.Equal("Error toggling crash dump setting", vm.StatusMessage);
    }

    [Fact]
    public async Task DeleteSelectedAndDeleteAll_UpdatesCollectionAndStatus()
    {
        var sys = new FakeSystem();
        var vm = new CrashDataViewModel(new FakeAuth(), sys);
        var d1 = new CrashDumpInfo { FileName = "one.dmp" };
        var d2 = new CrashDumpInfo { FileName = "two.dmp" };
        var d3 = new CrashDumpInfo { FileName = "locked.dmp" };
        vm.CrashDumps.Add(d1);
        vm.CrashDumps.Add(d2);
        vm.CrashDumps.Add(d3);

        vm.SelectedCrashDump = d1;
        await vm.DeleteSelectedCommand.ExecuteAsync(null);
        Assert.Null(vm.SelectedCrashDump);
        Assert.Equal("Deleted: one.dmp", vm.StatusMessage);
        Assert.DoesNotContain(d1, vm.CrashDumps);

        sys.DeleteHandler = name => name != "locked.dmp";
        await vm.DeleteAllCommand.ExecuteAsync(null);
        Assert.Single(vm.CrashDumps, d3);
        Assert.Equal("Deleted 1 crash dump(s)", vm.StatusMessage);
    }
}
