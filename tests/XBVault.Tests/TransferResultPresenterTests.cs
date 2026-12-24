using XBVault.Helpers;
using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class TransferResultPresenterTests
{
    [Fact]
    public void Present_UploadSuccess_ReturnsSuccessAndNewEntries()
    {
        var added = new SftpEntry { Name = "rom.iso", FullPath = @"D:\rom.iso" };
        var result = new TransferResult
        {
            Success = true,
            StatusMessage = "Uploaded 1 file",
            NewEntries = [added]
        };

        var presentation = TransferResultPresenter.Present(result, TransferDirection.Upload);

        Assert.Equal(ToolbarStatusSeverity.Success, presentation.Severity);
        Assert.Equal("Uploaded 1 file", presentation.Message);
        Assert.Same(added, Assert.Single(presentation.EntriesToInsert));
    }

    [Fact]
    public void Present_DownloadSuccess_DoesNotInsertEntries()
    {
        var result = TransferResult.OkDownload("save.bin", 1);

        var presentation = TransferResultPresenter.Present(result, TransferDirection.Download);

        Assert.Equal(ToolbarStatusSeverity.Success, presentation.Severity);
        Assert.Empty(presentation.EntriesToInsert);
    }

    [Theory]
    [InlineData(TransferDirection.Upload, "Upload cancelled")]
    [InlineData(TransferDirection.Download, "Download cancelled")]
    public void Present_Cancelled_UsesDirectionFallbackWhenMessageMissing(TransferDirection direction, string expected)
    {
        var result = new TransferResult { Cancelled = true };

        var presentation = TransferResultPresenter.Present(result, direction);

        Assert.Equal(ToolbarStatusSeverity.None, presentation.Severity);
        Assert.Equal(expected, presentation.Message);
        Assert.Empty(presentation.EntriesToInsert);
    }

    [Fact]
    public void Present_EmptyResult_ReturnsInfoSeverity()
    {
        var result = new TransferResult
        {
            IsEmptyResult = true,
            StatusMessage = "Nothing to transfer"
        };

        var presentation = TransferResultPresenter.Present(result, TransferDirection.Upload);

        Assert.Equal(ToolbarStatusSeverity.Info, presentation.Severity);
        Assert.Equal("Nothing to transfer", presentation.Message);
    }

    [Theory]
    [InlineData(TransferDirection.Upload, "Upload failed")]
    [InlineData(TransferDirection.Download, "Download failed")]
    public void Present_Failure_UsesDirectionFallbackWhenMessageMissing(TransferDirection direction, string expected)
    {
        var result = new TransferResult { Success = false };

        var presentation = TransferResultPresenter.Present(result, direction);

        Assert.Equal(ToolbarStatusSeverity.Error, presentation.Severity);
        Assert.Equal(expected, presentation.Message);
    }
}
