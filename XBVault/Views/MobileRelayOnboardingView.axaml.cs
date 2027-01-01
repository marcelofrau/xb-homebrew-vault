#nullable enable
using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Views;

public partial class MobileRelayOnboardingView : UserControl
{
    private RelayOnboardingViewModel? _vm;
    private readonly StackPanel _step0;
    private readonly StackPanel _step1;
    private readonly StackPanel _step2;

    private TextBlock _relayStatusText = null!;
    private TextBlock _xboxHeadline = null!;
    private TextBlock _xboxDesc = null!;
    private StackPanel _progressPanel = null!;
    private ProgressBar _progressBar = null!;
    private ProgressBar _fileProgressBar = null!;
    private TextBlock _progressPct = null!;
    private TextBlock _progressLabel = null!;
    private TextBlock _currentFileLabel = null!;
    private Border _errorBox = null!;
    private TextBlock _errorText = null!;
    private Button _installBtn = null!;
    private TextBlock _installBtnText = null!;
    private Button _launchBtn = null!;
    private TextBlock _launchStatus = null!;

    private static IBrush FindBrush(string key) => (IBrush)Application.Current!.FindResource(key)!;

    private static readonly Lazy<Bitmap> PowerOnIllustration = new(() =>
    {
        using var stream = AssetLoader.Open(new Uri(
            "avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-power-on-xbox.png"));
        return new Bitmap(stream);
    });

    private static readonly Lazy<Bitmap> RelayIllustration = new(() =>
    {
        using var stream = AssetLoader.Open(new Uri(
            "avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-relay-connection.png"));
        return new Bitmap(stream);
    });

    public event EventHandler? CloseRequested;

    public MobileRelayOnboardingView()
    {
        InitializeComponent();
        _step0 = BuildStep0();
        _step1 = BuildStep1();
        _step2 = BuildStep2();
    }

    public void SetViewModel(RelayOnboardingViewModel vm)
    {
        _vm = vm;
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.CloseAction = () => CloseRequested?.Invoke(this, EventArgs.Empty);

        Wizard.BackRequested += OnWizardBack;
        Wizard.CancelRequested += OnWizardCancel;
        Wizard.StepChanged += OnWizardStepChanged;
        Wizard.FinishClicked += OnWizardFinish;

        Wizard.InitSteps(
            Loc.T("RelayWizard.Title"),
            [Loc.T("RelayWizard.Step.WhatsNew"), Loc.T("RelayWizard.Step.RelayMode"), Loc.T("RelayWizard.Step.XboxApp")],
            stepIcons:
            [
                new("avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step0-20.png",
                    "avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step0-disabled-20.png"),
                new("avares://XBVault/Assets/Views/MainWindow/mainwindow-connect-32.png",
                    "avares://XBVault/Assets/Views/MainWindow/mainwindow-connect-32.png",
                    InactiveOpacity: 0.35),
                new("avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step1-20.png",
                    "avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step1-disabled-20.png")
            ]);
        Wizard.SetWizardTitle(Loc.T("RelayWizard.Title"));

        SyncUi();
        NavigateToStep(vm.CurrentStep);
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(SyncUi);
    }

    private void SyncUi()
    {
        if (_vm is null) return;
        _relayStatusText.Text = _vm.RelayStatusBanner;
        _xboxHeadline.Text = _vm.XboxAppHeadline;
        _xboxDesc.Text = _vm.XboxAppDescription;
        _progressPanel.IsVisible = _vm.ShowProgressPanel;
        _progressBar.Value = _vm.InstallProgress;
        _progressPct.Text = _vm.OverallProgressText;
        _fileProgressBar.Value = _vm.FileProgress;
        _fileProgressBar.IsIndeterminate = _vm.IsFileProgressIndeterminate;
        _progressLabel.Text = _vm.InstallStatusText;
        _currentFileLabel.Text = _vm.CurrentFile;
        _currentFileLabel.IsVisible = !string.IsNullOrEmpty(_vm.CurrentFile);
        _errorBox.IsVisible = _vm.ShowInstallError;
        _errorText.Text = _vm.ErrorMessage;
        _installBtn.IsVisible = _vm.ShowInstallAction;
        _installBtnText.Text = _vm.InstallButtonText;
        _launchBtn.IsVisible = _vm.ShowLaunchAction;
        _launchStatus.Text = _vm.LaunchStatusMessage;
        _launchStatus.IsVisible = !string.IsNullOrEmpty(_vm.LaunchStatusMessage);
        Wizard.SetNextButtonEnabled(_vm.CanFinish);
    }

    private void NavigateToStep(int step)
    {
        if (_vm is null) return;
        _vm.CurrentStep = step;

        switch (step)
        {
            case 0:
                Wizard.SetStepHero("setupwizard-welcome-48.png", Loc.T("RelayWizard.WelcomeHeading"), Loc.T("RelayWizard.WelcomeSubtitle"));
                Wizard.SetStepContent(0, _step0);
                Wizard.SetFinishMode(false);
                break;
            case 1:
                _vm.RefreshRelayLiveInfo();
                Wizard.SetStepHero("mainwindow-connect-32.png", Loc.T("RelayWizard.RelayHeading"), Loc.T("RelayWizard.Step.RelayMode"), folderOverride: "MainWindow");
                Wizard.SetStepContent(1, _step1);
                Wizard.SetFinishMode(false);
                break;
            default:
                Wizard.SetStepHero("mainwindow-xbox-80.png", Loc.T("RelayWizard.XboxAppHeading"), Loc.T("RelayWizard.Step.XboxApp"), folderOverride: "MainWindow");
                Wizard.SetStepContent(2, _step2);
                Wizard.SetFinishMode(true, Loc.T("Common.Finish"));
                _ = _vm.EnterInstallStepAsync();
                break;
        }
        Wizard.UpdateProgress();
        SyncUi();
    }

    private void OnWizardBack(object? sender, EventArgs e)
    {
        if (_vm is null || _vm.IsWorking) return;
        if (_vm.CurrentStep > 0) NavigateToStep(_vm.CurrentStep - 1);
    }

    private void OnWizardCancel(object? sender, EventArgs e)
    {
        _vm?.SkipCommand.Execute(null);
    }

    private void OnWizardStepChanged(object? sender, int step)
    {
        if (_vm is null || _vm.IsWorking) return;
        NavigateToStep(step);
    }

    private void OnWizardFinish(object? sender, EventArgs e)
    {
        if (_vm is null || _vm.IsWorking) return;
        if (_vm.CurrentStep < 2)
            NavigateToStep(_vm.CurrentStep + 1);
        else
            _vm.FinishCommand.Execute(null);
    }

    private static StackPanel BuildStep0()
    {
        var sp = new StackPanel { Spacing = 14 };

        sp.Children.Add(new Border
        {
            BorderBrush = FindBrush("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Image
            {
                Source = PowerOnIllustration.Value,
                MaxWidth = 336,
                MaxHeight = 189,
                Stretch = Stretch.Uniform
            }
        });

        sp.Children.Add(new TextBlock
        {
            Text = Loc.T("RelayWizard.Benefit1Desc"),
            FontSize = 13.5,
            Foreground = FindBrush("TextMutedBrush"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });

        sp.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.Parse("#14291A")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2D6A3E")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10),
            Child = new TextBlock
            {
                Text = Loc.T("RelayWizard.ReassuranceNote"),
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.Parse("#C8FCD4")),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            }
        });
        return sp;
    }

    private StackPanel BuildStep1()
    {
        var sp = new StackPanel { Spacing = 14 };
        sp.Children.Add(new TextBlock
        {
            Text = Loc.T("RelayWizard.RelayBody"),
            FontSize = 14,
            Foreground = FindBrush("TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        sp.Children.Add(new Border
        {
            BorderBrush = FindBrush("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Image
            {
                Source = RelayIllustration.Value,
                MaxWidth = 336,
                MaxHeight = 189,
                Stretch = Stretch.Uniform
            }
        });

        _relayStatusText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#C8FCD4")),
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        var guideBtn = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Content = new TextBlock
            {
                Text = Loc.T("RelayWizard.OpenOnlineGuide"),
                FontSize = 13,
                Foreground = FindBrush("AccentBrush"),
                TextDecorations = TextDecorations.Underline
            }
        };
        guideBtn.Click += (_, _) => _vm?.OpenGuideUrlCommand.Execute(null);
        sp.Children.Add(guideBtn);

        return sp;
    }

    private StackPanel BuildStep2()
    {
        var sp = new StackPanel { Spacing = 14 };
        sp.Children.Add(new TextBlock
        {
            Text = Loc.T("RelayWizard.XboxAppIntro"),
            FontSize = 14,
            Foreground = FindBrush("TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        _xboxHeadline = new TextBlock { FontSize = 16, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
        _xboxDesc = new TextBlock { FontSize = 13.5, Foreground = FindBrush("TextMutedBrush"), TextWrapping = TextWrapping.Wrap };

        _progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, Foreground = FindBrush("AccentBrush") };
        _fileProgressBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4, Foreground = new SolidColorBrush(Color.Parse("#6B8F2A")), IsIndeterminate = true };
        _progressLabel = new TextBlock { FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = FindBrush("AccentBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
        _progressPct = new TextBlock { FontSize = 12.5, FontWeight = FontWeight.Bold, Foreground = FindBrush("TextMutedBrush"), Margin = new Thickness(8, 0, 0, 0) };
        var progressHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        progressHeader.Children.Add(_progressLabel);
        Grid.SetColumn(_progressPct, 1);
        progressHeader.Children.Add(_progressPct);
        _currentFileLabel = new TextBlock { FontSize = 11.5, Foreground = FindBrush("TextDimBrush"), TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = false };
        _progressPanel = new StackPanel { Spacing = 6, IsVisible = false, Children = { progressHeader, _progressBar, _fileProgressBar, _currentFileLabel } };

        _errorText = new TextBlock { FontSize = 12.5, Foreground = new SolidColorBrush(Color.Parse("#FFCAC4")), TextWrapping = TextWrapping.Wrap };
        _errorBox = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#3B1818")),
            BorderBrush = new SolidColorBrush(Color.Parse("#D9534F")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            IsVisible = false,
            Child = _errorText
        };

        _installBtnText = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        _installBtn = new Button
        {
            Classes = { "Accent" },
            Padding = new Thickness(18, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = _installBtnText
        };
        _installBtn.Click += (_, _) => _vm?.InstallOrUpdateCommand.Execute(null);

        _launchBtn = new Button
        {
            Padding = new Thickness(18, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = new TextBlock { Text = Loc.T("RelayWizard.LaunchXboxAppBtn"), FontSize = 14, FontWeight = FontWeight.SemiBold }
        };
        _launchBtn.Click += (_, _) => _vm?.LaunchXboxAppCommand.Execute(null);

        _launchStatus = new TextBlock
        {
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.Parse("#C8FCD4")),
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        var card = new Border
        {
            Background = FindBrush("SurfaceBrush"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 16),
            Child = new StackPanel
            {
                Spacing = 12,
                Children = { _xboxHeadline, _xboxDesc, _progressPanel, _errorBox, _installBtn, _launchBtn, _launchStatus }
            }
        };
        sp.Children.Add(card);

        sp.Children.Add(new TextBlock
        {
            Text = Loc.T("RelayWizard.LaterHint"),
            FontSize = 12.5,
            Foreground = FindBrush("TextDimBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        return sp;
    }

    private static StackPanel MakeBenefit(string title, string desc) => new()
    {
        Spacing = 2,
        Children =
        {
            new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = desc, FontSize = 12.5, Foreground = FindBrush("TextMutedBrush"), TextWrapping = TextWrapping.Wrap }
        }
    };
}
