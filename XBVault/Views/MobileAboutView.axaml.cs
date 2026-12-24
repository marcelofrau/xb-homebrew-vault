using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using XBVault.Helpers;
using XBVault.Services;

namespace XBVault.Views;

public partial class MobileAboutView : UserControl
{
    private static readonly string RevivesUrl = AppUrls.DiscordRevives;
    private static readonly string XboxHubUrl = AppUrls.DiscordXboxHub;
    private static readonly string ErUrl = AppUrls.DiscordEmuRevival;

    private Action? _onBack;

    public MobileAboutView()
    {
        InitializeComponent();
        VersionText.Text = BuildInfo.DisplayVersion;
        TitleBar.BackClicked += (_, _) => _onBack?.Invoke();
        AttachedToVisualTree += OnAttached;
        RootSurface.AddHandler(PointerPressedEvent, OnSurfacePointerPressed, RoutingStrategies.Tunnel);
    }

    private void OnSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        RippleLayer.TriggerRipple(e.GetPosition(RippleLayer));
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

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        // Commented out — device handles insets automatically
    }

    public void SetOnBack(Action onBack) => _onBack = onBack;

    private void OnBackClick(object? sender, RoutedEventArgs e) => _onBack?.Invoke();

    private void OnChangelogClick(object? sender, RoutedEventArgs e)
    {
        PlatformHelper.OpenUrl(AppUrls.GitHubReleases);
    }

    private void OnDiscordClick(object? sender, RoutedEventArgs e)
    {
        // Flyout opens automatically from AXAML
    }

    private void OnDiscordRevives(object? sender, RoutedEventArgs e)
    {
        PlatformHelper.OpenUrl(RevivesUrl);
    }

    private void OnDiscordXboxHub(object? sender, RoutedEventArgs e)
    {
        PlatformHelper.OpenUrl(XboxHubUrl);
    }

    private void OnDiscordEr(object? sender, RoutedEventArgs e)
    {
        PlatformHelper.OpenUrl(ErUrl);
    }

    private void OnErLinkClick(object? sender, RoutedEventArgs e)
    {
        PlatformHelper.OpenUrl(AppUrls.EmulationRevival);
    }

    private void OnProjectLinkClick(object? sender, RoutedEventArgs e)
    {
        PlatformHelper.OpenUrl(AppUrls.GitHubRepo);
    }
}

