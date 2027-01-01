#nullable enable
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using XBVault.Helpers;
using XBVault.ViewModels;
using XBVault.Views;

namespace XBVault.Services;

/// <summary>
/// Desktop-only UI wiring extracted from App.axaml.cs. Receives the shared
/// <see cref="AppServices"/> composition root and the live MainWindow, and
/// assigns every view-model action delegate (dialogs, wizards, cross-view
/// coordination) plus the main view carousel.
/// </summary>
public sealed class DesktopUiActions
{
    private readonly AppServices _s;
    private readonly MainWindow _main;
    private bool _relayOnboardingOpen;
    private bool _connectDialogOpen;
    private bool _setupWizardOpen;

    public DesktopUiActions(AppServices services, MainWindow main)
    {
        _s = services;
        _main = main;
    }

    private XboxAuthService Auth => _s.Auth;
    private XboxPackageService Package => _s.Package;
    private XboxNetworkService Network => _s.Network;

    /// <summary>Assigns every desktop view-model delegate and builds the view carousel.</summary>
    public void Wire()
    {
        _main.BindNotifications(_s.Notifications);
        _main.SetTaskCenter(_s.TaskCenter);

        _main.Closed += (_, _) => _main.UnbindNotifications();

        _s.Settings.UiScaleChanged = () => _main.ApplyUiScale();
        _s.Settings.ShowLogsAction = () => _s.Main.SelectedTab = 6;
        _s.Settings.ShowRelayOnboardingAction = () => _ = ShowRelayOnboardingAsync();
        Auth.ConnectionChanged += OnXboxConnectionChangedForRelayOnboarding;

        WireBrowseDetail();
        WireMainShell();
        WireRefresh();
        WireExitConfirm();

        Logger.Debug("Creating BrowseView");
        var browseView = new BrowseView { DataContext = _s.Browse };
        Logger.Debug("BrowseView created");

        WireInstalledActions();
        WireBrowseDetailActions();

        _s.Update.OpenUpdateDialogAsync = catalogItem =>
                {
                    _s.Browse.SelectedItem = catalogItem;
                    return Task.CompletedTask;
                };
        _s.Browse.OnCatalogLoaded = () =>
        {
            if (_s.Installed is not null)
                _s.Installed.IsCatalogReady = true;
        };

        _s.Main.OnTabChanged = tab =>
        {
            if (tab == 1 && IsForeground)
            {
                _s.Installed.StartPolling();
                if (Auth.IsConnected)
                    _ = _s.Installed.RefreshPackagesCommand.ExecuteAsync(null);
            }
            else
            {
                _s.Installed.StopPolling();
            }
        };

        Logger.Debug("Creating InstalledView");
        var installedView = new InstalledView { DataContext = _s.Installed };
        Logger.Debug("InstalledView created");
        _s.Settings.ShowConnectDialogAsync = ShowConnectDialogAsync;

        Logger.Debug("Creating FileExplorerView");
        var fileExplorerView = new FileExplorerView();
        Logger.Debug("Setting FileExplorerView DataContext");
        fileExplorerView.DataContext = _s.FileExplorer;
        Logger.Debug("FileExplorerView created");
        Logger.Debug("Creating ToolsView");
        var toolsView = new ToolsView { DataContext = _s.Tools };
        Logger.Debug("ToolsView created");

        WireToolsActions();

        _s.Tools.ShowCustomInstallAction = OpenCustomInstall;
        _s.Browse.ShowCustomInstallAction = OpenCustomInstall;
        _s.Installed.ShowCustomInstallAction = OpenCustomInstall;
        _s.Browse.ShowUpdateAllAction = OpenUpdateAllWizard;
        _s.Installed.ShowUpdateAllAction = OpenUpdateAllWizard;

        _s.Browse.OpenCustomInstallWithFileAction = OpenCustomInstallWithFileAsync;
        _s.Installed.OpenCustomInstallWithFileAction = OpenCustomInstallWithFileAsync;
        _s.FileExplorer.OpenCustomInstallWithFileAction = OpenCustomInstallWithFileAsync;

        _s.FileExplorer.ShowConfirmAction = async (title, message, confirmText, cancelText) =>
            await ShowConfirmAsync(title, message, confirmText ?? Loc.T("Ui.Ok"), cancelText ?? Loc.T("Ui.Cancel"), null, null);

        _s.Tools.ShowConfirmAsync = ShowConfirmWideAsync;
        _s.Settings.ShowConfirmAsync = ShowConfirmWideAsync;
        _s.Settings.ReconfigureCredentialsRequested = ReconfigureCredentialsAsync;

        Logger.Debug("Creating InspectorView");
        var agentService = new XrayAgentService();
        var inspectorViewModel = new InspectorViewModel(Auth, agentService);
        inspectorViewModel.ShowConnectAction = _s.Main.ShowConnectAction;
        inspectorViewModel.ShowGuideAction = () =>
        {
            Process.Start(new ProcessStartInfo(AppUrls.InspectorDocs) { UseShellExecute = true });
        };
        inspectorViewModel.ShowConfirmAsync = ShowConfirmWideAsync;
        inspectorViewModel.ShowSaveFileDialogAsync = async suggestedName =>
        {
            var topLevel = TopLevel.GetTopLevel(_main);
            if (topLevel is null) return null;
            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = suggestedName
            });
            return file?.TryGetLocalPath();
        };
        inspectorViewModel.ShowInputPromptAsync = async (title, message, defaultValue, iconUri) =>
        {
            var dlg = new InputDialog(title, message, defaultValue, iconUri);
            await dlg.ShowDialog(_main);
            return dlg.Value;
        };
        inspectorViewModel.OpenCustomInstallWithFileAction = OpenCustomInstallWithFileAsync;
        var inspectorView = new InspectorView { DataContext = inspectorViewModel };

        Logger.Debug("Creating SettingsView");
        var settingsView = new SettingsView { DataContext = _s.Settings };
        Logger.Debug("Creating LogsView");
        var logs = new LogsViewModel();
        var logsView = new LogsView { DataContext = logs };

        _main.ViewCarousel.Items.Add(browseView);
        _main.ViewCarousel.Items.Add(installedView);
        _main.ViewCarousel.Items.Add(fileExplorerView);
        _main.ViewCarousel.Items.Add(toolsView);
        _main.ViewCarousel.Items.Add(inspectorView);
        _main.ViewCarousel.Items.Add(settingsView);
        _main.ViewCarousel.Items.Add(logsView);

        var wasForeground = false;
        void UpdateForeground()
        {
            var foreground = IsForeground;
            if (foreground == wasForeground)
                return;

            wasForeground = foreground;
            logs.SetRefreshEnabled(foreground);
            _s.Browse.SetConnectionRefreshEnabled(foreground);
            if (foreground)
            {
                _s.Update.Start();
                _ = _s.Update.ScanAsync();
                if (_s.Main.IsInstalledActive)
                {
                    _s.Installed.StartPolling();
                    if (Auth.IsConnected)
                        _ = _s.Installed.RefreshPackagesCommand.ExecuteAsync(null);
                }
                if (Auth.IsConnected && !SettingsService.Current.RelayOnboardingCompleted)
                    _ = TryAutoShowRelayOnboardingAsync();
            }
            else
            {
                _s.Installed.StopPolling();
                _s.Update.Stop();
            }
        }

        _main.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty)
                UpdateForeground();
        };
        logs.SetRefreshEnabled(false);
        _s.Browse.SetConnectionRefreshEnabled(false);
        UpdateForeground();
    }

    private bool IsForeground => _main.IsVisible && _main.WindowState != WindowState.Minimized;

    /// <summary>First-run wizard and undecryptable-password reconfiguration prompt.</summary>
    public async Task RunStartupAsync()
    {
        if (!SettingsService.Current.XboxConnection.IsConfigured)
        {
            using var wizardVm = new SetupWizardViewModel(Auth, Package, _s.Install, isDesktop: true)
            {
                SettingsChanged = _s.Settings.RefreshFromStorage
            };
            var wizardWin = new SetupWizardWindow { DataContext = wizardVm };
            wizardVm.CloseAction = () => wizardWin.Close();
            _setupWizardOpen = true;
            try
            {
                await wizardWin.ShowDialog(_main);
            }
            finally
            {
                _setupWizardOpen = false;
            }

            if (Auth.IsConnected)
            {
                _s.Main.IsXboxConnected = true;
                _s.Main.ConnectionStatusText = Loc.T("Ui.Connected");
            }
        }

        if (!string.IsNullOrEmpty(SettingsService.Current.XboxConnection.EncryptedPassword)
            && !CryptoService.TryDeobfuscate(SettingsService.Current.XboxConnection.EncryptedPassword, out _))
        {
            var pvm = new ConfirmViewModel(
                Loc.T("Ui.StoredPasswordUnavailableTitle"),
                Loc.T("Ui.StoredPasswordUnavailableMessage"),
                Loc.T("Ui.Reconfigure"), Loc.T("Ui.NotNow"));
            var pwin = new ConfirmWindow { DataContext = pvm };
            await pwin.ShowDialog(_main);
            if (pvm.Confirmed && _s.Settings.ReconfigureCredentialsRequested is not null)
                await _s.Settings.ReconfigureCredentialsRequested();
        }

        if (SettingsService.Current.XboxConnection.IsConfigured
            && !SettingsService.Current.RelayOnboardingCompleted)
        {
            await ShowRelayOnboardingAsync(initialStep: 0);
        }
    }

    private void OnXboxConnectionChangedForRelayOnboarding(bool connected)
    {
        if (!connected || _setupWizardOpen || SettingsService.Current.RelayOnboardingCompleted) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = TryAutoShowRelayOnboardingAsync());
    }

    private async Task TryAutoShowRelayOnboardingAsync()
    {
        if (_relayOnboardingOpen || _connectDialogOpen || _setupWizardOpen || !IsForeground || !Auth.IsConnected
            || SettingsService.Current.RelayOnboardingCompleted)
            return;

        // Brief pause so the Connect dialog finishes closing cleanly first.
        await Task.Delay(350);
        if (_relayOnboardingOpen || _connectDialogOpen || _setupWizardOpen || !IsForeground || !Auth.IsConnected
            || SettingsService.Current.RelayOnboardingCompleted)
            return;

        await ShowRelayOnboardingAsync(initialStep: 0);
    }

    private async Task ShowRelayOnboardingAsync(int initialStep = 0)
    {
        if (_relayOnboardingOpen) return;
        _relayOnboardingOpen = true;
        try
        {
            using var vm = new RelayOnboardingViewModel(Auth, Package, _s.Install, _s.Relay, isDesktop: true, initialStep: initialStep);
            vm.DesktopStartupSettingsChanged = () => _s.Settings.RefreshFromStorage();
            var win = new RelayOnboardingWindow { DataContext = vm };
            vm.CloseAction = () => win.Close();
            await win.ShowDialog(_main);
            if (Auth.IsConnected)
            {
                _s.Main.IsXboxConnected = true;
                _s.Main.ConnectionStatusText = Loc.T("Ui.Connected");
            }
        }
        finally
        {
            _relayOnboardingOpen = false;
        }
    }

    private void WireBrowseDetail()
    {
        _s.Browse.ShowDetailAction = item =>
        {
            Logger.Info($"ShowDetailAction invoked for: {item.Name}");
            try
            {
                var detail = new ItemDetailWindow { DataContext = _s.Browse };
                Logger.Debug("ItemDetailWindow created");
                detail.Closed += (_, _) =>
                                {
                                    Logger.Debug("ItemDetailWindow closed — resetting SelectedItem");
                                    if (_s.Browse.InstallComplete && _s.Browse.InstallSuccess)
                                        _ = _s.Installed.RefreshPackagesCommand.ExecuteAsync(null);
                                    _s.Browse.SelectedInstalledPackage = null;
                                    _s.Browse.SelectedItem = null;
                                };
                _s.Browse.CloseDetailAction = () => detail.Close();
                Logger.Debug("Calling ShowDialog on ItemDetailWindow");
                detail.ShowDialog(_main);
                Logger.Debug("ShowDialog returned");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"Exception opening ItemDetailWindow for {item.Name}");
            }
        };
    }

    private void WireMainShell()
    {
        _s.Main.ShowAboutAction = () =>
        {
            var about = new AboutWindow();
            about.ShowDialog(_main);
        };

        _s.Main.ShowConnectAction = async () =>
        {
            var connVm = new ConnectionViewModel(Auth, Network) { AutoStartOnOpen = _s.Main.AutoStartNextConnect };
            _s.Main.AutoStartNextConnect = false;
            var connWindow = new ConnectionWindow { DataContext = connVm };
            _connectDialogOpen = true;
            try
            {
                await connWindow.ShowDialog(_main);
            }
            finally
            {
                _connectDialogOpen = false;
            }

            if (!connVm.IsSuccess && !connVm.IsCancelled)
            {
                var errDlg = new ErrorDialog(
                    Loc.T("Ui.ConnectionFailedTitle"),
                    Loc.T("Ui.ConnectionFailedDescription"),
                    Loc.T("Ui.ConnectionFailedDetails"),
                    ErrorDialogType.Warn);
                await errDlg.ShowDialog(_main);
            }
            else if (connVm.IsSuccess && Auth.IsConnected && !SettingsService.Current.RelayOnboardingCompleted)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = TryAutoShowRelayOnboardingAsync());
            }

            return connVm.IsSuccess;
        };
    }

    private async Task<bool> ShowConnectDialogAsync()
    {
        var connVm = new ConnectionViewModel(Auth, Network);
        var connWindow = new ConnectionWindow { DataContext = connVm };
        _connectDialogOpen = true;
        try
        {
            await connWindow.ShowDialog(_main);
        }
        finally
        {
            _connectDialogOpen = false;
        }

        if (connVm.IsSuccess && Auth.IsConnected && !SettingsService.Current.RelayOnboardingCompleted)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = TryAutoShowRelayOnboardingAsync());

        return connVm.IsSuccess;
    }

    private void WireRefresh()
    {
        _s.Browse.ShowRefreshDialogAsync = async () =>
        {
            var refreshVm = new RefreshViewModel(new CatalogApiService(), async () =>
            {
                await UIHelpers.RunOnUIAsync(async () =>
                {
                    await _s.Browse.LoadCatalogCommand.ExecuteAsync(null);
                });
            });
            var refreshWindow = new RefreshWindow { DataContext = refreshVm };
            await refreshWindow.ShowDialog(_main);
        };
    }

    private void WireExitConfirm()
    {
        var exitConfirmed = false;
        _main.Closing += async (_, e) =>
        {
            if (exitConfirmed || !_main.IsVisible || e.CloseReason == WindowCloseReason.OSShutdown) return;
            e.Cancel = true;
            var confirmVm = new ConfirmViewModel(
                Loc.T("Ui.ExitTitle"),
                Loc.T("Ui.ExitMessage"),
                Loc.T("Ui.ExitTitle"), Loc.T("Ui.Cancel"),
                "avares://XBVault/Assets/Views/ConfirmWindow/fluentui-collision-20.png",
                "avares://XBVault/Assets/Views/ConfirmWindow/confirmwindow-exit-48.png",
                isDestructive: true);
            var confirmWindow = new ConfirmWindow { DataContext = confirmVm };
            await confirmWindow.ShowDialog(_main);
            if (confirmVm.Confirmed)
            {
                exitConfirmed = true;
                _main.Close();
            }
        };
    }

    private void WireInstalledActions()
    {
        _s.Installed.ConfirmUninstallAsync = async pkg =>
        {
            var confirmVm = new ConfirmViewModel(
                Loc.T("Ui.UninstallPackageTitle"),
                Loc.F("Ui.UninstallPackageMessage", pkg.Name),
                Loc.T("Ui.Uninstall"), Loc.T("Ui.Cancel"),
                "avares://XBVault/Assets/Views/InstalledView/installed-uninstall-20.png",
                "avares://XBVault/Assets/Views/ErrorDialog/errordialog-trash-48.png",
                isDestructive: true);
            var confirmWindow = new ConfirmWindow { DataContext = confirmVm };
            await confirmWindow.ShowDialog(_main);
            return confirmVm.Confirmed;
        };

        _s.Installed.ConfirmAutostartAction = async (pkg, previousName) =>
        {
            var message = string.IsNullOrEmpty(previousName)
                ? Loc.F("Ui.AutostartMessage", pkg.Name)
                : Loc.F("Ui.AutostartReplaceMessage", previousName, pkg.Name);
            var confirmVm = new ConfirmViewModel(
                Loc.T("Ui.AutostartTitle"),
                message,
                Loc.T("Ui.Enable"), Loc.T("Ui.Cancel"),
                "avares://XBVault/Assets/Views/InstalledView/installed-autostart-20.png",
                "avares://XBVault/Assets/Views/InstalledView/installed-autostart-48.png");
            var confirmWindow = new ConfirmWindow { DataContext = confirmVm };
            await confirmWindow.ShowDialog(_main);
            return confirmVm.Confirmed;
        };

        _s.Installed.NotifyAutostartAction = message =>
        {
            _s.Notifications.Notify(
                Loc.T("Ui.AutostartNotificationTitle"),
                message,
                "avares://XBVault/Assets/Views/InstalledView/installed-autostart-16.png");
        };

        _s.Tools.ShowConnectAction = ShowConnectDialogAsync;
        _s.FileExplorer.ShowConnectAction = ShowConnectDialogAsync;
        _s.Installed.ShowConnectAction = ShowConnectDialogAsync;

        _s.Installed.ShowErrorAction = async (title, description, details) =>
        {
            var errDlg = new ErrorDialog(title, description, details, ErrorDialogType.Warn);
            await errDlg.ShowDialog(_main);
        };

        _s.Installed.ShowErrorWithConnectAction = async (title, description, details, connectAction) =>
        {
            var errDlg = new ErrorDialog(title, description, details, ErrorDialogType.Warn)
            {
                ConnectAction = connectAction
            };
            await errDlg.ShowDialog(_main);
        };
    }

    private void WireBrowseDetailActions()
    {
        _s.Installed.ResolveBannerAsync = pkg => _s.Browse.FindThumbnailByPackageAsync(pkg);
        _s.Installed.ResolveCatalogMatchFunc = pkg => _s.VersionChecker.ResolveCatalogMatch(pkg);
        _s.Installed.CheckOutdatedAsync = async pkg =>
        {
            var result = _s.Browse.FindCatalogMatch(pkg);
            return result;
        };
        _s.Installed.RescanUpdatesAction = () => _s.Update.ScanAsync();
        _s.Installed.ShowCatalogDetailAction = (pkg, catalogItem) =>
                {
                    _s.Browse.SelectedInstalledPackage = pkg;
                    _s.Browse.SelectedItem = catalogItem;
                };
        _s.Installed.ShowInstalledDetailAction = (pkg, match, isOutdated) =>
        {
            _s.Browse.SelectedInstalledPackage = pkg;
            _s.Browse.SelectedItem = match;
        };
        _s.Installed.ReinstallInstallAction = pkg =>
        {
            var (match, _) = _s.Browse.FindCatalogMatch(pkg);
            if (match is not null)
                _s.Browse.SelectedItem = match;
            _s.Browse.SelectedInstalledPackage = pkg;
            _s.Browse.InstallSelectedCommand.Execute(null);
        };

        _s.Browse.ShowConnectAction = async () =>
        {
            if (!SettingsService.Current.XboxConnection.IsConfigured)
            {
                if (_s.Settings.ReconfigureCredentialsRequested is not null)
                    await _s.Settings.ReconfigureCredentialsRequested();
                if (!Auth.IsConfigured)
                    return false;
            }
            // The user already clicked Connect in the detail view: open the
            // dialog and start dialing right away (one-shot flag).
            _s.Main.AutoStartNextConnect = true;
            try
            {
                return await (_s.Main.ShowConnectAction?.Invoke() ?? Task.FromResult(false));
            }
            finally
            {
                _s.Main.AutoStartNextConnect = false;
            }
        };
        _s.Installed.ConfirmReinstallAsync = async pkg =>
        {
            var confirmVm = new ConfirmViewModel(
                            Loc.T("Ui.ConfirmReinstallTitle"),
                            Loc.F("Ui.ConfirmReinstallMessage", pkg.Name),
                            Loc.T("Ui.Reinstall"), Loc.T("Ui.Cancel"),
                            "avares://XBVault/Assets/Views/InstalledView/installed-update-20.png",
                            "avares://XBVault/Assets/Views/InstalledView/installed-update-100.png",
                            isDestructive: true);
            var confirmWindow = new ConfirmWindow { DataContext = confirmVm };
            await confirmWindow.ShowDialog(_main);
            return confirmVm.Confirmed;
        };
        _s.Browse.ConfirmUninstallAsync = async pkg =>
        {
            var confirmVm = new ConfirmViewModel(
                            Loc.T("Ui.ConfirmUninstallTitle"),
                            Loc.F("Ui.ConfirmUninstallMessage", pkg.Name),
                            Loc.T("Ui.Uninstall"), Loc.T("Ui.Cancel"),
                            "avares://XBVault/Assets/Views/InstalledView/installed-uninstall-20.png",
                            "avares://XBVault/Assets/Views/InstalledView/installed-uninstall-100.png",
                            isDestructive: true);
            var confirmWindow = new ConfirmWindow { DataContext = confirmVm };
            await confirmWindow.ShowDialog(_main);
            return confirmVm.Confirmed;
        };
        _s.Browse.ReinstallFromDetailAction = pkg =>
            _s.Installed.ReinstallPackageCommand.ExecuteAsync(pkg);
        _s.Browse.ConfirmMigrationAsync = async (item, oldPkg) =>
        {
            var oldId = oldPkg.PackageFamilyName ?? oldPkg.Name;
            var newId = item.PackageIdentity?.Name ?? item.Name;
            var backupDir = _s.Migration.GetBackupDirectory(item.Id);
            var confirmVm = new ConfirmViewModel(
                Loc.T("Ui.UpdateMigrateTitle"),
                Loc.F("Ui.UpdateMigrateMessageDesktop", item.Name, oldId, newId, backupDir),
                Loc.T("Ui.UpdateAndMigrate"), Loc.T("Ui.Cancel"),
                "avares://XBVault/Assets/Views/InstalledView/installed-update-20.png",
                "avares://XBVault/Assets/Views/InstalledView/installed-update-100.png");
            var confirmWindow = new ConfirmWindow { DataContext = confirmVm };
            await confirmWindow.ShowDialog(_main);
            return (confirmVm.Confirmed, CopyExistingData: true, AllowSwap: false);
        };
        _s.Browse.ConfirmSwapMigrationAsync = async (item, oldPkg) =>
        {
            var oldName = oldPkg.DisplayName ?? oldPkg.Name;
            var oldId = oldPkg.PackageFamilyName ?? oldPkg.Name;
            var backupDir = _s.Migration.GetBackupDirectory(item.Id);
            var confirmVm = new ConfirmViewModel(
                Loc.T("Ui.SwapMigrationTitle"),
                Loc.F("Ui.SwapMigrationMessageDesktop", item.Name, oldName, oldId, backupDir),
                Loc.T("Ui.BackupAndSwap"), Loc.T("Ui.Cancel"),
                "avares://XBVault/Assets/Views/InstalledView/installed-update-20.png",
                "avares://XBVault/Assets/Views/InstalledView/installed-update-100.png",
                isDestructive: true);
            var confirmWindow = new ConfirmWindow { DataContext = confirmVm };
            await confirmWindow.ShowDialog(_main);
            return confirmVm.Confirmed;
        };
    }

    private void WireToolsActions()
    {
        _s.Tools.ShowScreenshotAction = () =>
        {
            var vm = new ScreenshotViewModel(_s.System);
            vm.SaveScreenshotDialog = async stream =>
            {
                try
                {
                    var file = await _main.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        DefaultExtension = "png",
                        FileTypeChoices =
                        [
                            new FilePickerFileType(Loc.T("Ui.PngImageFileType")) { Patterns = ["*.png"] }
                        ]
                    });
                    if (file is null) return null;
                    await using var writeStream = await file.OpenWriteAsync();
                    await stream.CopyToAsync(writeStream);
                    return file.Name;
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "SaveScreenshot failed");
                    return null;
                }
            };
            var win = new ScreenshotWindow { DataContext = vm };
            win.ShowDialog(_main);
        };

        _s.Tools.ShowSystemInfoAction = () =>
        {
            var vm = new SystemInfoViewModel(Auth, _s.System);
            var win = new SystemInfoWindow { DataContext = vm };
            win.ShowDialog(_main);
        };

        _s.Tools.OpenLoopbackExemptAction = () => OpenLoopbackExemptWizard(quickMode: false);
        _s.Tools.OpenLoopbackExemptQuickAction = () => OpenLoopbackExemptWizard(quickMode: true);

        _s.Tools.ShowProcessesAction = () =>
        {
            var vm = new ProcessesViewModel(_s.Process);
            var win = new ProcessesWindow { DataContext = vm };
            win.ShowDialog(_main);
        };

        _s.Tools.ShowNetworkInfoAction = () =>
        {
            var vm = new NetworkInfoViewModel(Network);
            var win = new NetworkInfoWindow { DataContext = vm };
            win.ShowDialog(_main);
        };

        _s.Tools.ShowPerformanceAction = () =>
        {
            var vm = new PerformanceViewModel(Auth, _s.Performance);
            var win = new PerformanceWindow { DataContext = vm };
            win.ShowDialog(_main);
        };

        _s.Tools.ShowCrashDataAction = () =>
        {
            var vm = new CrashDataViewModel(Auth, _s.System);
            var win = new CrashDataWindow { DataContext = vm };
            win.ShowDialog(_main);
        };

        _s.Tools.ShowUsbPermissionAction = () =>
        {
            var vm = new UsbPermissionViewModel();
            var win = new UsbPermissionWindow { DataContext = vm };
            vm.CloseAction = () => win.Close();
            win.Opened += async (_, _) =>
            {
                await vm.LoadDrivesCommand.ExecuteAsync(null);
            };
            win.ShowDialog(_main);
        };

        _s.Tools.ShowInfoAsync = async (title, desc, details) =>
        {
            var dlg = new ErrorDialog(title, desc, details, ErrorDialogType.Info);
            await dlg.ShowDialog(_main);
        };
    }

    private void OpenLoopbackExemptWizard(bool quickMode)
    {
        var vm = new LoopbackExemptViewModel(Auth, _s.Sftp, Package, quickMode);
        var win = new LoopbackExemptWindow { DataContext = vm };
        vm.OpenProjectLinkAction = () =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(LoopbackExemptViewModel.XFilesProjectUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "OpenLoopbackExemptWizard: failed to open X-Files project link");
            }
        };
        vm.CloseAction = win.Close;
        win.Opened += async (_, _) => await vm.LoadCommand.ExecuteAsync(null);
        win.ShowDialog(_main);
    }

    private void OpenUpdateAllWizard()
    {
        if (!Auth.IsConnected)
        {
            var errDlg = new ErrorDialog(
                Loc.T("Ui.NotConnectedTitle"),
                Loc.T("Ui.NotConnectedUpdateMessage"),
                Loc.T("Ui.NotConnectedDesktopDetails"),
                ErrorDialogType.Warn);
            errDlg.ConnectAction = () => _s.Main.ConnectCommand.ExecuteAsync(null);
            errDlg.ShowDialog(_main);
            return;
        }

        var vm = new UpdateAllWizardViewModel(Auth, Package, _s.Install, _s.VersionChecker);
        vm.OnUpdatesCompleted = () =>
        {
            _ = _s.Installed.RefreshPackagesCommand.ExecuteAsync(null);
            _ = _s.Browse.UpdateInstalledBadgesAsync();
            _ = _s.Update.ScanAsync();
        };
        var win = new UpdateAllWizardWindow { DataContext = vm };
        vm.CloseAction = () => win.Close();
        win.Opened += async (_, _) => await vm.ScanCommand.ExecuteAsync(null);
        win.Closed += (_, _) => vm.Dispose();
        win.ShowDialog(_main);
    }

    private void OpenCustomInstall()
    {
        if (!Auth.IsConnected)
        {
            var errDlg = new ErrorDialog(
                Loc.T("Ui.NotConnectedTitle"),
                Loc.T("Ui.NotConnectedCustomInstallMessage"),
                Loc.T("Ui.NotConnectedDesktopDetails"),
                ErrorDialogType.Warn);
            errDlg.ConnectAction = () => _s.Main.ConnectCommand.ExecuteAsync(null);
            errDlg.ShowDialog(_main);
            return;
        }
        var vm = new CustomInstallViewModel(Package, _s.Install, _s.VersionChecker);
        vm.OnInstallComplete = () => _s.Installed.RefreshPackagesCommand.Execute(null);
        vm.PickFileAsync = PickMainPackageAsync;
        vm.PickDependencyFilesAsync = PickDependencyFilesAsync;
        var win = new CustomInstallWindow { DataContext = vm };
        vm.CloseAction = () => win.Close();
        win.Closed += (_, _) => vm.Dispose();
        win.ShowDialog(_main);
    }

    private async Task OpenCustomInstallWithFileAsync(string filePath)
    {
        if (!Auth.IsConnected)
        {
            var errDlg = new ErrorDialog(
                Loc.T("Ui.NotConnectedTitle"),
                Loc.T("Ui.NotConnectedCustomInstallMessage"),
                Loc.T("Ui.NotConnectedDesktopDetails"),
                ErrorDialogType.Warn);
            errDlg.ConnectAction = () => _s.Main.ConnectCommand.ExecuteAsync(null);
            await errDlg.ShowDialog(_main);
            return;
        }
        var vm = new CustomInstallViewModel(Package, _s.Install, _s.VersionChecker);
        vm.PickFileAsync = () => Task.FromResult<string?>(null);
        vm.PickDependencyFilesAsync = PickDependencyFilesAsync;
        vm.SourcePath = filePath;
        var win = new CustomInstallWindow { DataContext = vm };
        vm.CloseAction = () => win.Close();
        win.Closed += (_, _) => vm.Dispose();
        win.Opened += async (_, _) =>
        {
            await vm.AnalyzeCommand.ExecuteAsync(null);
        };
        await win.ShowDialog(_main);
        _s.Installed.RefreshPackagesCommand.Execute(null);
    }

    private async Task<string?> PickMainPackageAsync()
    {
        try
        {
            var files = await _main.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T("Ui.SelectPackageTitle"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(Loc.T("Ui.PackageFilesType"))
                    {
                        Patterns = ["*.appx", "*.msix", "*.appxbundle", "*.msixbundle", "*.zip"]
                    }
                ]
            });
            return files is { Count: > 0 } ? files[0].TryGetLocalPath() : null;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "CustomInstall file picker failed");
            return null;
        }
    }

    private async Task<string[]?> PickDependencyFilesAsync()
    {
        try
        {
            var files = await _main.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T("Ui.SelectDependenciesTitle"),
                AllowMultiple = true,
                FileTypeFilter =
                [
                    new FilePickerFileType(Loc.T("Ui.PackageFilesType"))
                    {
                        Patterns = ["*.appx", "*.msix", "*.appxbundle", "*.msixbundle", "*.zip"]
                    }
                ]
            });
            return files?.Select(f => f.TryGetLocalPath())
                         .Where(p => p is not null)
                         .Cast<string>()
                         .ToArray();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "CustomInstall dependency picker failed");
            return null;
        }
    }

    private Task<bool> ShowConfirmWideAsync(string title, string message, string confirmText, string cancelText, string? iconSource, string? messageIconSource)
        => ShowConfirmAsync(title, message, confirmText, cancelText, iconSource, messageIconSource);

    private async Task<bool> ShowConfirmAsync(string title, string message, string confirmText, string cancelText, string? iconSource, string? messageIconSource)
    {
        var vm = new ConfirmViewModel(title, message, confirmText, cancelText, iconSource, messageIconSource);
        var win = new ConfirmWindow { DataContext = vm };
        await win.ShowDialog(_main);
        return vm.Confirmed;
    }

    private async Task ReconfigureCredentialsAsync()
    {
        using var wizardVm = new SetupWizardViewModel(Auth, Package, _s.Install, isDesktop: true)
        {
            SettingsChanged = _s.Settings.RefreshFromStorage
        };
        var wizardWin = new SetupWizardWindow { DataContext = wizardVm };
        wizardVm.CloseAction = () => wizardWin.Close();
        _setupWizardOpen = true;
        try
        {
            await wizardWin.ShowDialog(_main);
        }
        finally
        {
            _setupWizardOpen = false;
        }
        if (wizardVm.WasCompleted)
            _s.Settings.RefreshFromStorage();
        if (Auth.IsConnected)
        {
            _s.Main.IsXboxConnected = true;
            _s.Main.ConnectionStatusText = Loc.T("Ui.Connected");
        }
    }
}
