using System.Net;
using System.Reflection;
using System.Text;
using XBVault.Models;
using XBVault.Services;

namespace XBVault.Tests;

public class PortalAppFilesServiceTests : IDisposable
{
    private readonly string _dir;

    public PortalAppFilesServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "xbvault-portal-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private static XboxAuthService CreateAuth(StubHttpMessageHandler handler)
    {
        var auth = new XboxAuthService();
        auth.Configure("http://xbox.local:11443", "DevToolsUser", "pw");
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://xbox.local:11443") };
        var flag = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(XboxAuthService).GetField("_http", flag)!.SetValue(auth, http);
        typeof(XboxAuthService).GetField("_transferHttp", flag)!.SetValue(auth, http);
        return auth;
    }

    private sealed class FakePackages(List<InstalledPackage> packages) : IXboxPackageService
    {
        public Task<List<InstalledPackage>> GetInstalledPackagesAsync() => Task.FromResult(packages);
        public Task<bool> UninstallPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<(bool Success, string? ErrorMessage)> LaunchPackageAsync(string packageFullName, string packageRelativeId) => Task.FromResult((true, (string?)null));
        public Task<HashSet<string>> GetRunningPackageNamesAsync() => Task.FromResult(new HashSet<string>());
        public Task<bool> SuspendPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> TerminatePackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string filePath, IProgress<double>? progress = null) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string packagePath, string[] dependencies, IProgress<InstallProgressInfo>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    [Theory]
    [InlineData(@"UserFiles:\", true)]
    [InlineData(@"userfiles:\LocalAppData\pkg", true)]
    [InlineData(@"Q:\Users\UserMgr0", false)]
    [InlineData("", false)]
    public void IsPortalPath_RecognizesRootPrefix(string path, bool expected)
    {
        Assert.Equal(expected, PortalAppFilesService.IsPortalPath(path));
    }

    [Theory]
    [InlineData(@"UserFiles:\", false)]
    [InlineData(@"UserFiles:\DevelopmentFiles", false)]
    [InlineData(@"UserFiles:\LocalAppData", false)]
    [InlineData(@"UserFiles:\LocalAppData\MyPkg_1.0_x64__hash", true)]
    [InlineData(@"UserFiles:\LocalAppData\MyPkg_1.0_x64__hash\LocalState", true)]
    public void HasPackageContext_RequiresLocalAppDataWithPackage(string path, bool expected)
    {
        Assert.Equal(expected, PortalAppFilesService.HasPackageContext(path));
    }

    [Fact]
    public void BuildPackagePaths_FormatCanonicalPortalPaths()
    {
        Assert.Equal(@"UserFiles:\LocalAppData\MyApp_1.0_x64__hash",
            PortalAppFilesService.BuildPackageDataPath("MyApp_1.0_x64__hash"));
        Assert.Equal(@"UserFiles:\LocalAppData\MyApp_1.0_x64__hash\LocalState",
            PortalAppFilesService.BuildLocalStatePath("MyApp_1.0_x64__hash"));
    }

    [Fact]
    public async Task ListDirectoryAsync_Root_ReturnsKnownFoldersFromApi()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.PathAndQuery == "/api/filesystem/apps/knownfolders")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"KnownFolders":["DevelopmentFiles","LocalAppData","Pictures"]}""", Encoding.UTF8, "application/json")
                };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var portal = new PortalAppFilesService(CreateAuth(handler), new FakePackages([]));
        var entries = await portal.ListDirectoryAsync(PortalAppFilesService.RootPath);

        Assert.Equal(["DevelopmentFiles", "LocalAppData", "Pictures"], entries.Select(e => e.Name));
        Assert.All(entries, e => { Assert.True(e.IsDirectory); Assert.True(e.IsPortal); });
        Assert.False(entries[0].IsLastChild);
        Assert.True(entries[^1].IsLastChild);
    }

    [Fact]
    public async Task ListDirectoryAsync_Root_FallsBackWhenKnownFoldersEndpointFails()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var portal = new PortalAppFilesService(CreateAuth(handler), new FakePackages([]));

        var entries = await portal.ListDirectoryAsync(PortalAppFilesService.RootPath);

        Assert.Equal(["DevelopmentFiles", "LocalAppData"], entries.Select(e => e.Name));
    }

    [Fact]
    public async Task ListDirectoryAsync_LocalAppData_FiltersOutSystemPackagesAndSorts()
    {
        var pkgs = new List<InstalledPackage>
        {
            new() { Name = "Zeta", FullName = "Zeta_1.0_x64__h", DisplayName = "Zeta App", Origin = 3 },
            new() { Name = "SysApp", FullName = "System_1.0_x64__h", Origin = 2 },
            new() { Name = "Alpha", FullName = "Alpha_1.0_x64__h", DisplayName = "Alpha App", Origin = 5 },
            new() { Name = "NoFullName", FullName = "", Origin = 3 }
        };
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var portal = new PortalAppFilesService(CreateAuth(handler), new FakePackages(pkgs));

        var entries = await portal.ListDirectoryAsync(@"UserFiles:\LocalAppData");

        Assert.Equal(["Alpha_1.0_x64__h", "Zeta_1.0_x64__h"], entries.Select(e => e.Name));
        Assert.Equal("Alpha App", entries[0].ToolTip);
        Assert.True(entries[^1].IsLastChild);
    }

    [Fact]
    public async Task ListDirectoryAsync_PackageFolder_MapsDirectoriesFilesAndInvalidDateCreated()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.PathAndQuery.StartsWith("/api/filesystem/apps/files?"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {
                          "Items": [
                            { "Name": "saves", "Type": 16, "FileSize": 0, "DateCreated": 133800000000000000 },
                            { "Name": "config.ini", "Type": 32, "FileSize": 512, "DateCreated": 9223372036854775807 }
                          ]
                        }
                        """, Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var portal = new PortalAppFilesService(CreateAuth(handler), new FakePackages([]));
        var entries = await portal.ListDirectoryAsync(@"UserFiles:\LocalAppData\MyPkg\LocalState");

        Assert.Equal(2, entries.Count);
        Assert.True(entries[0].IsDirectory);
        Assert.Null(entries[0].Extension);
        Assert.True(entries[0].LastModified > DateTime.MinValue);

        Assert.False(entries[1].IsDirectory);
        Assert.Equal(512, entries[1].Size);
        Assert.Equal(".ini", entries[1].Extension);
        Assert.Equal(DateTime.MinValue, entries[1].LastModified);
        Assert.True(entries[1].IsLastChild);
    }

    [Fact]
    public async Task CreateFolderAsync_SendsExpectedQueryParams_AndRejectsRootAndHttpError()
    {
        string? seenUrl = null;
        var status = HttpStatusCode.OK;
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.PathAndQuery.StartsWith("/api/os/info"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            if (req.RequestUri.PathAndQuery.StartsWith("/api/filesystem/apps/folder?"))
            {
                seenUrl = req.RequestUri.PathAndQuery;
                return new HttpResponseMessage(status);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var portal = new PortalAppFilesService(CreateAuth(handler), new FakePackages([]));

        await portal.CreateFolderAsync(@"UserFiles:\LocalAppData\MyPkg\LocalState", "saves");
        Assert.NotNull(seenUrl);
        Assert.Contains("knownfolderid=LocalAppData", seenUrl);
        Assert.Contains("newfoldername=saves", seenUrl);
        Assert.Contains("packagefullname=MyPkg", seenUrl);
        Assert.Contains("path=%5C%5CLocalState", seenUrl);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            portal.CreateFolderAsync(PortalAppFilesService.RootPath, "x"));

        status = HttpStatusCode.InternalServerError;
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            portal.CreateFolderAsync(@"UserFiles:\LocalAppData\MyPkg\LocalState", "saves"));
    }

    [Fact]
    public async Task RenameEntryAsync_IncludesEntryNameInPortalPath_AndRejectsRootAndError()
    {
        string? seenUrl = null;
        var status = HttpStatusCode.OK;
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.PathAndQuery.StartsWith("/api/os/info"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            if (req.RequestUri.PathAndQuery.StartsWith("/api/filesystem/apps/rename?"))
            {
                seenUrl = req.RequestUri.PathAndQuery;
                return new HttpResponseMessage(status);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var portal = new PortalAppFilesService(CreateAuth(handler), new FakePackages([]));

        await portal.RenameEntryAsync(@"UserFiles:\LocalAppData\MyPkg\LocalState\old.ini", "new.ini");

        // Per docs/portal-filesystem-api.md, WDP rename requires `path` to include
        // the entry's own name (not just the parent folder).
        Assert.NotNull(seenUrl);
        Assert.Contains("filename=old.ini", seenUrl);
        Assert.Contains("newfilename=new.ini", seenUrl);
        Assert.Contains("packagefullname=MyPkg", seenUrl);
        Assert.Contains("path=%5C%5CLocalState%5Cold.ini", seenUrl);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            portal.RenameEntryAsync(PortalAppFilesService.RootPath, "new"));

        status = HttpStatusCode.InternalServerError;
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            portal.RenameEntryAsync(@"UserFiles:\LocalAppData\MyPkg\LocalState\old.ini", "new.ini"));
    }

    [Fact]
    public async Task DeleteEntryAsync_SendsParentFolderInPath_AndRejectsRootAndError()
    {
        string? seenUrl = null;
        HttpMethod? seenMethod = null;
        var status = HttpStatusCode.OK;
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.PathAndQuery.StartsWith("/api/os/info"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            if (req.RequestUri.PathAndQuery.StartsWith("/api/filesystem/apps/file?"))
            {
                seenUrl = req.RequestUri.PathAndQuery;
                seenMethod = req.Method;
                return new HttpResponseMessage(status);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var portal = new PortalAppFilesService(CreateAuth(handler), new FakePackages([]));

        await portal.DeleteEntryAsync(@"UserFiles:\LocalAppData\MyPkg\LocalState\old.ini");

        Assert.Equal(HttpMethod.Delete, seenMethod);
        Assert.NotNull(seenUrl);
        Assert.Contains("filename=old.ini", seenUrl);
        Assert.Contains("packagefullname=MyPkg", seenUrl);
        Assert.Contains("path=%5C%5CLocalState", seenUrl);
        Assert.DoesNotContain("old.ini&path=%5C%5CLocalState%5Cold.ini", seenUrl);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            portal.DeleteEntryAsync(PortalAppFilesService.RootPath));

        status = HttpStatusCode.BadRequest;
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            portal.DeleteEntryAsync(@"UserFiles:\LocalAppData\MyPkg\LocalState\old.ini"));
    }

    [Fact]
    public async Task UploadTreeAsync_CreatesSubfolders_AndRetriesTransientUploadFailure()
    {
        var treeDir = Path.Combine(_dir, "upload-tree");
        Directory.CreateDirectory(Path.Combine(treeDir, "saves"));
        File.WriteAllText(Path.Combine(treeDir, "root.ini"), "a=1");
        File.WriteAllText(Path.Combine(treeDir, "saves", "slot1.sav"), "DATA");

        var createdFolders = new List<string>();
        var uploadAttempts = 0;
        var handler = new StubHttpMessageHandler(req =>
        {
            var pq = req.RequestUri!.PathAndQuery;
            if (pq.StartsWith("/api/os/info"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            if (pq.StartsWith("/api/filesystem/apps/folder?"))
            {
                createdFolders.Add(pq);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (pq.StartsWith("/api/filesystem/apps/file?"))
            {
                var attempt = Interlocked.Increment(ref uploadAttempts);
                // Simulate WDP post-CreateFolder transient 500 on first file upload
                if (attempt == 1)
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = new StringContent("File move failed")
                    };
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var portal = new PortalAppFilesService(CreateAuth(handler), new FakePackages([]));
        await portal.UploadTreeAsync(@"UserFiles:\LocalAppData\MyPkg\LocalState", treeDir);

        Assert.Single(createdFolders);
        Assert.Contains("newfoldername=saves", createdFolders[0]);
        // 2 files + 1 transient retry = 3 total upload HTTP calls
        Assert.Equal(3, uploadAttempts);
    }

    [Fact]
    public async Task UploadTreeAsync_EmptyFolder_MakesNoRequests()
    {
        var emptyDir = Path.Combine(_dir, "empty-tree");
        Directory.CreateDirectory(emptyDir);
        var calls = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            Interlocked.Increment(ref calls);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var portal = new PortalAppFilesService(CreateAuth(handler), new FakePackages([]));
        await portal.UploadTreeAsync(@"UserFiles:\LocalAppData\MyPkg\LocalState", emptyDir);

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task DownloadFileAsync_Cancellation_CleansUpPartialLocalFile()
    {
        var destPath = Path.Combine(_dir, "partial.bin");
        var handler = new StubHttpMessageHandler(_ => throw new TaskCanceledException("simulated cancel"));
        using var portal = new PortalAppFilesService(CreateAuth(handler), new FakePackages([]));

        var file = new SftpEntry
        {
            Name = "partial.bin",
            FullPath = @"UserFiles:\LocalAppData\MyPkg\LocalState\partial.bin",
            IsDirectory = false,
            IsPortal = true
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            portal.DownloadFileAsync(file, destPath));

        Assert.False(File.Exists(destPath));
    }
}
