#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using XBVault.Models;

namespace XBVault.Services;

/// <summary>
/// Contract for Xbox Dev Portal filesystem operations used by app state
/// backup/restore and migration workflows.
/// </summary>
public interface IPortalAppFilesService
{
    Task<List<SftpEntry>> ListDirectoryAsync(string path);
    Task DownloadFolderAsZipAsync(SftpEntry folder, string destinationZipPath, IProgress<double>? progress = null);
    Task CreateFolderAsync(string folderPath, string folderName);
    Task UploadTreeAsync(string targetPath, string localFolder, IProgress<double>? progress = null);
}
