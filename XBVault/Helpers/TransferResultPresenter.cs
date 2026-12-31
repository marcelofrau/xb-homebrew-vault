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
        if (result.Cancelled)
        {
            var cancelledFallback = direction == TransferDirection.Upload
                ? Loc.T("TransferResult.UploadCancelled")
                : Loc.T("TransferResult.DownloadCancelled");
            return new(ToolbarStatusSeverity.None, result.StatusMessage ?? cancelledFallback, []);
        }

        if (result.IsEmptyResult)
            return new(ToolbarStatusSeverity.Info, result.StatusMessage ?? string.Empty, []);

        if (result.Success)
        {
            IReadOnlyList<SftpEntry> entries = direction == TransferDirection.Upload
                ? result.NewEntries
                : [];
            return new(ToolbarStatusSeverity.Success, result.StatusMessage ?? string.Empty, entries);
        }

        var failedFallback = direction == TransferDirection.Upload
            ? Loc.T("TransferResult.UploadFailed")
            : Loc.T("TransferResult.DownloadFailed");
        return new(ToolbarStatusSeverity.Error, result.StatusMessage ?? failedFallback, []);
    }
}
