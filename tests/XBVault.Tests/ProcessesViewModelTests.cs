using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class ProcessesViewModelTests
{
    private sealed class FakeProcessService : IXboxProcessService
    {
        public string? ProcessesJson { get; set; }
        public bool KillResult { get; set; } = true;
        public bool ThrowOnKill { get; set; }
        public List<int> KilledPids { get; } = [];

        public Task<string?> GetRunningTitleAsync() => Task.FromResult<string?>(null);
        public Task<string?> GetProcessesAsync() => Task.FromResult(ProcessesJson);

        public Task<bool> KillProcessAsync(int pid)
        {
            KilledPids.Add(pid);
            if (ThrowOnKill) throw new HttpRequestException("connection lost");
            return Task.FromResult(KillResult);
        }
    }

    private const string SampleJson = """
        {
          "Processes": [
            { "ProcessId": 300, "ImageName": "RetroArch.exe", "MemoryUsage": 500000, "CpuUsage": 12.5, "UserName": "UserMgr0" },
            { "ProcessId": 100, "ImageName": "Alpha.exe",     "MemoryUsage": 100000, "CpuUsage": 50.0, "UserName": "SYSTEM" },
            { "ProcessId": 200, "ImageName": "ScummVM.exe",   "MemoryUsage": 900000, "CpuUsage": 2.0,  "UserName": "DevUser" }
          ]
        }
        """;

    [Fact]
    public async Task Refresh_PopulatesSortedByImageName_AndHandlesErrors()
    {
        var svc = new FakeProcessService { ProcessesJson = null };
        var vm = new ProcessesViewModel(svc);

        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Failed to get process list", vm.StatusMessage);
        Assert.Empty(vm.Processes);

        svc.ProcessesJson = SampleJson;
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Null(vm.StatusMessage);
        Assert.NotNull(vm.LastUpdated);
        Assert.Equal(["Alpha.exe", "RetroArch.exe", "ScummVM.exe"], vm.Processes.Select(p => p.ImageName));
    }

    [Fact]
    public async Task FilterText_MatchesImageNameAndProcessId()
    {
        var vm = new ProcessesViewModel(new FakeProcessService { ProcessesJson = SampleJson });
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.FilterText = "scumm";
        Assert.Single(vm.Processes, p => p.ProcessId == 200);

        vm.FilterText = "300";
        Assert.Single(vm.Processes, p => p.ImageName == "RetroArch.exe");

        vm.FilterText = "";
        Assert.Equal(3, vm.Processes.Count);
    }

    [Fact]
    public async Task SortBy_TogglesDirectionAndUpdatesSortIndicators()
    {
        var vm = new ProcessesViewModel(new FakeProcessService { ProcessesJson = SampleJson });
        await vm.RefreshCommand.ExecuteAsync(null);

        // Default is ImageName ascending
        Assert.Equal(" ▲", vm.SortImageNameIndicator);
        Assert.Equal("", vm.SortPidIndicator);

        // Clicking same column toggles to descending
        vm.SortByCommand.Execute(nameof(ProcessSortColumn.ImageName));
        Assert.Equal(" ▼", vm.SortImageNameIndicator);
        Assert.Equal(["ScummVM.exe", "RetroArch.exe", "Alpha.exe"], vm.Processes.Select(p => p.ImageName));

        // Clicking ProcessId switches column ascending
        vm.SortByCommand.Execute(nameof(ProcessSortColumn.ProcessId));
        Assert.Equal(" ▲", vm.SortPidIndicator);
        Assert.Equal("", vm.SortImageNameIndicator);
        Assert.Equal([100, 200, 300], vm.Processes.Select(p => p.ProcessId));

        // Sort by CPU descending
        vm.SortByCommand.Execute(nameof(ProcessSortColumn.CpuUsage));
        vm.SortByCommand.Execute(nameof(ProcessSortColumn.CpuUsage));
        Assert.Equal(" ▼", vm.SortCpuIndicator);
        Assert.Equal([100, 300, 200], vm.Processes.Select(p => p.ProcessId));

        // Sort by MemoryUsage descending
        vm.SortByCommand.Execute(nameof(ProcessSortColumn.MemoryUsage));
        vm.SortByCommand.Execute(nameof(ProcessSortColumn.MemoryUsage));
        Assert.Equal(" ▼", vm.SortMemoryIndicator);
        Assert.Equal([200, 300, 100], vm.Processes.Select(p => p.ProcessId));

        // Sort by UserName ascending
        vm.SortByCommand.Execute(nameof(ProcessSortColumn.UserName));
        Assert.Equal(" ▲", vm.SortUserIndicator);
        Assert.Equal(["DevUser", "SYSTEM", "UserMgr0"], vm.Processes.Select(p => p.UserName));
    }

    [Fact]
    public async Task KillSelected_RemovesProcessOnSuccess_AndHandlesFailureAndException()
    {
        var svc = new FakeProcessService { ProcessesJson = SampleJson };
        var vm = new ProcessesViewModel(svc);
        await vm.RefreshCommand.ExecuteAsync(null);

        var target = vm.Processes.First(p => p.ProcessId == 200);
        vm.SelectedProcess = target;
        Assert.True(vm.IsProcessSelected);

        await vm.KillSelectedCommand.ExecuteAsync(null);
        Assert.Single(svc.KilledPids, 200);
        Assert.Null(vm.SelectedProcess);
        Assert.Equal("Killed: ScummVM.exe", vm.StatusMessage);
        Assert.DoesNotContain(vm.Processes, p => p.ProcessId == 200);

        // Failed kill keeps process in list
        svc.KillResult = false;
        vm.SelectedProcess = vm.Processes.First(p => p.ProcessId == 100);
        await vm.KillSelectedCommand.ExecuteAsync(null);
        Assert.Equal("Failed to kill: Alpha.exe", vm.StatusMessage);
        Assert.Contains(vm.Processes, p => p.ProcessId == 100);

        // Exception reports error cleanly
        svc.ThrowOnKill = true;
        await vm.KillSelectedCommand.ExecuteAsync(null);
        Assert.Equal("Error killing Alpha.exe", vm.StatusMessage);
    }
}
