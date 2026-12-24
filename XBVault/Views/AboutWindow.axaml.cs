#nullable enable
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using XBVault.Helpers;
using XBVault.Services;

namespace XBVault.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = BuildInfo.DisplayVersion;
        Opened += (_, _) => Logger.Debug("AboutWindow opened");
        Opened += (_, _) => WindowFitHelper.ApplyScale(this, SettingsService.Current.UiScale);

        RootSurface.AddHandler(PointerPressedEvent, OnSurfacePointerPressed, RoutingStrategies.Tunnel);
    }

    private void OnSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var pos = e.GetPosition(RippleLayer);
        RippleLayer.TriggerRipple(pos);
    }

    private async void OnEmblemPressed(object? sender, PointerPressedEventArgs e)
    {
        var center = EmblemIcon.TranslatePoint(new Point(EmblemIcon.Bounds.Width * 0.5, EmblemIcon.Bounds.Height * 0.5), RippleLayer)
                     ?? e.GetPosition(RippleLayer);
        RippleLayer.TriggerBurst(center);

        EmblemIcon.Classes.Add("pulse");
        await Task.Delay(180);
        EmblemIcon.Classes.Remove("pulse");
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Logger.Trace("AboutWindow closed");
        Close();
    }

    private void OnErLinkClick(object? sender, RoutedEventArgs e)
    {
        Logger.Info("Opening Emulation Revival website from About window");
        PlatformHelper.OpenUrl(AppUrls.EmulationRevival);
    }

    private void OnProjectLinkClick(object? sender, RoutedEventArgs e)
    {
        Logger.Info("Opening project GitHub from About window");
        PlatformHelper.OpenUrl(AppUrls.GitHubRepo);
    }

    private void OnChangelogClick(object? sender, RoutedEventArgs e)
    {
        Logger.Info("Opening releases page from About window");
        PlatformHelper.OpenUrl(AppUrls.GitHubReleases);
    }
}
