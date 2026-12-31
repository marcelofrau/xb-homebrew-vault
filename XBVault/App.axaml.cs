#nullable enable
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using XBVault.Helpers;
using XBVault.Models;
using XBVault.Services;
using XBVault.Views;

namespace XBVault;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        SetupGlobalExceptionHandling();

        Logger.Init();
        Logger.WriteSessionHeader();

        if (AppBoot.PreFlightReport is { } report)
            LogPreFlight(report);

        // Initialize localization from saved preference before constructing any views
        LocalizationService.Instance.Initialize(SettingsService.Current.Language);

        // Apply saved log level from settings
        var savedLevel = SettingsService.Current.MinLogLevel;
        Logger.MinLevel = savedLevel switch
        {
            "Trace" => LogLevel.Trace,
            "Debug" => LogLevel.Debug,
            "Info" => LogLevel.Info,
            "Warn" => LogLevel.Warn,
            "Error" => LogLevel.Error,
            "Fatal" => LogLevel.Fatal,
            _ => LogLevel.Info
        };
        Logger.Debug($"Log level initialized to {savedLevel}");

        if (ApplicationLifetime is IActivityApplicationLifetime)
            Logger.MinLevel = LogLevel.Trace;

        LogGpuInfo();

        Logger.Info("Application initialized");

        if (ApplicationLifetime is IActivityApplicationLifetime activity)
        {
            // Android: root panel holds splash initially, swaps to main after init
            Logger.Debug($"Android: IActivityApplicationLifetime detected @ {DateTime.Now:HH:mm:ss.fff}");
            var rootPanel = new Panel();
            var splash = new MobileSplashView();
            rootPanel.Children.Add(splash);
            Logger.Debug($"Android: splash added to rootPanel @ {DateTime.Now:HH:mm:ss.fff}");
            activity.MainViewFactory = () =>
            {
                Logger.Debug($"Android: MainViewFactory called @ {DateTime.Now:HH:mm:ss.fff}");
                return rootPanel;
            };
            Logger.Debug($"Android: MainViewFactory set, launching init @ {DateTime.Now:HH:mm:ss.fff}");

            var services = AppServices.Create();
            services.Initialize();
            SftpEntry.IconViewFolder = "MobileFileExplorer";
            SftpEntry.IconFilePrefix = "mobilefileexplorer";
            SftpEntry.IconSizeSuffix = "32";

            _ = InitAndroidAfterSplashAsync(rootPanel, splash, services);
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = AppServices.Create(deferCacheInfo: true);
            var monitorCancellation = new CancellationTokenSource();
            desktop.Exit += (_, _) =>
            {
                monitorCancellation.Cancel();
                monitorCancellation.Dispose();
                services.Update.Stop();
                services.BackgroundTasks.Stop();
                services.Relay.Dispose();
            };

            var startHidden = AppBoot.StartedAtLogin || SettingsService.Current.StartDesktopInTray;
            SplashWindow? splash = null;
            if (!startHidden)
            {
                splash = new SplashWindow();
                desktop.MainWindow = splash;
                splash.Show();
            }

            InitDesktopAsync(desktop, splash, services, monitorCancellation.Token)
                .FireAndForget("Desktop startup");
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void LogPreFlight(PreFlightReport report)
    {
        if (report.SettingsReset)
            Logger.Warn("Pre-flight: settings were corrupted, reset to defaults");
        if (report.CacheCleared)
            Logger.Warn("Pre-flight: cache was corrupted or incompatible, cleared");
        if (report.LogDirUnavailable)
            Logger.Warn("Pre-flight: log directory unavailable, file logging disabled");
        foreach (var warning in report.Warnings)
            Logger.Warn($"Pre-flight: {warning}");
        foreach (var error in report.Errors)
            Logger.Error($"Pre-flight error: {error}");
    }

    private static void SetupGlobalExceptionHandling()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            Logger.Fatal(ex ?? new InvalidOperationException("Unknown"), "AppDomain unhandled exception");
            ShowErrorDialogSafe(Loc.T("App.FatalErrorTitle"), Loc.T("App.FatalErrorDescription"), ex?.ToString() ?? Loc.T("App.UnknownError"), ErrorDialogType.Error);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Logger.Error(e.Exception, "Unobserved task exception");
            ShowErrorDialogSafe(Loc.T("App.TaskErrorTitle"), Loc.T("App.TaskErrorDescription"), e.Exception.ToString(), ErrorDialogType.Error);
            e.SetObserved();
        };

        if (Dispatcher.UIThread is { } dispatcher)
        {
            dispatcher.UnhandledException += (_, e) =>
            {
                Logger.Error(e.Exception, "Dispatcher unhandled exception");
                ShowErrorDialogSafe(Loc.T("App.UiErrorTitle"), Loc.T("App.UiErrorDescription"), e.Exception.ToString(), ErrorDialogType.Error);
                e.Handled = true;
            };
        }
    }

    internal static void ShowErrorDialogSafe(string title, string description, string details, ErrorDialogType type)
    {
        Logger.Error($"{title}: {description}\n{details}");

        try
        {
            _ = UIHelpers.RunOnUIAsync(async () =>
            {
                try
                {
                    if (Application.Current?.ApplicationLifetime is IActivityApplicationLifetime)
                    {
                        var mobileDlg = new MobileErrorDialogView
                        {
                            DataContext = new MobileErrorDialogViewModel
                            {
                                Title = title,
                                Description = description,
                                Details = details,
                                DialogType = type
                            }
                        };
                        mobileDlg.OkClicked += (_, _) =>
                        {
                            if (TopLevel.GetTopLevel(mobileDlg)?.Content is Panel panel)
                                panel.Children.Remove(mobileDlg);
                        };
                        if (TopLevel.GetTopLevel(mobileDlg)?.Content is Panel targetPanel)
                            targetPanel.Children.Add(mobileDlg);
                        return;
                    }

                    var owner = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
                    var dlg = new ErrorDialog(title, description, details, type);
                    if (owner is not null)
                        await dlg.ShowDialog(owner);
                    else
                        dlg.Show();
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "ShowErrorDialogSafe: failed to show dialog");
                }
            });
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "ShowErrorDialogSafe: outer dispatch failed");
        }
    }

    private async Task InitDesktopAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        SplashWindow? splash,
        AppServices services,
        CancellationToken ct)
    {
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (ct.IsCancellationRequested)
            return;

        services.Settings.EnableDesktopStartupSettings();
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        var tray = new DesktopTray(this, desktop, services.Main, services.Relay, services.Notifications, CreateMainWindow);
        desktop.Exit += (_, _) => tray.Dispose();

        DesktopXboxConnectionMonitor.RunAsync(services.Auth, services.Main, services.Settings, ct)
            .FireAndForget("Desktop Xbox connection monitor");

        if (splash is not null)
        {
            tray.OpenWindow();
            splash.Close();
        }
        AppBoot.ApplyPendingDesktopActivation();

        MainWindow CreateMainWindow()
        {
            LogPreFlight(PreFlightChecker.CheckCache());
            services.Initialize();
            services.Settings.UpdateCacheInfo();
            var main = new MainWindow
            {
                DataContext = services.Main
            };

            var ui = new DesktopUiActions(services, main);
            ui.Wire();

            async void OnFirstOpen(object? sender, EventArgs e)
            {
                main.Opened -= OnFirstOpen;
                await Dispatcher.Yield(DispatcherPriority.Background);
                _ = services.Browse.LoadCatalogCommand.ExecuteAsync(null);
                await ui.RunStartupAsync();
                _ = CheckForUpdatesAsync(main);
            }

            main.Opened += OnFirstOpen;
            return main;
        }
    }

    private static async Task InitAndroidAfterSplashAsync(
        Panel rootPanel,
        MobileSplashView splash,
        AppServices services)
    {
        try
        {
            var splashLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            splash.Loaded += (_, _) => splashLoaded.TrySetResult();
            await splashLoaded.Task;
            await Dispatcher.Yield(DispatcherPriority.Background);

            Logger.Debug($"Android services initialized, switching to MobileMainWindow @ {DateTime.Now:HH:mm:ss.fff}");

            await UIHelpers.RunOnUIAsync(async () =>
            {
                var main = new MobileMainWindow();
                main.SetDataContext(services.Main);
                main.BrowseContent.DataContext = services.Browse;
                main.InstalledContent.DataContext = services.Installed;
                main.ToolsContent.DataContext = services.Tools;
                main.ExplorerContent.DataContext = services.FileExplorer;

                var ui = new MobileUiActions(services, main);
                ui.Wire();
                Logger.Debug("Android: UI wiring complete");

                rootPanel.Children.Remove(splash);
                rootPanel.Children.Add(main);

                Logger.Debug($"Android: MobileMainWindow loaded @ {DateTime.Now:HH:mm:ss.fff}");

                // Catalog kick, update check, first-run wizard and reconfig prompt
                await ui.RunStartupAsync();
            });
        }
        catch (Exception ex)
        {
            var fullMsg = ex.InnerException != null
                ? $"{ex.Message}\n\nInner: {ex.InnerException.Message}"
                : ex.Message;
            Logger.Error($"Android splash transition failed: {fullMsg}");
            // Still try to show something — replace splash with error
            await UIHelpers.RunOnUIAsync(async () =>
            {
                rootPanel.Children.Remove(splash);
                rootPanel.Children.Add(new TextBlock
                {
                    Text = Loc.F("App.AndroidInitFailed", fullMsg),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.Red),
                    FontSize = 12,
                    Margin = new Thickness(16),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center
                });
            });
        }
    }

    internal static async Task CheckForUpdatesAsync(Window? main = null)
    {
        try
        {
            if (!SettingsService.Current.CheckForUpdatesOnStartup)
            {
                Logger.Debug("Check for updates on startup disabled — skipping");
                return;
            }

            using var checker = new GitHubReleaseCheckerService();
            var release = await checker.CheckLatestReleaseAsync();
            if (release is null) return;
            if (!GitHubReleaseCheckerService.IsNewerVersion(release.TagName, BuildInfo.Version))
                return;

            var releaseUrl = release.HtmlUrl ?? AppUrls.GitHubReleases;
            Logger.Info($"Update available: {release.TagName} (current: {BuildInfo.Version})");

            if (Application.Current?.ApplicationLifetime is IActivityApplicationLifetime)
            {
                _ = UIHelpers.RunOnUIAsync(() =>
                {
                    var mobileDlg = new MobileErrorDialogView
                    {
                        DataContext = new MobileErrorDialogViewModel
                        {
                            Title = Loc.T("App.UpdateAvailableTitle"),
                            Description = Loc.F("App.UpdateAvailableDescription", release.TagName, BuildInfo.DisplayVersion),
                            Details = Loc.T("App.UpdateAvailableDetailsVisit"),
                            DialogType = ErrorDialogType.Info,
                            DownloadUrl = releaseUrl
                        }
                    };
                    mobileDlg.OkClicked += (_, _) =>
                    {
                        if (TopLevel.GetTopLevel(mobileDlg)?.Content is Panel panel)
                            panel.Children.Remove(mobileDlg);
                    };
                    if (TopLevel.GetTopLevel(mobileDlg)?.Content is Panel targetPanel)
                        targetPanel.Children.Add(mobileDlg);
                    return Task.CompletedTask;
                });
                return;
            }

            if (main is { IsVisible: false })
                return;

            var downloadUrl = GitHubReleaseCheckerService.GetZipDownloadUrl(
                release, System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier);
            var dlg = new ErrorDialog(
                Loc.T("App.UpdateAvailableTitle"),
                Loc.F("App.UpdateAvailableDescription", release.TagName, BuildInfo.DisplayVersion),
                downloadUrl is null
                    ? Loc.T("App.UpdateAvailableDetailsVisit")
                    : Loc.T("App.UpdateAvailableDetailsZip"),
                ErrorDialogType.Info)
            {
                DownloadLabel = downloadUrl is null ? Loc.T("App.OpenReleases") : Loc.T("App.DownloadZip")
            };
            dlg.DownloadAction = () =>
            {
                PlatformHelper.OpenUrl(downloadUrl ?? releaseUrl);
                dlg.Close();
                return Task.CompletedTask;
            };
            if (main is not null)
                await dlg.ShowDialog(main);
            else
                dlg.Show();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Auto-update check failed");
        }
    }

    private static void LogGpuInfo()
    {
        // Can't query the active renderer at App init in Avalonia 12.
        // The configured backend is logged here; actual GPU/software
        // fallback info is available once a TopLevel window exists.
        Logger.Debug("Rendering: Skia via ANGLE (D3D11), MaxGpuResourceSizeBytes=512MB, UseRegionDirtyRectClipping=true");
    }
}
