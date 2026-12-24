#nullable enable
using System.Collections.Generic;
using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Helpers;

public enum TransferDirection { Upload, Download }

public readonly record struct TransferStatusPresentation(
    ToolbarStatusSeverity Severity,
    string Message,
    IReadOnlyList<SftpEntry> EntriesToInsert);

/// <summary>
/// Maps a <see cref="TransferResult"/> to toolbar severity, user message, and
/// any newly created entries that should be inserted into the current listing.
/// </summary>
public static class TransferResultPresenter
{
    public static TransferStatusPresentation Present(TransferResult result, TransferDirection direction)
    {
        var label = direction == TransferDirection.Upload ? "Upload" : "Download";

        if (result.Cancelled)
            return new(ToolbarStatusSeverity.None, result.StatusMessage ?? $"{label} cancelled", []);

        if (result.IsEmptyResult)
            return new(ToolbarStatusSeverity.Info, result.StatusMessage ?? string.Empty, []);

        if (result.Success)
        {
            IReadOnlyList<SftpEntry> entries = direction == TransferDirection.Upload
                ? result.NewEntries
                : [];
            return new(ToolbarStatusSeverity.Success, result.StatusMessage ?? string.Empty, entries);
        }

        return new(ToolbarStatusSeverity.Error, result.StatusMessage ?? $"{label} failed", []);
    }
}
