using System.Net;
using System.Net.Http;
using System.Text;
using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

[Collection("GlobalSettings")]
public class RelayOnboardingViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly bool _origOnboardingFlag;
    private readonly bool _origTrayFlag;
    private readonly bool _origAutoConnectFlag;

    public RelayOnboardingViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "xbvault-relay-onboarding-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _origOnboardingFlag = SettingsService.Current.RelayOnboardingCompleted;
        _origTrayFlag = SettingsService.Current.StartDesktopInTray;
        _origAutoConnectFlag = SettingsService.Current.AutoConnect;
        SettingsService.Current.RelayOnboardingCompleted = false;
    }

    public void Dispose()
    {
        SettingsService.Current.RelayOnboardingCompleted = _origOnboardingFlag;
        SettingsService.Current.StartDesktopInTray = _origTrayFlag;
        SettingsService.Current.AutoConnect = _origAutoConnectFlag;
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private sealed class FakeAuth : IXboxAuthService
    {
        public bool IsConfigured { get; set; } = true;
        public bool IsConnected { get; set; } = true;
        public string? SmbPassword => null;
        public string? Host => "10.0.0.98";
#pragma warning disable CS0067
        public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067
        public void Configure(string baseUrl, string username, string password) { }
        public SshConnectionInfo GetSshCredentials() => new("10.0.0.98", 22, "u", "p");
        public Task<string?> FetchSmbPasswordAsync() => Task.FromResult<string?>(null);
        public string? GetDevPortalUrl() => null;
        public void MarkConnected() => IsConnected = true;
        public void Disconnect() => IsConnected = false;
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(IsConnected);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
            => Task.FromResult(new ConnectionTestResult(true, 200, null));
        public void Dispose() { }
    }

    private sealed class FakePackages : IXboxPackageService
    {
        public List<InstalledPackage> Installed { get; set; } = [];
        public bool InstallShouldSucceed { get; set; } = true;
        public bool LaunchShouldSucceed { get; set; } = true;
        public string? LastLaunchedFullName { get; private set; }
        public string? LastLaunchedRelativeId { get; private set; }
        public string? LastInstallError => InstallShouldSucceed ? null : "Simulated Xbox error";

        public Task<List<InstalledPackage>> GetInstalledPackagesAsync() => Task.FromResult(Installed.ToList());
        public Task<bool> UninstallPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<(bool Success, string? ErrorMessage)> LaunchPackageAsync(string packageFullName, string packageRelativeId)
        {
            LastLaunchedFullName = packageFullName;
            LastLaunchedRelativeId = packageRelativeId;
            return Task.FromResult((LaunchShouldSucceed, LaunchShouldSucceed ? null : "Launch refused"));
        }
        public Task<HashSet<string>> GetRunningPackageNamesAsync() => Task.FromResult(new HashSet<string>());
        public Task<bool> SuspendPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> TerminatePackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string filePath, IProgress<double>? progress = null) => Task.FromResult(InstallShouldSucceed);
        public Task<bool> InstallPackageAsync(string packagePath, string[] dependencies, IProgress<InstallProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            progress?.Report(new InstallProgressInfo { Total = 1.0, Status = "Done" });
            return Task.FromResult(InstallShouldSucceed);
        }
    }

    private PackageInstallService CreateInstallService(FakePackages pkgs, byte[]? downloadBytes = null)
    {
        var cache = new CacheService(Path.Combine(_tempDir, "cache"));
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(downloadBytes ?? Encoding.UTF8.GetBytes("fake-msix-payload"))
        });
        return new PackageInstallService(cache, pkgs, new HttpClient(handler));
    }

    [Fact]
    public async Task Wizard_NavigatesStepsDetectsMissingXboxAppAndPersistsPreferences()
    {
        var auth = new FakeAuth { IsConnected = true };
        var pkgs = new FakePackages { Installed = [] };
        var installSvc = CreateInstallService(pkgs);
        var loginSaved = false;
        var settingsSavedCount = 0;
        var closed = false;

        var vm = new RelayOnboardingViewModel(
            auth, pkgs, installSvc,
            isDesktop: true,
            resolveLatestAsset: _ => Task.FromResult(("https://example.test/XBVault_0.9.3.35_x64.msix", (string?)"XBVault_0.9.3.35_x64.msix")),
            fetchLatestTag: _ => Task.FromResult<string?>("v0.9.3.35"),
            isFirewallBlocked: () => true,
            readLoginStartup: () => false,
            writeLoginStartup: enabled => loginSaved = enabled,
            saveSettings: () => settingsSavedCount++);
        vm.CloseAction = () => closed = true;

        Assert.True(vm.IsWelcomeStep);
        Assert.False(vm.CanGoBack);
        Assert.True(vm.CanGoNext);
        Assert.True(vm.IsFirewallWarningVisible);

        // Step 0 -> Step 1
        await vm.GoNextCommand.ExecuteAsync(null);
        Assert.True(vm.IsRelayStep);
        Assert.True(vm.CanGoBack);

        // Toggle desktop convenience checkboxes
        vm.StartAtLogin = true;
        vm.StartInTray = true;

        // Step 1 -> Step 2 triggers automatic Xbox detection & default auto-install
        await vm.GoNextCommand.ExecuteAsync(null);
        Assert.True(vm.IsInstallStep);
        Assert.True(loginSaved);
        Assert.True(SettingsService.Current.StartDesktopInTray);
        Assert.Equal(XboxCompanionAppState.UpToDate, vm.XboxAppState);
        Assert.Equal(100, vm.InstallProgress);
        Assert.False(vm.ShowInstallAction);
        Assert.Equal("0.9.3.35", vm.LatestVersionText);

        // Finish marks onboarding completed and closes
        vm.FinishCommand.Execute(null);
        Assert.True(SettingsService.Current.RelayOnboardingCompleted);
        Assert.True(vm.WasCompleted);
        Assert.True(closed);
        Assert.True(settingsSavedCount >= 2);
    }

    [Fact]
    public async Task Wizard_DetectsUpToDateAndUpdateAvailableAndLaunchesXboxApp()
    {
        var auth = new FakeAuth { IsConnected = true };
        var pkgs = new FakePackages
        {
            Installed =
            [
                new InstalledPackage
                {
                    Name = "XB Homebrew Vault",
                    PackageFamilyName = "XBHomebrewVault.Uwp_8yq0dn879wfzg",
                    FullName = "XBHomebrewVault.Uwp_0.9.3.20_x64__8yq0dn879wfzg",
                    PackageRelativeId = "XBHomebrewVault.Uwp_8yq0dn879wfzg!App",
                    Version = "0.9.3.20"
                }
            ]
        };
        var installSvc = CreateInstallService(pkgs);

        // Older version -> UpdateAvailable
        var vmUpdate = new RelayOnboardingViewModel(
            auth, pkgs, installSvc,
            fetchLatestTag: _ => Task.FromResult<string?>("v0.9.3.35"),
            saveSettings: () => { });
        await vmUpdate.CheckXboxVaultStatusAsync();
        Assert.Equal(XboxCompanionAppState.UpdateAvailable, vmUpdate.XboxAppState);
        Assert.True(vmUpdate.ShowInstallAction);
        Assert.True(vmUpdate.ShowLaunchAction);

        // Launch works cleanly
        await vmUpdate.LaunchXboxAppCommand.ExecuteAsync(null);
        Assert.Equal("XBHomebrewVault.Uwp_0.9.3.20_x64__8yq0dn879wfzg", pkgs.LastLaunchedFullName);
        Assert.Equal("XBHomebrewVault.Uwp_8yq0dn879wfzg!App", pkgs.LastLaunchedRelativeId);

        // Same version -> UpToDate
        var vmUpToDate = new RelayOnboardingViewModel(
            auth, pkgs, installSvc,
            fetchLatestTag: _ => Task.FromResult<string?>("v0.9.3.20"),
            saveSettings: () => { });
        await vmUpToDate.CheckXboxVaultStatusAsync();
        Assert.Equal(XboxCompanionAppState.UpToDate, vmUpToDate.XboxAppState);
        Assert.False(vmUpToDate.ShowInstallAction);
        Assert.True(vmUpToDate.ShowLaunchAction);
    }

    [Fact]
    public async Task Wizard_OneClickInstallSucceedsAndEnablesLaunch()
    {
        var auth = new FakeAuth { IsConnected = true };
        var pkgs = new FakePackages { Installed = [] };
        var installSvc = CreateInstallService(pkgs);

        var vm = new RelayOnboardingViewModel(
            auth, pkgs, installSvc,
            resolveLatestAsset: _ => Task.FromResult(("https://example.test/XBVault_0.9.3.35_x64.msix", (string?)"XBVault_0.9.3.35_x64.msix")),
            fetchLatestTag: _ => Task.FromResult<string?>("v0.9.3.35"),
            saveSettings: () => { });

        await vm.CheckXboxVaultStatusAsync();
        Assert.Equal(XboxCompanionAppState.NotInstalled, vm.XboxAppState);

        // Simulate Xbox reporting the newly installed app after install completes
        pkgs.Installed =
        [
            new InstalledPackage
            {
                Name = "XBHomebrewVault.Uwp",
                PackageFamilyName = "XBHomebrewVault.Uwp_8yq0dn879wfzg",
                FullName = "XBHomebrewVault.Uwp_0.9.3.35_x64__8yq0dn879wfzg",
                PackageRelativeId = "XBHomebrewVault.Uwp_8yq0dn879wfzg!App",
                Version = "0.9.3.35"
            }
        ];

        await vm.InstallOrUpdateCommand.ExecuteAsync(null);
        Assert.False(vm.IsInstalling);
        Assert.Equal(XboxCompanionAppState.UpToDate, vm.XboxAppState);
        Assert.Equal(100, vm.InstallProgress);
        Assert.True(vm.ShowLaunchAction);
        Assert.False(vm.ShowInstallError);
    }

    [Fact]
    public async Task Wizard_NotConnectedAndSkipBehavior()
    {
        var auth = new FakeAuth { IsConnected = false, IsConfigured = false };
        var pkgs = new FakePackages();
        var installSvc = CreateInstallService(pkgs);
        var saved = false;
        var closed = false;

        var vm = new RelayOnboardingViewModel(
            auth, pkgs, installSvc,
            isDesktop: false,
            saveSettings: () => saved = true);
        vm.CloseAction = () => closed = true;

        Assert.True(vm.IsMobilePlatform);
        await vm.CheckXboxVaultStatusAsync();
        Assert.Equal(XboxCompanionAppState.NotConnected, vm.XboxAppState);
        Assert.False(vm.ShowInstallAction);

        vm.SkipCommand.Execute(null);
        Assert.True(SettingsService.Current.RelayOnboardingCompleted);
        Assert.True(saved);
        Assert.True(closed);
    }

    [Fact]
    public void ParseLatestVersionFromReleaseJson_PrefersFourPartPackageAssetOverThreePartTag()
    {
        const string json = """
        {
          "tag_name": "v1.0.0",
          "assets": [
            { "name": "XBHomebrewVault-UWP_1.0.0.36_x64_symbols.zip" },
            { "name": "XBHomebrewVault-UWP_1.0.0.36_x64.zip" }
          ]
        }
        """;

        Assert.Equal("1.0.0.36", RelayOnboardingViewModel.ParseLatestVersionFromReleaseJson(json));
    }

    [Fact]
    public void UrlResolver_SelectBestGitHubAsset_PicksMainUwpZipOverSymbolsZip()
    {
        var assets = new List<UrlResolverService.GitHubReleaseAsset>
        {
            new("XBHomebrewVault-UWP_1.0.0.36_x64_symbols.zip", "https://example.test/symbols.zip"),
            new("XBHomebrewVault-UWP_1.0.0.36_x64.zip", "https://example.test/main.zip")
        };

        var selected = UrlResolverService.SelectBestGitHubAsset(assets);
        Assert.NotNull(selected);
        Assert.Equal("XBHomebrewVault-UWP_1.0.0.36_x64.zip", selected.Value.Name);
        Assert.Equal("https://example.test/main.zip", selected.Value.DownloadUrl);
    }

    [Fact]
    public void Wizard_SupportsInitialStepForFirstRunHandoff()
    {
        var auth = new FakeAuth { IsConnected = true };
        var pkgs = new FakePackages();
        var installSvc = CreateInstallService(pkgs);

        using var vm = new RelayOnboardingViewModel(auth, pkgs, installSvc, initialStep: 2, saveSettings: () => { });
        Assert.Equal(2, vm.CurrentStep);
        Assert.True(vm.IsInstallStep);
        Assert.True(vm.CanGoBack);
        Assert.False(vm.CanGoNext);
    }

    [Fact]
    public async Task Wizard_DesktopPreferencesDoNotDuplicateOnFinishAndRevertOnBack()
    {
        var auth = new FakeAuth { IsConnected = true };
        var pkgs = new FakePackages { Installed = [] };
        var installSvc = CreateInstallService(pkgs);
        var loginWrites = new List<bool>();
        var settingsSaves = 0;

        using var vm = new RelayOnboardingViewModel(
            auth, pkgs, installSvc,
            isDesktop: true,
            resolveLatestAsset: _ => Task.FromResult(("https://example.test/XBVault_1.0.0.0_x64.msix", (string?)"XBVault_1.0.0.0_x64.msix")),
            fetchLatestTag: _ => Task.FromResult<string?>("v1.0.0"),
            readLoginStartup: () => false,
            writeLoginStartup: enabled => loginWrites.Add(enabled),
            saveSettings: () => settingsSaves++);

        // Step 0 -> Step 1
        await vm.GoNextCommand.ExecuteAsync(null);
        vm.StartAtLogin = true;
        vm.StartInTray = true;

        // Step 1 -> Step 2 applies once
        await vm.GoNextCommand.ExecuteAsync(null);
        Assert.Equal([true], loginWrites);
        Assert.Equal(1, settingsSaves);

        // Step 2 -> Back to Step 1 -> revert StartAtLogin to false -> Step 2 applies revert
        vm.GoBackCommand.Execute(null);
        vm.StartAtLogin = false;
        await vm.GoNextCommand.ExecuteAsync(null);
        Assert.Equal([true, false], loginWrites);
        Assert.Equal(2, settingsSaves);

        // Finish only saves the RelayOnboardingCompleted flag, no extra login startup write
        vm.FinishCommand.Execute(null);
        Assert.Equal([true, false], loginWrites);
        Assert.Equal(3, settingsSaves);
    }

    [Fact]
    public void CatalogItem_XbHomebrewVaultPcEntry_IsRecognizedAsXboxCompanionAndNotWindowsTool()
    {
        var vaultItem = new CatalogItem
        {
            Id = "xb-homebrew-vault",
            AppId = "xbHomebrewVault",
            Name = "XB Homebrew Vault",
            DownloadUrl = "https://github.com/marcelofrau/xb-homebrew-vault/releases/download/v2.3.0/XBVault-v2.3.0-win-x64-setup.exe",
            Downloads =
            [
                new DownloadAsset { Label = "Windows 64-bit Installer", Url = "https://example.test/win.exe" },
                new DownloadAsset { Label = "macOS ZIP", Url = "https://example.test/mac.zip" }
            ]
        };
        var otherTool = new CatalogItem
        {
            Id = "some-pc-tool",
            Name = "Some PC Tool",
            DownloadUrl = "https://example.test/tool.exe"
        };

        Assert.True(vaultItem.IsXbVaultCompanion);
        Assert.False(vaultItem.IsWindowsTool);
        Assert.False(vaultItem.HasMultipleDownloads);
        Assert.False(otherTool.IsXbVaultCompanion);
        Assert.True(otherTool.IsWindowsTool);
    }
}
