#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using XBVault.Models;

namespace XBVault.Helpers;

/// <summary>
/// Pure presentation logic for assembling File Explorer directory listings,
/// tree folder expansions, and in-place entry insertions without transport
/// or ViewModel dependencies.
/// </summary>
public static class ExplorerListingBuilder
{
    public static List<SftpEntry> BuildDirectoryEntries(
        string path,
        IReadOnlyList<SftpEntry> entries,
        IReadOnlyList<SftpEntry> treeRoots)
    {
        var result = new List<SftpEntry>(entries.Count + 1);
        var parentDir = FileSystemPathParser.GetParentPath(path);
        if (parentDir is not null)
        {
            result.Add(CreateParentEntry(parentDir));
        }
        else if (treeRoots.Any(r => string.Equals(r.FullPath, path, StringComparison.OrdinalIgnoreCase)))
        {
            result.Add(CreateParentEntry(string.Empty));
        }

        result.AddRange(entries);
        return result;
    }

    public static int ApplyExpandedChildren(SftpEntry target, IReadOnlyList<SftpEntry> children)
    {
        var folders = children.Where(c => c.IsDirectory).ToList();
        if (folders.Count == 0)
        {
            target.IsExpanded = false;
            return 0;
        }

        for (var i = 0; i < folders.Count; i++)
        {
            folders[i].IsLastChild = i >= folders.Count - 1;
            target.Children.Add(folders[i]);
        }

        return folders.Count;
    }

    public static SftpEntry CreateUnavailablePlaceholder() => new()
    {
        Name = "<unavailable>",
        FullPath = string.Empty,
        IsDirectory = false,
        IsPlaceholder = true,
        IsLastChild = true
    };

    public static void InsertIntoListingAndTree(
        IList<SftpEntry> currentEntries,
        ObservableCollection<SftpEntry> treeRoots,
        string currentPath,
        SftpEntry newEntry)
    {
        var existing = currentEntries.FirstOrDefault(e =>
            !e.IsPlaceholder && e.Name == newEntry.Name && e.IsDirectory == newEntry.IsDirectory);
        if (existing is not null)
            currentEntries.Remove(existing);

        FileSystemPathParser.InsertSorted(currentEntries, newEntry);

        if (!newEntry.IsDirectory) return;

        var parentNode = FileSystemPathParser.FindEntry(treeRoots, currentPath);
        if (parentNode is null || !parentNode.HasLoaded) return;

        var existingChild = parentNode.Children.FirstOrDefault(e =>
            !e.IsPlaceholder && e.Name == newEntry.Name && e.IsDirectory == newEntry.IsDirectory);
        if (existingChild is not null)
            parentNode.Children.Remove(existingChild);

        var placeholder = parentNode.Children.FirstOrDefault(e => e.IsPlaceholder);
        if (placeholder is not null)
            parentNode.Children.Remove(placeholder);

        FileSystemPathParser.InsertSorted(parentNode.Children, newEntry);
    }

    private static SftpEntry CreateParentEntry(string parentPath) => new()
    {
        Name = "..",
        FullPath = parentPath,
        IsDirectory = true,
        IsPlaceholder = true,
        IsLastChild = true
    };
}
