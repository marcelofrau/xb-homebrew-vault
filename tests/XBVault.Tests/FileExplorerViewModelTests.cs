using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class FileExplorerViewModelTests
{
    [Fact]
    public async Task ExpandFolder_RetriesAfterTransientListingFailure()
    {
        using var sftp = new FakeSftpService();
        using var auth = new XboxAuthService();
        using var portal = new PortalAppFilesService(auth, new XboxPackageService(auth));
        using var transfer = new SftpTransferService(sftp);
        using var vm = new FileExplorerViewModel(auth, sftp, transfer, portal);
        var parent = new SftpEntry { Name = "Parent", FullPath = @"D:\Parent", IsDirectory = true };
        vm.TreeRoots.Add(parent);

        sftp.ListDirectoryOverride = (_, _) => Task.FromException<List<SftpEntry>>(
            new IOException("Simulated interruption"));
        await vm.ExpandFolderCommand.ExecuteAsync(parent.FullPath);
        Assert.False(parent.HasLoaded);
        Assert.True(Assert.Single(parent.Children).IsPlaceholder);

        sftp.ListDirectoryOverride = null;
        sftp.SeedDir(@"D:\Parent\Child");
        await vm.ExpandFolderCommand.ExecuteAsync(parent.FullPath);
        Assert.True(parent.HasLoaded);
        Assert.Equal("Child", Assert.Single(parent.Children).Name);
    }

    [Fact]
    public async Task ExpandFolder_RepeatedExpansionSharesTheFirstLoadAndKeepsEmptyResult()
    {
        using var sftp = new FakeSftpService();
        using var auth = new XboxAuthService();
        using var portal = new PortalAppFilesService(auth, new XboxPackageService(auth));
        using var transfer = new SftpTransferService(sftp);
        using var vm = new FileExplorerViewModel(auth, sftp, transfer, portal);
        var folder = new SftpEntry { Name = "Empty", FullPath = @"D:\Empty", IsDirectory = true, IsExpanded = true };
        vm.TreeRoots.Add(folder);

        var response = new TaskCompletionSource<List<SftpEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestCount = 0;
        sftp.ListDirectoryOverride = (_, _) =>
        {
            requestCount++;
            return response.Task;
        };

        var first = vm.ExpandFolderCommand.ExecuteAsync(folder.FullPath);
        var repeated = vm.ExpandFolderCommand.ExecuteAsync(folder.FullPath);
        response.SetResult([]);
        await Task.WhenAll(first, repeated);
        await vm.ExpandFolderCommand.ExecuteAsync(folder.FullPath);

        Assert.Equal(1, requestCount);
        Assert.True(folder.HasLoaded);
        Assert.False(folder.IsExpanded);
        Assert.Empty(folder.Children);
    }

    [Fact]
    public async Task NavigateToPath_OlderFailureDoesNotReplaceNewNavigationState()
    {
        using var sftp = new FakeSftpService();
        using var auth = new XboxAuthService();
        using var portal = new PortalAppFilesService(auth, new XboxPackageService(auth));
        using var transfer = new SftpTransferService(sftp);
        using var vm = new FileExplorerViewModel(auth, sftp, transfer, portal);
        var firstResponse = new TaskCompletionSource<List<SftpEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondResponse = new TaskCompletionSource<List<SftpEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var latestResponse = new TaskCompletionSource<List<SftpEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var responses = new Queue<Task<List<SftpEntry>>>([firstResponse.Task, secondResponse.Task, latestResponse.Task]);
        sftp.ListDirectoryOverride = (_, _) => responses.Dequeue();

        var first = vm.NavigateToPathCommand.ExecuteAsync(@"D:\First");
        var second = vm.NavigateToPathCommand.ExecuteAsync(@"D:\Second");
        var latest = vm.NavigateToPathCommand.ExecuteAsync(@"D:\First");

        firstResponse.SetException(new IOException("Simulated late response from the old navigation"));
        await first;
        var navigatingAfterOldFailure = vm.IsNavigating;
        var statusAfterOldFailure = vm.StatusMessage;
        secondResponse.SetResult([new SftpEntry { Name = "old.txt" }]);
        await second;
        latestResponse.SetResult([new SftpEntry { Name = "current.txt" }]);
        await latest;

        Assert.True(navigatingAfterOldFailure);
        Assert.Equal(string.Empty, statusAfterOldFailure);
        Assert.Equal(@"D:\First", vm.CurrentPath);
        Assert.Equal("current.txt", Assert.Single(vm.CurrentEntries, e => !e.IsPlaceholder).Name);
        Assert.False(vm.IsNavigating);
    }

    [Fact]
    public async Task NavigateToPath_DriveListSupersedesAPendingFolder()
    {
        using var sftp = new FakeSftpService();
        using var auth = new XboxAuthService();
        using var portal = new PortalAppFilesService(auth, new XboxPackageService(auth));
        using var transfer = new SftpTransferService(sftp);
        using var vm = new FileExplorerViewModel(auth, sftp, transfer, portal);
        var drive = new SftpEntry { Name = "D:", FullPath = @"D:\", IsDirectory = true };
        vm.TreeRoots.Add(drive);
        var response = new TaskCompletionSource<List<SftpEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        sftp.ListDirectoryOverride = (_, _) => response.Task;

        var pending = vm.NavigateToPathCommand.ExecuteAsync(@"D:\Folder");
        await vm.NavigateToPathCommand.ExecuteAsync(string.Empty);
        response.SetResult([new SftpEntry { Name = "stale.txt" }]);
        await pending;

        Assert.Equal(string.Empty, vm.CurrentPath);
        Assert.Same(drive, Assert.Single(vm.CurrentEntries));
        Assert.False(vm.IsNavigating);
    }
}
