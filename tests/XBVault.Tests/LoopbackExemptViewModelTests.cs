using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

public class LoopbackExemptViewModelTests
{
    private sealed class FakeAuth : IXboxAuthService
    {
        public bool IsConfigured => true;
        public bool IsConnected => true;
        public string? SmbPassword => "smb";
        public string? Host => "192.168.0.1";
#pragma warning disable CS0067
        public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067
        public void Configure(string baseUrl, string username, string password) { }
        public SshConnectionInfo GetSshCredentials() => new("192.168.0.1", 22, "DevToolsUser", "smb");
        public Task<string?> FetchSmbPasswordAsync() => Task.FromResult<string?>("smb");
        public string? GetDevPortalUrl() => null;
        public void MarkConnected() { }
        public void Disconnect() { }
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
            => Task.FromResult(new ConnectionTestResult(true, 200, null));
        public void Dispose() { }
    }

    private sealed class FakeSftp : ISftpService
    {
        public bool IsConnected { get; private set; }
#pragma warning disable CS0067
        public event EventHandler<bool>? ConnectionChanged;
#pragma warning restore CS0067
        public List<string> Commands { get; } = [];
        public Func<string, SftpShellResult> ShellHandler { get; set; } = _ => new SftpShellResult { Success = true };

        public Task ConnectAsync(string host, int port, string user, string pass)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }
        public void Disconnect() => IsConnected = false;
        public Task<List<SftpEntry>> ListDirectoryAsync(string path, CancellationToken ct = default) => Task.FromResult(new List<SftpEntry>());
        public Task<List<SftpEntry>> RecursiveListAsync(string path) => Task.FromResult(new List<SftpEntry>());
        public Task UploadFileAsync(Stream source, string remotePath, IProgress<double>? progress, CancellationToken ct = default) => Task.CompletedTask;
        public Task<long> GetFileSizeAsync(string remotePath) => Task.FromResult(0L);
        public Task<long> DownloadFileAsync(string remotePath, Stream destination, IProgress<double>? progress, CancellationToken ct = default) => Task.FromResult(0L);
        public Task DeleteFileAsync(string path) => Task.CompletedTask;
        public Task DeleteDirectoryAsync(string path) => Task.CompletedTask;
        public Task CreateDirectoryAsync(string path) => Task.CompletedTask;
        public Task RenameAsync(string oldPath, string newPath) => Task.CompletedTask;
        public void Dispose() { }

        public Task<SftpShellResult> RunShellCommandAsync(string command, CancellationToken ct = default)
        {
            Commands.Add(command);
            return Task.FromResult(ShellHandler(command));
        }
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

    [Fact]
    public async Task QuickMode_DetectsXFiles_AndDerivesCheckNetIsolationPfn()
    {
        var xfiles = new InstalledPackage
        {
            Name = "X-Files",
            DisplayName = "X-Files Explorer",
            FullName = "XFiles.Xbox_1.2.0.1128_x64__jgz7qwhvc5jpc",
            PackageFamilyName = "XFiles.Xbox",
            PackageRelativeId = "XFiles.Xbox_jgz7qwhvc5jpc!App",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var vm = new LoopbackExemptViewModel(new FakeAuth(), new FakeSftp(), new FakePackages([xfiles]), quickMode: true);

        Assert.True(vm.IsQuickMode);
        Assert.Equal("X-Files Enablement", vm.WindowTitle);
        Assert.Equal(2, vm.CurrentStep);
        Assert.True(vm.ShowStep2Quick);

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.True(vm.XFilesDetected);
        Assert.Equal("X-Files Explorer", vm.XFilesDisplayName);
        Assert.Equal("XFiles.Xbox_jgz7qwhvc5jpc", vm.XFilesPfn);
        Assert.Equal("checknetisolation loopbackexempt -a -n=XFiles.Xbox_jgz7qwhvc5jpc", vm.CommandPreview);
        Assert.Equal("Enable", vm.RunLabel);
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public async Task FullMode_DerivesPfnFromFullNameFallback_AndSupportsRemoveAction()
    {
        var retro = new InstalledPackage
        {
            Name = "RetroArch",
            DisplayName = "RetroArch",
            FullName = "RetroArch.Xbox_1.19.0.0_x64__abc123def",
            PackageFamilyName = "RetroArch.Xbox",
            PackageRelativeId = "",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var vm = new LoopbackExemptViewModel(new FakeAuth(), new FakeSftp(), new FakePackages([retro]), quickMode: false);

        Assert.Equal(1, vm.CurrentStep);
        vm.GoNextCommand.Execute(null);
        Assert.Equal(2, vm.CurrentStep);

        await vm.LoadCommand.ExecuteAsync(null);
        vm.SelectedPackage = Assert.Single(vm.Packages);

        Assert.Equal("RetroArch.Xbox_abc123def", vm.SelectedFamilyName);
        Assert.Equal("checknetisolation loopbackexempt -a -n=RetroArch.Xbox_abc123def", vm.CommandPreview);

        vm.ApplyExemption = false;
        Assert.Equal("Remove", vm.RunLabel);
        Assert.Equal("checknetisolation loopbackexempt -d -n=RetroArch.Xbox_abc123def", vm.CommandPreview);

        vm.GoNextCommand.Execute(null);
        Assert.Equal(3, vm.CurrentStep);
        Assert.True(vm.CanRun);
    }

    [Fact]
    public async Task RunCommand_AppliesAndVerifiesExemption_AndHandlesAlreadyEnabledFallback()
    {
        var xfiles = new InstalledPackage
        {
            Name = "XFiles",
            FullName = "XFiles.Xbox_1.2.0.1128_x64__jgz7qwhvc5jpc",
            PackageFamilyName = "XFiles.Xbox",
            PackageRelativeId = "XFiles.Xbox_jgz7qwhvc5jpc!App",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var sftp = new FakeSftp
        {
            ShellHandler = cmd => cmd.Contains("-s")
                ? new SftpShellResult { Success = true, Output = "List:\nXFiles.Xbox_jgz7qwhvc5jpc\n" }
                : new SftpShellResult { Success = true, Output = "OK." }
        };

        var vm = new LoopbackExemptViewModel(new FakeAuth(), sftp, new FakePackages([xfiles]), quickMode: true)
        {
            ShowConfirmAsync = (_, _, _, _, _, _) => Task.FromResult(true)
        };
        await vm.LoadCommand.ExecuteAsync(null);
        vm.GoNextCommand.Execute(null);

        await vm.RunCommand.ExecuteAsync(null);

        Assert.True(vm.RunComplete);
        Assert.True(vm.RunSuccess);
        Assert.Contains("Loopback enabled", vm.RunResultMessage);
        Assert.Contains("Verified:", vm.RunVerificationText);
        Assert.Contains("checknetisolation loopbackexempt -a -n=XFiles.Xbox_jgz7qwhvc5jpc", sftp.Commands);

        // Now simulate -a returning non-zero when already enabled -> fallback verification succeeds
        sftp.ShellHandler = cmd => cmd.Contains("-s")
            ? new SftpShellResult { Success = true, Output = "XFiles.Xbox_jgz7qwhvc5jpc" }
            : new SftpShellResult { Success = false, Error = "Already exists" };

        await vm.RunCommand.ExecuteAsync(null);
        Assert.True(vm.RunSuccess);
        Assert.Contains("Already enabled", vm.RunResultMessage);
    }

    [Fact]
    public async Task RunCommand_DeclinedConfirmation_DoesNotRunShellCommand()
    {
        var xfiles = new InstalledPackage
        {
            Name = "XFiles",
            PackageFamilyName = "XFiles.Xbox",
            PackageRelativeId = "XFiles.Xbox_jgz7qwhvc5jpc!App",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var sftp = new FakeSftp();
        var vm = new LoopbackExemptViewModel(new FakeAuth(), sftp, new FakePackages([xfiles]), quickMode: true)
        {
            ShowConfirmAsync = (_, _, _, _, _, _) => Task.FromResult(false)
        };
        await vm.LoadCommand.ExecuteAsync(null);
        vm.GoNextCommand.Execute(null);

        await vm.RunCommand.ExecuteAsync(null);

        Assert.False(vm.RunComplete);
        Assert.Empty(sftp.Commands);
    }

    [Fact]
    public async Task CheckStatusCommand_ReportsExemptedAndNotExemptedStates()
    {
        var xfiles = new InstalledPackage
        {
            Name = "XFiles",
            PackageFamilyName = "XFiles.Xbox",
            PackageRelativeId = "XFiles.Xbox_jgz7qwhvc5jpc!App",
            Origin = InstalledPackage.OriginDeveloperSigned
        };
        var sftp = new FakeSftp
        {
            ShellHandler = _ => new SftpShellResult { Success = true, Output = "XFiles.Xbox_jgz7qwhvc5jpc" }
        };
        var vm = new LoopbackExemptViewModel(new FakeAuth(), sftp, new FakePackages([xfiles]), quickMode: true);
        await vm.LoadCommand.ExecuteAsync(null);

        await vm.CheckStatusCommand.ExecuteAsync(null);
        Assert.Equal(LoopbackExemptViewModel.StatusSeverity.Success, vm.StatusType);
        Assert.Contains("Already applied", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);

        sftp.ShellHandler = _ => new SftpShellResult { Success = true, Output = "No matching apps" };
        await vm.CheckStatusCommand.ExecuteAsync(null);
        Assert.Equal(LoopbackExemptViewModel.StatusSeverity.Info, vm.StatusType);
        Assert.Equal("Not exempted", vm.StatusMessage);
    }
}
