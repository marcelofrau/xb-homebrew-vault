using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class InspectorViewModelTests : IDisposable
{
    private readonly string _dir;

    public InspectorViewModelTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-inspector-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private sealed class FakeAuth : IXboxAuthService
    {
        public bool IsConfigured => true;
        public bool IsConnected { get; set; }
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
        public void MarkConnected() { }
        public void Disconnect() { }
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(IsConnected);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
            => Task.FromResult(new ConnectionTestResult(true, 200, null));
        public void Dispose() { }
    }

    private static InspectorViewModel CreateVm(FakeAuth? auth = null, double initialFontSize = 11)
        => new(auth ?? new FakeAuth(), new XrayAgentService(), initialFontSize, persistSettings: false);

    [Theory]
    [InlineData(double.NaN, 11)]
    [InlineData(0, 11)]
    [InlineData(-4, 11)]
    [InlineData(8, 10)]
    [InlineData(10, 10)]
    [InlineData(16, 16)]
    [InlineData(24, 24)]
    [InlineData(40, 24)]
    public void ClampConsoleFontSize_EnforcesBounds(double input, double expected)
    {
        Assert.Equal(expected, InspectorViewModel.ClampConsoleFontSize(input));
    }

    [Fact]
    public void FontSizeCommands_RespectBoundsAndCanExecute()
    {
        var vm = CreateVm(initialFontSize: 23);
        Assert.True(vm.IncreaseConsoleFontSizeCommand.CanExecute(null));
        vm.IncreaseConsoleFontSizeCommand.Execute(null);
        Assert.Equal(24, vm.ConsoleFontSize);
        Assert.False(vm.IncreaseConsoleFontSizeCommand.CanExecute(null));

        vm.ConsoleFontSize = 11;
        Assert.True(vm.DecreaseConsoleFontSizeCommand.CanExecute(null));
        vm.DecreaseConsoleFontSizeCommand.Execute(null);
        Assert.Equal(10, vm.ConsoleFontSize);
        Assert.False(vm.DecreaseConsoleFontSizeCommand.CanExecute(null));
    }

    [Fact]
    public void FilterText_MarksMatchingConsoleEntriesAndRaisesFilterChanged()
    {
        var vm = CreateVm();
        vm.ConsoleEntries.Add(new InspectorConsoleEntry { Text = "[INFO] Boot complete" });
        vm.ConsoleEntries.Add(new InspectorConsoleEntry { Text = "[ERROR] Failed to open rom" });
        vm.ConsoleEntries.Add(new InspectorConsoleEntry { Text = "[ERROR] Timeout reading file" });

        var filterEvents = 0;
        vm.FilterChanged += () => filterEvents++;

        vm.ToggleFilterCommand.Execute(null);
        Assert.True(vm.IsFilterVisible);

        vm.FilterText = "error";
        Assert.Equal(2, vm.FilterMatchCount);
        Assert.Equal("2 matches", vm.FilterMatchText);
        Assert.False(vm.ConsoleEntries[0].IsMatch);
        Assert.True(vm.ConsoleEntries[1].IsMatch);
        Assert.True(vm.ConsoleEntries[2].IsMatch);
        Assert.Equal(1, filterEvents);

        vm.CloseFilterCommand.Execute(null);
        Assert.False(vm.IsFilterVisible);

        vm.FilterText = "";
        Assert.Equal(0, vm.FilterMatchCount);
        Assert.Equal("", vm.FilterMatchText);
        Assert.All(vm.ConsoleEntries, e => Assert.False(e.IsMatch));
    }

    [Fact]
    public async Task LocalReplCommands_HandleHelpClearUnknownAndDisconnectedSend()
    {
        var vm = CreateVm();

        vm.ReplInput = ":help";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal("", vm.ReplInput);
        Assert.Contains(vm.ConsoleEntries, e => e.Text.Contains("INSPECTOR REPL HELP"));

        vm.ReplInput = ":clear";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Empty(vm.ConsoleEntries);

        vm.ReplInput = ":doesnotexist";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Contains(vm.ConsoleEntries, e => e.Text.Contains("Unknown local command"));

        // Non-colon input without connected agent logs a warning
        vm.ReplInput = "print(1 + 1)";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Contains(vm.ConsoleEntries, e => e.Text.Contains("No connected agent"));
    }

    [Fact]
    public async Task SaveConsoleCommand_WritesEntriesToChosenFile()
    {
        var vm = CreateVm();
        vm.ConsoleEntries.Add(new InspectorConsoleEntry { Text = "line one" });
        vm.ConsoleEntries.Add(new InspectorConsoleEntry { Text = "line two" });

        var outPath = Path.Combine(_dir, "console.txt");
        vm.ShowSaveFileDialogAsync = _ => Task.FromResult<string?>(outPath);

        await vm.SaveConsoleCommand.ExecuteAsync(null);

        Assert.True(File.Exists(outPath));
        var saved = await File.ReadAllLinesAsync(outPath);
        Assert.Equal(["line one", "line two"], saved);
    }

    [Fact]
    public void ConnectionAndOverrideAddress_DriveVisibilityAndResetOnDisconnect()
    {
        var auth = new FakeAuth { IsConnected = false };
        var vm = CreateVm(auth);

        Assert.True(vm.ShowDisconnected);
        Assert.False(vm.ShowContent);

        vm.OverrideAddress = "10.0.0.5";
        Assert.True(vm.HasOverride);
        Assert.False(vm.ShowDisconnected);
        Assert.True(vm.ShowContent);
        Assert.True(vm.ShowNoSessionsFound);

        vm.OverrideAddress = null;
        auth.RaiseConnectionChanged(true);
        vm.ScannedSessions.Add(new XrayAgentInfo { AppName = "TestApp", Port = 9000 });
        vm.HasSessions = true;
        Assert.True(vm.ShowSessions);

        auth.RaiseConnectionChanged(false);
        Assert.False(vm.HasSessions);
        Assert.Empty(vm.ScannedSessions);
        Assert.Null(vm.ScannedHost);
    }
}
