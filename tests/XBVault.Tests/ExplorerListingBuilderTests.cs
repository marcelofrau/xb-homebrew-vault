using System.Collections.ObjectModel;
using XBVault.Helpers;
using XBVault.Models;

namespace XBVault.Tests;

public class ExplorerListingBuilderTests
{
    [Fact]
    public void BuildDirectoryEntries_Subfolder_PrependsParentDirectoryEntry()
    {
        var entries = new List<SftpEntry> { new() { Name = "file.txt", FullPath = @"D:\Apps\file.txt" } };
        var roots = new List<SftpEntry> { new() { Name = "D:", FullPath = @"D:\", IsDirectory = true } };

        var built = ExplorerListingBuilder.BuildDirectoryEntries(@"D:\Apps", entries, roots);

        Assert.Equal(2, built.Count);
        Assert.Equal("..", built[0].Name);
        Assert.Equal(@"D:\", built[0].FullPath);
        Assert.True(built[0].IsPlaceholder);
        Assert.Equal("file.txt", built[1].Name);
    }

    [Fact]
    public void BuildDirectoryEntries_DriveRoot_PrependsBackToDriveListEntry()
    {
        var entries = new List<SftpEntry> { new() { Name = "Apps", FullPath = @"D:\Apps", IsDirectory = true } };
        var roots = new List<SftpEntry> { new() { Name = "D:", FullPath = @"D:\", IsDirectory = true } };

        var built = ExplorerListingBuilder.BuildDirectoryEntries(@"D:\", entries, roots);

        Assert.Equal(2, built.Count);
        Assert.Equal("..", built[0].Name);
        Assert.Equal(string.Empty, built[0].FullPath);
        Assert.True(built[0].IsPlaceholder);
    }

    [Fact]
    public void ApplyExpandedChildren_FiltersToDirectoriesAndMarksLastChild()
    {
        var parent = new SftpEntry { Name = "D:", FullPath = @"D:\", IsDirectory = true, IsExpanded = true };
        var children = new List<SftpEntry>
        {
            new() { Name = "Alpha", FullPath = @"D:\Alpha", IsDirectory = true },
            new() { Name = "readme.txt", FullPath = @"D:\readme.txt", IsDirectory = false },
            new() { Name = "Beta", FullPath = @"D:\Beta", IsDirectory = true }
        };

        var folderCount = ExplorerListingBuilder.ApplyExpandedChildren(parent, children);

        Assert.Equal(2, folderCount);
        Assert.True(parent.IsExpanded);
        Assert.False(parent.Children[0].IsLastChild);
        Assert.True(parent.Children[1].IsLastChild);
    }

    [Fact]
    public void ApplyExpandedChildren_NoSubdirectories_CollapsesParent()
    {
        var parent = new SftpEntry { Name = "Empty", FullPath = @"D:\Empty", IsDirectory = true, IsExpanded = true };

        var folderCount = ExplorerListingBuilder.ApplyExpandedChildren(parent, [new SftpEntry { Name = "only.txt" }]);

        Assert.Equal(0, folderCount);
        Assert.False(parent.IsExpanded);
        Assert.Empty(parent.Children);
    }

    [Fact]
    public void InsertIntoListingAndTree_ReplacesDuplicateAndUpdatesLoadedTreeParent()
    {
        var parent = new SftpEntry { Name = "D:", FullPath = @"D:\", IsDirectory = true, HasLoaded = true };
        parent.Children.Add(new SftpEntry { Name = "", IsPlaceholder = true });
        var roots = new ObservableCollection<SftpEntry> { parent };
        var current = new List<SftpEntry>
        {
            new() { Name = "..", IsDirectory = true, IsPlaceholder = true },
            new() { Name = "Saves", FullPath = @"D:\Saves", IsDirectory = true, Size = 0 }
        };
        var updated = new SftpEntry { Name = "Saves", FullPath = @"D:\Saves", IsDirectory = true, Size = 42 };

        ExplorerListingBuilder.InsertIntoListingAndTree(current, roots, @"D:\", updated);

        Assert.Equal(2, current.Count);
        Assert.Same(updated, current[1]);
        Assert.Same(updated, Assert.Single(parent.Children));
    }
}
