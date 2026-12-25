using System.Collections.ObjectModel;
using XBVault.Helpers;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class LogsViewModelAndTaskExtensionsTests
{
    private static ObservableCollection<LogEntry> SampleLogs(params string[] messages)
    {
        var list = new ObservableCollection<LogEntry>();
        foreach (var msg in messages)
            list.Add(new LogEntry { Level = LogLevel.Info, Message = msg, Timestamp = DateTime.UtcNow });
        return list;
    }

    [Theory]
    [InlineData(double.NaN, 15)]
    [InlineData(0, 15)]
    [InlineData(-5, 15)]
    [InlineData(8, 11)]
    [InlineData(11, 11)]
    [InlineData(18, 18)]
    [InlineData(24, 24)]
    [InlineData(99, 24)]
    public void LogsViewModel_ClampLogFontSize_EnforcesBounds(double input, double expected)
    {
        Assert.Equal(expected, LogsViewModel.ClampLogFontSize(input));
    }

    [Fact]
    public void LogsViewModel_FilterWithContextLines_MergesOverlappingRangesAndCountsMatches()
    {
        var entries = SampleLogs(
            "line 0",
            "line 1",
            "ERROR alpha",
            "line 3",
            "ERROR beta",
            "line 5",
            "line 6",
            "line 7");

        var vm = new LogsViewModel(entries, initialFontSize: 15, persistSettings: false)
        {
            FilterLinesAbove = 1,
            FilterLinesBelow = 1,
            FilterText = "error"
        };

        Assert.Equal(2, vm.FilterMatchCount);
        Assert.Equal("2 matches", vm.FilterMatchText);
        // Expected merged slice: indices 1..5 (5 items)
        Assert.Equal(
            ["line 1", "ERROR alpha", "line 3", "ERROR beta", "line 5"],
            vm.FilteredLogs.Select(f => f.Entry.Message));
        Assert.Equal(
            [false, true, false, true, false],
            vm.FilteredLogs.Select(f => f.IsMatch));

        // Clearing filter shows all entries with IsMatch=false and empty FilterMatchText
        vm.FilterText = "";
        Assert.Equal(8, vm.FilteredLogs.Count);
        Assert.All(vm.FilteredLogs, f => Assert.False(f.IsMatch));
        Assert.Equal("", vm.FilterMatchText);
    }

    [Fact]
    public void LogsViewModel_ContextLineCommands_RespectZeroToTenBounds()
    {
        var vm = new LogsViewModel(SampleLogs(), persistSettings: false);

        for (var i = 0; i < 20; i++) vm.IncrementFilterLinesAboveCommand.Execute(null);
        Assert.Equal(10, vm.FilterLinesAbove);

        for (var i = 0; i < 20; i++) vm.DecrementFilterLinesAboveCommand.Execute(null);
        Assert.Equal(0, vm.FilterLinesAbove);

        for (var i = 0; i < 20; i++) vm.IncrementFilterLinesBelowCommand.Execute(null);
        Assert.Equal(10, vm.FilterLinesBelow);

        for (var i = 0; i < 20; i++) vm.DecrementFilterLinesBelowCommand.Execute(null);
        Assert.Equal(0, vm.FilterLinesBelow);
    }

    [Fact]
    public void LogsViewModel_FontSizeCommands_RespectBoundsAndCanExecute()
    {
        var vm = new LogsViewModel(SampleLogs(), initialFontSize: 23, persistSettings: false);

        Assert.True(vm.IncreaseLogFontSizeCommand.CanExecute(null));
        vm.IncreaseLogFontSizeCommand.Execute(null);
        Assert.Equal(24, vm.LogFontSize);
        Assert.False(vm.IncreaseLogFontSizeCommand.CanExecute(null));

        vm.LogFontSize = 12;
        Assert.True(vm.DecreaseLogFontSizeCommand.CanExecute(null));
        vm.DecreaseLogFontSizeCommand.Execute(null);
        Assert.Equal(11, vm.LogFontSize);
        Assert.False(vm.DecreaseLogFontSizeCommand.CanExecute(null));
    }

    [Fact]
    public async Task TaskExtensions_FireAndForget_ObservesFaultedTaskAndHandlesNullAndCompleted()
    {
        ((Task)null!).FireAndForget("null-test");
        Task.CompletedTask.FireAndForget("ok-test");

        var tcs = new TaskCompletionSource();
        tcs.Task.FireAndForget("faulted-test");
        tcs.SetException(new InvalidOperationException("expected test exception"));

        // Allow continuation to observe exception without propagating
        await Task.Delay(50);
        Assert.True(tcs.Task.IsFaulted);
    }
}
