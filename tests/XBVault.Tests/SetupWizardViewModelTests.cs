using XBVault.Localization;
using XBVault.Models;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Tests;

[Collection("GlobalSettings")]
public class SetupWizardViewModelTests
{
    [Fact]
    public void WelcomeLanguage_UpdatesTranslationsAndSavesBeforeSetupCompletes()
    {
        var localization = LocalizationService.Instance;
        var previousSelection = localization.SelectedLanguageCode;
        var previousSetting = SettingsService.Current.Language;
        try
        {
            localization.SetLanguage("en");
            string? savedLanguage = null;
            var vm = new SetupWizardViewModel(new FakeAuthService(), isDesktop: false,
                saveSettings: () => savedLanguage = SettingsService.Current.Language);

            vm.SelectedLanguage = Assert.Single(vm.Languages, language => language.Code == "pt-BR");

            Assert.Equal("Escolha seu idioma", Loc.T("SetupWizard.LanguagePrompt"));
            Assert.Equal("pt-BR", savedLanguage);
            Assert.False(vm.WasCompleted);
        }
        finally
        {
            SettingsService.Current.Language = previousSetting;
            localization.SetLanguage(previousSelection);
        }
    }

    // ---- CanGoNext: Step 0 (Welcome) always true ----

    [Fact]
    public void CanGoNext_WelcomeStep_AlwaysTrue()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService());
        vm.CurrentStep = 0;
        Assert.True(vm.CanGoNext);
    }

    // ---- CanGoNext: Step 1 (Console) requires valid address + port ----

    [Fact]
    public void CanGoNext_ConsoleStep_EmptyAddress_False()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 1 };
        vm.Address = "";
        vm.Port = "11443";
        Assert.False(vm.CanGoNext);
    }

    [Fact]
    public void CanGoNext_ConsoleStep_ValidIPv4_ValidPort_True()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 1 };
        vm.Address = "192.168.1.100";
        vm.Port = "11443";
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public void CanGoNext_ConsoleStep_ValidHostname_ValidPort_True()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 1 };
        vm.Address = "xbox.local";
        vm.Port = "443";
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public void CanGoNext_ConsoleStep_ValidAddress_InvalidPort_False()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 1 };
        vm.Address = "192.168.1.100";
        vm.Port = "99999";
        Assert.False(vm.CanGoNext);
    }

    [Fact]
    public void CanGoNext_ConsoleStep_AddressWithPort_False()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 1 };
        vm.Address = "10.0.0.1:11443";
        vm.Port = "11443";
        Assert.False(vm.CanGoNext);
    }

    [Fact]
    public void CanGoNext_ConsoleStep_EmptyPort_False()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 1 };
        vm.Address = "192.168.1.100";
        vm.Port = "";
        Assert.False(vm.CanGoNext);
    }

    [Fact]
    public void CanGoNext_ConsoleStep_ValidIPv6_ValidPort_True()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 1 };
        vm.Address = "::1";
        vm.Port = "11443";
        Assert.True(vm.CanGoNext);
    }

    // ---- CanGoNext: Step 2 (Auth) requires username + password ----

    [Fact]
    public void CanGoNext_AuthStep_BothPresent_True()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 2 };
        vm.Username = "user";
        vm.Password = "pass";
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public void CanGoNext_AuthStep_EmptyUsername_False()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 2 };
        vm.Username = "";
        vm.Password = "pass";
        Assert.False(vm.CanGoNext);
    }

    [Fact]
    public void CanGoNext_AuthStep_EmptyPassword_False()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 2 };
        vm.Username = "user";
        vm.Password = "";
        Assert.False(vm.CanGoNext);
    }

    [Fact]
    public void CanGoNext_AuthStep_BothEmpty_False()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 2 };
        vm.Username = "";
        vm.Password = "";
        Assert.False(vm.CanGoNext);
    }

    // ---- CanGoNext: Step 3 (Relay) always true; Step 4 (Ready) always false ----

    [Fact]
    public void CanGoNext_RelayStep_AlwaysTrue()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 3 };
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public void CanGoNext_ReadyStep_False()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 4 };
        Assert.False(vm.CanGoNext);
    }

    // ---- CanGoBack ----

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public void CanGoBack_DependsOnStep(int step, bool expected)
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = step };
        Assert.Equal(expected, vm.CanGoBack);
    }

    // ---- Step flags ----

    [Theory]
    [InlineData(0, true, false, false, false, false)]
    [InlineData(1, false, true, false, false, false)]
    [InlineData(2, false, false, true, false, false)]
    [InlineData(3, false, false, false, true, false)]
    [InlineData(4, false, false, false, false, true)]
    public void StepFlags_ReflectCurrentStep(int step, bool welcome, bool console, bool auth, bool relay, bool ready)
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = step };
        Assert.Equal(welcome, vm.IsWelcomeStep);
        Assert.Equal(console, vm.IsConsoleStep);
        Assert.Equal(auth, vm.IsAuthStep);
        Assert.Equal(relay, vm.IsRelayStep);
        Assert.Equal(ready, vm.IsReadyStep);
    }

    // ---- GoNext / GoBack ----

    [Fact]
    public void GoNext_IncrementsStep()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 0 };
        vm.GoNextCommand.Execute(null);
        Assert.Equal(1, vm.CurrentStep);
    }

    [Fact]
    public void GoNext_MaxStep4_NoIncrement()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 4 };
        vm.GoNextCommand.Execute(null);
        Assert.Equal(4, vm.CurrentStep);
    }

    [Fact]
    public void Finish_PersistsDesktopRelayStartupPreferences()
    {
        var origTray = SettingsService.Current.StartDesktopInTray;
        var origAutoConnect = SettingsService.Current.AutoConnect;
        var origWizardCompleted = SettingsService.Current.WizardCompleted;
        var origAddress = SettingsService.Current.XboxConnection.Address;
        var origPort = SettingsService.Current.XboxConnection.Port;
        var origUser = SettingsService.Current.XboxConnection.Username;
        var origPwd = SettingsService.Current.XboxConnection.EncryptedPassword;
        try
        {
            SettingsService.Current.StartDesktopInTray = false;
            SettingsService.Current.AutoConnect = false;
            var loginSaved = false;
            var settingsSaved = false;
            var startupNotified = false;
            var closed = false;

            var vm = new SetupWizardViewModel(
                new FakeAuthService(),
                isDesktop: true,
                isFirewallBlocked: () => true,
                readLoginStartup: () => false,
                writeLoginStartup: enabled => loginSaved = enabled,
                saveSettings: () => settingsSaved = true);
            vm.SettingsChanged = () => startupNotified = true;
            vm.CloseAction = () => closed = true;

            Assert.True(vm.IsFirewallWarningVisible);
            vm.Address = "10.0.0.98";
            vm.Port = "11443";
            vm.Username = "dev";
            vm.Password = "pass";
            vm.StartAtLogin = true;
            vm.StartInTray = true;

            vm.FinishCommand.Execute(null);

            Assert.True(vm.WasCompleted);
            Assert.True(loginSaved);
            Assert.True(settingsSaved);
            Assert.True(startupNotified);
            Assert.True(closed);
            Assert.True(SettingsService.Current.AutoConnect);
            Assert.True(SettingsService.Current.StartDesktopInTray);
            Assert.True(SettingsService.Current.WizardCompleted);
        }
        finally
        {
            SettingsService.Current.StartDesktopInTray = origTray;
            SettingsService.Current.AutoConnect = origAutoConnect;
            SettingsService.Current.WizardCompleted = origWizardCompleted;
            SettingsService.Current.XboxConnection.Address = origAddress;
            SettingsService.Current.XboxConnection.Port = origPort;
            SettingsService.Current.XboxConnection.Username = origUser;
            SettingsService.Current.XboxConnection.EncryptedPassword = origPwd;
        }
    }

    [Fact]
    public void GoBack_DecrementsStep()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 2 };
        vm.GoBackCommand.Execute(null);
        Assert.Equal(1, vm.CurrentStep);
    }

    [Fact]
    public void GoBack_Step0_NoDecrement()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 0 };
        vm.GoBackCommand.Execute(null);
        Assert.Equal(0, vm.CurrentStep);
    }

    // ---- PropertyChanged ----

    [Fact]
    public void AddressChanged_RaisesCanGoNext()
    {
        var vm = new SetupWizardViewModel(new FakeAuthService()) { CurrentStep = 1 };
        var raised = false;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SetupWizardViewModel.CanGoNext)) raised = true;
        };
        vm.Address = "192.168.1.1";
        Assert.True(raised);
    }

    [Fact]
    public async Task Step3ToStep4_ConnectsAndAutoInstallsXboxAppByDefault()
    {
        var origWizard = SettingsService.Current.WizardCompleted;
        var origRelay = SettingsService.Current.RelayOnboardingCompleted;
        var origAddress = SettingsService.Current.XboxConnection.Address;
        var origPort = SettingsService.Current.XboxConnection.Port;
        var origUser = SettingsService.Current.XboxConnection.Username;
        var origPwd = SettingsService.Current.XboxConnection.EncryptedPassword;
        var tempDir = Path.Combine(Path.GetTempPath(), "xbvault-setup-install-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            SettingsService.Current.RelayOnboardingCompleted = false;
            var auth = new ConnectableFakeAuthService();
            var pkgs = new SimpleFakePackageService();
            var cache = new CacheService(Path.Combine(tempDir, "cache"));
            var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("fake-msix"))
            });
            var installSvc = new PackageInstallService(cache, pkgs, new HttpClient(handler));

            using var vm = new SetupWizardViewModel(
                auth,
                pkgs,
                installSvc,
                isDesktop: true,
                saveSettings: () => { },
                resolveLatestAsset: _ => Task.FromResult(("https://example.test/XBVault_1.0.0.36_x64.msix", (string?)"XBVault_1.0.0.36_x64.msix")),
                fetchLatestTag: _ => Task.FromResult<string?>("v1.0.0.36"));

            vm.Address = "10.0.0.98";
            vm.Port = "11443";
            vm.Username = "dev";
            vm.Password = "pass";
            vm.CurrentStep = 3;

            await vm.GoNextCommand.ExecuteAsync(null);

            Assert.Equal(4, vm.CurrentStep);
            Assert.True(auth.IsConnected);
            Assert.True(SettingsService.Current.RelayOnboardingCompleted);
            Assert.NotNull(vm.Installer);
            Assert.Equal(XboxCompanionAppState.UpToDate, vm.Installer.State);
            Assert.Equal(100, vm.Installer.OverallProgress);
            Assert.True(vm.Installer.IsSuccess);
            Assert.True(vm.CanFinish);
        }
        finally
        {
            SettingsService.Current.WizardCompleted = origWizard;
            SettingsService.Current.RelayOnboardingCompleted = origRelay;
            SettingsService.Current.XboxConnection.Address = origAddress;
            SettingsService.Current.XboxConnection.Port = origPort;
            SettingsService.Current.XboxConnection.Username = origUser;
            SettingsService.Current.XboxConnection.EncryptedPassword = origPwd;
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    // ---- Fake service ----

    private sealed class ConnectableFakeAuthService : Services.IXboxAuthService
    {
        public bool IsConnected { get; private set; }
        public bool IsConfigured { get; private set; }
        public string? Host => "10.0.0.98";
        public string? SmbPassword => null;
#pragma warning disable CS0067
        public event Action<bool>? ConnectionChanged;
#pragma warning restore CS0067
        public void Configure(string baseUrl, string username, string password) => IsConfigured = true;
        public SshConnectionInfo GetSshCredentials() => new("10.0.0.98", 22, "dev", "pass");
        public Task<string?> FetchSmbPasswordAsync() => Task.FromResult<string?>(null);
        public string? GetDevPortalUrl() => "https://10.0.0.98:11443";
        public void MarkConnected() => IsConnected = true;
        public void Disconnect() => IsConnected = false;
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(IsConnected);
        public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
            => Task.FromResult(new ConnectionTestResult(true, 200, null));
        public void Dispose() { }
    }

    private sealed class SimpleFakePackageService : Services.IXboxPackageService
    {
        public string? LastInstallError => null;
        public Task<List<InstalledPackage>> GetInstalledPackagesAsync() => Task.FromResult(new List<InstalledPackage>());
        public Task<bool> UninstallPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<(bool Success, string? ErrorMessage)> LaunchPackageAsync(string packageFullName, string packageRelativeId) => Task.FromResult((true, (string?)null));
        public Task<HashSet<string>> GetRunningPackageNamesAsync() => Task.FromResult(new HashSet<string>());
        public Task<bool> SuspendPackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> TerminatePackageAsync(string packageFullName) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string filePath, IProgress<double>? progress = null) => Task.FromResult(true);
        public Task<bool> InstallPackageAsync(string packagePath, string[] dependencies, IProgress<InstallProgressInfo>? progress = null, CancellationToken cancellationToken = default)
        {
            progress?.Report(new InstallProgressInfo { Total = 1.0, File = 1.0, Status = "Done", CurrentFile = "XBVault.msix" });
            return Task.FromResult(true);
        }
    }

    private class FakeAuthService : Services.IXboxAuthService
    {
        public bool IsConnected => false;
        public bool IsConfigured => false;
        public string? Host => null;
        public string? SmbPassword => null;
        public event Action<bool>? ConnectionChanged { add { } remove { } }
        public void Configure(string baseUrl, string username, string password) { }
        public SshConnectionInfo GetSshCredentials() => new("", 22, "", "");
        public System.Threading.Tasks.Task<string?> FetchSmbPasswordAsync() => System.Threading.Tasks.Task.FromResult<string?>(null);
        public string? GetDevPortalUrl() => null;
        public void MarkConnected() { }
        public void Disconnect() { }
        public System.Threading.Tasks.Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => System.Threading.Tasks.Task.FromResult(false);
        public System.Threading.Tasks.Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default) => System.Threading.Tasks.Task.FromResult(new ConnectionTestResult(false, null, null));
        public void Dispose() { }
    }
}
