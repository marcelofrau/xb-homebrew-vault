using XBVault.Models;
using XBVault.Services;

namespace XBVault.Tests;

public class PackageLauncherTests
{
    private sealed class FakePackageService : IXboxPackageService
    {
        public bool SuspendResult { get; set; } = true;
        public (bool Success, string? Error) LaunchResult { get; set; } = (true, null);
        public bool ThrowOnLaunch { get; set; }
        public List<string> Suspended { get; } = [];
        public List<(string FullName, string RelativeId)> Launched { get; } = [];

        public Task<List<InstalledPackage>> GetInstalledPackagesAsync() => Task.FromResult(new List<InstalledPackage>());
        public Task<bool> UninstallPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<HashSet<string>> GetRunningPackageNamesAsync() => Task.FromResult(new HashSet<string>());
        public Task<bool> TerminatePackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string filePath, IProgress<double>? progress = null) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string packagePath, string[] dependencies, IProgress<InstallProgressInfo>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> SuspendPackageAsync(string packageFullName)
        {
            Suspended.Add(packageFullName);
            return Task.FromResult(SuspendResult);
        }

        public Task<(bool Success, string? ErrorMessage)> LaunchPackageAsync(string packageFullName, string packageRelativeId)
        {
            Launched.Add((packageFullName, packageRelativeId));
            if (ThrowOnLaunch)
                throw new HttpRequestException("connection reset");
            return Task.FromResult(LaunchResult);
        }
    }

    private static InstalledPackage Pkg(string name, bool isRunning = false, string? relId = "App") => new()
    {
        Name = name,
        FullName = $"{name}_1.0_x64__hash",
        PackageRelativeId = relId ?? "",
        IsRunning = isRunning
    };

    [Fact]
    public async Task LaunchAsync_AlreadyRunning_ReturnsOkWithoutCallingXbox()
    {
        var svc = new FakePackageService();
        var launcher = new PackageLauncher(svc);
        var pkg = Pkg("RetroArch", isRunning: true);

        var result = await launcher.LaunchAsync(pkg, [pkg]);

        Assert.True(result.Success);
        Assert.Empty(svc.Suspended);
        Assert.Empty(svc.Launched);
    }

    [Fact]
    public async Task LaunchAsync_MissingRelativeId_FailsWithoutCallingXbox()
    {
        var svc = new FakePackageService();
        var launcher = new PackageLauncher(svc);
        var pkg = Pkg("RetroArch", relId: "");

        var result = await launcher.LaunchAsync(pkg, [pkg]);

        Assert.False(result.Success);
        Assert.Contains("relative id", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(svc.Launched);
    }

    [Fact]
    public async Task LaunchAsync_AnotherAppRunning_SuspendsItFirstThenLaunches()
    {
        var svc = new FakePackageService();
        var launcher = new PackageLauncher(svc);
        var running = Pkg("Dolphin", isRunning: true);
        var target = Pkg("RetroArch", isRunning: false, relId: "RetroArch!App");
        var statuses = new List<string>();

        var result = await launcher.LaunchAsync(target, [running, target], statuses.Add);

        Assert.True(result.Success);
        Assert.Single(svc.Suspended, running.FullName);
        Assert.False(running.IsRunning);
        Assert.Single(svc.Launched, (target.FullName, "RetroArch!App"));
        Assert.True(target.IsRunning);
        Assert.Contains(statuses, s => s.Contains("Suspending Dolphin"));
    }

    [Fact]
    public async Task LaunchAsync_SuspendFails_AbortsLaunchAndFlagsSuspendFailed()
    {
        var svc = new FakePackageService { SuspendResult = false };
        var launcher = new PackageLauncher(svc);
        var running = Pkg("Dolphin", isRunning: true);
        var target = Pkg("RetroArch");

        var result = await launcher.LaunchAsync(target, [running, target]);

        Assert.False(result.Success);
        Assert.True(result.SuspendFailed);
        Assert.True(running.IsRunning);
        Assert.False(target.IsRunning);
        Assert.Empty(svc.Launched);
    }

    [Fact]
    public async Task LaunchAsync_XboxReturnsError_ReturnsFailureAndKeepsNotRunning()
    {
        var svc = new FakePackageService { LaunchResult = (false, "Access denied") };
        var launcher = new PackageLauncher(svc);
        var target = Pkg("RetroArch");

        var result = await launcher.LaunchAsync(target, [target]);

        Assert.False(result.Success);
        Assert.Equal("Access denied", result.Error);
        Assert.False(target.IsRunning);
    }

    [Fact]
    public async Task LaunchAsync_XboxThrows_ReturnsFailure()
    {
        var svc = new FakePackageService { ThrowOnLaunch = true };
        var launcher = new PackageLauncher(svc);
        var target = Pkg("RetroArch");

        var result = await launcher.LaunchAsync(target, [target]);

        Assert.False(result.Success);
        Assert.Equal("Launch failed", result.Error);
        Assert.False(target.IsRunning);
    }
}
