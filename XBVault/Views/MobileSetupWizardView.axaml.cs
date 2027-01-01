using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Views;

public partial class MobileSetupWizardView : UserControl
{
    private SetupWizardViewModel? _vm;
    private TextBox _addressBox = null!;
    private TextBox _portBox = null!;
    private CheckBox _httpsCheck = null!;
    private TextBox _usernameBox = null!;
    private TextBox _passwordBox = null!;
    private TextBlock _addressError = null!;
    private TextBlock _portError = null!;
    private TextBlock _usernameError = null!;
    private TextBlock _passwordError = null!;

    private StackPanel _step0Content = null!;
    private StackPanel _step1Content = null!;
    private StackPanel _step2Content = null!;
    private StackPanel _step3Content = null!;
    private StackPanel _step4Content = null!;
    private TextBlock _summaryPill = null!;
    private TextBlock _xboxHeadline = null!;
    private TextBlock _xboxDesc = null!;
    private StackPanel _progressPanel = null!;
    private ProgressBar _progressBar = null!;
    private ProgressBar _fileProgressBar = null!;
    private TextBlock _progressLabel = null!;
    private TextBlock _progressPct = null!;
    private TextBlock _currentFileLabel = null!;
    private Border _errorBox = null!;
    private TextBlock _errorText = null!;
    private Button _installBtn = null!;
    private TextBlock _installBtnText = null!;
    private Button _launchBtn = null!;
    private TextBlock _launchStatus = null!;

    private static readonly FontFamily TitleFont = FontFamily.Parse("avares://XBVault/Assets/Fonts/Oxanium-700.ttf#Oxanium");
    private static readonly FontFamily BodyFont = FontFamily.Parse("avares://XBVault/Assets/Fonts/Oxanium-400.ttf#Oxanium");
    private static readonly Lazy<Bitmap> PowerOnIllustration = new(() => LoadIllustration("setupwizard-power-on-xbox.png"));
    private static readonly Lazy<Bitmap> ConsoleIllustration = new(() => LoadIllustration("setupwizard-console-address.png"));
    private static readonly Lazy<Bitmap> RelayIllustration = new(() => LoadIllustration("setupwizard-relay-connection.png"));

    private static Bitmap LoadIllustration(string fileName)
    {
        using var stream = AssetLoader.Open(new Uri(
            $"avares://XBVault/Assets/Views/SetupWizardWindow/{fileName}"));
        return new Bitmap(stream);
    }

    private static IBrush FindBrush(string name) => (IBrush)Application.Current!.FindResource(name)!;

    public MobileSetupWizardView()
    {
        InitializeComponent();
    }

    private void BuildLocalizedContent(SetupWizardViewModel vm)
    {
        _addressBox = MakeTextBox(Loc.T("Mobile.SetupWizard.AddressPlaceholder"));
        _addressBox.Text = vm.Address ?? "";
        _addressBox.TextChanged += (_, _) => UpdateNextEnabled();
        _addressBox.TextChanged += (_, _) => ValidateAddress();

        _portBox = MakeTextBox("11443");
        _portBox.Text = vm.Port;
        _portBox.TextChanged += (_, _) => UpdateNextEnabled();
        _portBox.TextChanged += (_, _) => ValidatePort();
        _portBox.TextChanged += OnPortTextChanged;
        _portBox.KeyDown += OnPortKeyDown;

        _httpsCheck = new CheckBox
        {
            Content = Loc.T("Mobile.SetupWizard.UseHttps"),
            FontSize = 14,
            FontFamily = BodyFont,
            Foreground = FindBrush("TextBrush"),
            IsChecked = vm.UseHttps
        };

        _usernameBox = MakeTextBox(Loc.T("Mobile.SetupWizard.UsernamePlaceholder"));
        _usernameBox.Text = vm.Username ?? "";
        _usernameBox.TextChanged += (_, _) => UpdateNextEnabled();
        _usernameBox.TextChanged += (_, _) => ValidateUsername();

        _passwordBox = new TextBox
        {
            PlaceholderText = Loc.T("Mobile.SetupWizard.Password"),
            Text = vm.Password ?? "",
            FontSize = 15,
            FontFamily = BodyFont,
            PasswordChar = '*',
            Margin = new Thickness(0, 4, 0, 0)
        };
        _passwordBox.TextChanged += (_, _) => UpdateNextEnabled();
        _passwordBox.TextChanged += (_, _) => ValidatePassword();

        _step0Content = BuildStep0(vm);
        _step1Content = BuildStep1();
        _step2Content = BuildStep2();
        _step3Content = BuildStep3Relay();
        _step4Content = BuildStep4Ready();

        Wizard.InitSteps(
            Loc.T("Mobile.SetupWizard.Title"),
            [
                Loc.T("Mobile.SetupWizard.Step.Welcome"),
                Loc.T("Mobile.SetupWizard.Step.Console"),
                Loc.T("Mobile.SetupWizard.Step.Auth"),
                Loc.T("Mobile.SetupWizard.Step.Relay"),
                Loc.T("RelayWizard.Step.XboxApp")
            ],
            stepIcons:
            [
                new("avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step0-20.png",
                    "avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step0-disabled-20.png"),
                new("avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step1-20.png",
                    "avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step1-disabled-20.png"),
                new("avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step2-20.png",
                    "avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step2-disabled-20.png"),
                new("avares://XBVault/Assets/Views/MainWindow/mainwindow-connect-32.png",
                    "avares://XBVault/Assets/Views/MainWindow/mainwindow-connect-32.png",
                    InactiveOpacity: 0.35),
                new("avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step3-20.png",
                    "avares://XBVault/Assets/Views/SetupWizardWindow/setupwizard-step3-disabled-20.png")
            ]);
        Wizard.SetWizardTitle(Loc.T("Mobile.SetupWizard.Title"));

        _httpsCheck.PropertyChanged += (_, _) => UpdateNextEnabled();

        NavigateToStep(vm.CurrentStep);
    }

    public void SetViewModel(SetupWizardViewModel vm)
    {
        _vm = vm;
        if (_vm.Installer is not null)
            _vm.Installer.PropertyChanged += OnInstallerPropertyChanged;
        Wizard.BackRequested += OnWizardBack;
        Wizard.CancelRequested += OnWizardCancel;
        Wizard.StepChanged += OnWizardStepChanged;
        Wizard.FinishClicked += OnWizardFinish;
        BuildLocalizedContent(vm);
    }

    private void OnInstallerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(SyncInstallerUi);
    }

    private void SyncInstallerUi()
    {
        var inst = _vm?.Installer;
        if (inst is null) return;
        _xboxHeadline.Text = inst.Headline;
        _xboxDesc.Text = inst.Description;
        _progressPanel.IsVisible = inst.ShowProgressPanel;
        _progressBar.Value = inst.OverallProgress;
        _progressPct.Text = inst.OverallProgressText;
        _fileProgressBar.Value = inst.FileProgress;
        _fileProgressBar.IsIndeterminate = inst.IsFileProgressIndeterminate;
        _progressLabel.Text = inst.InstallStatusText;
        _currentFileLabel.Text = inst.CurrentFile;
        _currentFileLabel.IsVisible = !string.IsNullOrEmpty(inst.CurrentFile);
        _errorBox.IsVisible = inst.ShowInstallError;
        _errorText.Text = inst.ErrorMessage;
        _installBtn.IsVisible = inst.ShowInstallAction;
        _installBtnText.Text = inst.InstallButtonText;
        _launchBtn.IsVisible = inst.ShowLaunchAction;
        _launchStatus.Text = inst.LaunchStatusMessage;
        _launchStatus.IsVisible = !string.IsNullOrEmpty(inst.LaunchStatusMessage);
        if (_vm is { IsReadyStep: true })
            Wizard.SetNextButtonEnabled(_vm.CanFinish);
    }

    // ── Field validation ──────────────────────────────────────────────
    private void ValidateAddress()
    {
        var error = XBVault.Helpers.NetworkValidationHelper.ValidateAddress(_addressBox.Text);
        SetFieldInvalid(_addressBox, _addressError, error);
    }

    private void ValidatePort()
    {
        var text = _portBox.Text ?? "";
        if (string.IsNullOrWhiteSpace(text))
        {
            SetFieldInvalid(_portBox, _portError, Loc.T("Mobile.Validation.PortRequired"));
            return;
        }
        if (!int.TryParse(text, out var portVal) || portVal < 1 || portVal > 65535)
        {
            SetFieldInvalid(_portBox, _portError, Loc.T("Mobile.Validation.PortRange"));
            return;
        }
        SetFieldInvalid(_portBox, _portError, "");
    }

    private void ValidateUsername()
    {
        var valid = !string.IsNullOrWhiteSpace(_usernameBox.Text);
        SetFieldInvalid(_usernameBox, _usernameError, valid ? "" : Loc.T("Mobile.Validation.UsernameRequired"));
    }

    private void ValidatePassword()
    {
        var valid = !string.IsNullOrWhiteSpace(_passwordBox.Text);
        SetFieldInvalid(_passwordBox, _passwordError, valid ? "" : Loc.T("Mobile.Validation.PasswordRequired"));
    }

    private static void SetFieldInvalid(TextBox box, TextBlock errorBlock, string error)
    {
        var hasError = !string.IsNullOrEmpty(error);
        errorBlock.Text = error;
        errorBlock.IsVisible = hasError;
        box.BorderBrush = hasError
            ? new SolidColorBrush(Color.Parse("#E74C3C"))
            : (IBrush)Application.Current!.FindResource("AccentBrush")!;
    }

    private static void OnPortKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb) return;
        var key = e.Key;
        if (key is Key.D0 or Key.D1 or Key.D2 or Key.D3 or Key.D4
            or Key.D5 or Key.D6 or Key.D7 or Key.D8 or Key.D9
            or Key.NumPad0 or Key.NumPad1 or Key.NumPad2 or Key.NumPad3 or Key.NumPad4
            or Key.NumPad5 or Key.NumPad6 or Key.NumPad7 or Key.NumPad8 or Key.NumPad9
            or Key.Back or Key.Delete or Key.Left or Key.Right or Key.Tab
            or Key.Home or Key.End)
            return;

        if (key is Key.A && (e.KeyModifiers & KeyModifiers.Control) != 0) return;
        if (key is Key.C && (e.KeyModifiers & KeyModifiers.Control) != 0) return;
        if (key is Key.V && (e.KeyModifiers & KeyModifiers.Control) != 0) return;
        if (key is Key.X && (e.KeyModifiers & KeyModifiers.Control) != 0) return;

        e.Handled = true;
    }

    private static void OnPortTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox tb) return;
        var text = tb.Text ?? "";
        var cleaned = new string(text.Where(char.IsDigit).ToArray());
        if (text != cleaned)
        {
            tb.Text = cleaned;
            tb.CaretIndex = cleaned.Length;
        }
    }

    private bool AreCurrentFieldsValid()
    {
        var step = _vm?.CurrentStep ?? 0;
        if (step == 1)
            return NetworkValidationHelper.ValidateAddress(_addressBox.Text) == string.Empty
                && int.TryParse(_portBox.Text, out var p) && p >= 1 && p <= 65535;
        if (step == 2)
            return !string.IsNullOrWhiteSpace(_usernameBox.Text)
                && !string.IsNullOrWhiteSpace(_passwordBox.Text);
        return true;
    }

    // ── Build step content once ──────────────────────────────────────
    private StackPanel BuildStep0(SetupWizardViewModel vm)
    {
        var content = new StackPanel
        {
            Spacing = 16,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var languagePrompt = Loc.T("SetupWizard.LanguagePrompt");
        content.Children.Add(MakeFieldLabel(languagePrompt));
        var languages = new ComboBox
        {
            ItemsSource = vm.Languages,
            SelectedItem = vm.SelectedLanguage,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(languages, languagePrompt);
        languages.SelectionChanged += (_, _) =>
        {
            if (languages.SelectedItem is not XBVault.Localization.LanguageInfo language || language == vm.SelectedLanguage)
                return;

            SyncToVm();
            vm.SelectedLanguage = language;
            BuildLocalizedContent(vm);
        };
        content.Children.Add(languages);

        content.Children.Add(new TextBlock
        {
            Text = Loc.T("Mobile.SetupWizard.WelcomeHeading"),
            FontFamily = TitleFont,
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            Foreground = FindBrush("TextBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center
        });

        content.Children.Add(new TextBlock
        {
            Text = Loc.T("SetupWizard.PowerOnXbox"),
            FontFamily = TitleFont,
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            Foreground = FindBrush("AccentBrush"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });

        content.Children.Add(FrameIllustration(PowerOnIllustration.Value));

        content.Children.Add(new TextBlock
        {
            Text = Loc.T("SetupWizard.OpenDeveloperMode"),
            FontFamily = BodyFont,
            FontSize = 14,
            Foreground = FindBrush("TextMutedBrush"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });

        var learnMoreBtn = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(0),
            Content = new TextBlock
            {
                Text = Loc.T("Mobile.SetupWizard.LearnMore"),
                FontFamily = BodyFont,
                FontSize = 13,
                Foreground = FindBrush("AccentBrush"),
                TextDecorations = TextDecorations.Underline
            }
        };
        learnMoreBtn.Click += OnDevModeLinkClick;
        content.Children.Add(learnMoreBtn);

        return content;
    }

    private StackPanel BuildStep1()
    {
        var content = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, 0, 0) };

        content.Children.Add(FrameIllustration(ConsoleIllustration.Value));

        var card = MakeCard();
        var cardContent = new StackPanel { Spacing = 12 };
        var addressHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        var addressLabel = MakeFieldLabel(Loc.T("Mobile.SetupWizard.IpAddress"));
        addressLabel.VerticalAlignment = VerticalAlignment.Center;
        addressLabel.Margin = default;
        addressHeader.Children.Add(addressLabel);
        Grid.SetColumn(_httpsCheck, 1);
        addressHeader.Children.Add(_httpsCheck);
        cardContent.Children.Add(addressHeader);
        cardContent.Children.Add(_addressBox);
        _addressError = MakeErrorText();
        cardContent.Children.Add(_addressError);
        cardContent.Children.Add(MakeFieldLabel(Loc.T("Mobile.SetupWizard.Port")));
        cardContent.Children.Add(_portBox);
        _portError = MakeErrorText();
        cardContent.Children.Add(_portError);
        card.Child = cardContent;
        content.Children.Add(card);

        var tipCard = MakeCard();
        tipCard.Background = new SolidColorBrush(Color.FromArgb(30, 0x22, 0x9A, 0x3C));
        tipCard.Child = new TextBlock
        {
            Text = Loc.T("SetupWizard.ConsoleDesc"),
            FontFamily = BodyFont,
            FontSize = 12,
            Foreground = FindBrush("TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap
        };
        content.Children.Add(tipCard);

        return content;
    }

    private StackPanel BuildStep2()
    {
        var content = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, 0, 0) };

        var card = MakeCard();
        var cardContent = new StackPanel { Spacing = 12 };
        cardContent.Children.Add(MakeFieldLabel(Loc.T("Mobile.SetupWizard.Username")));
        cardContent.Children.Add(_usernameBox);
        _usernameError = MakeErrorText();
        cardContent.Children.Add(_usernameError);
        cardContent.Children.Add(MakeFieldLabel(Loc.T("Mobile.SetupWizard.Password")));
        cardContent.Children.Add(_passwordBox);
        _passwordError = MakeErrorText();
        cardContent.Children.Add(_passwordError);
        card.Child = cardContent;
        content.Children.Add(card);

        var tipCard = MakeCard();
        tipCard.Background = new SolidColorBrush(Color.FromArgb(30, 0x22, 0x9A, 0x3C));
        tipCard.Child = new TextBlock
        {
            Text = Loc.T("Mobile.SetupWizard.AuthTip"),
            FontFamily = BodyFont,
            FontSize = 12,
            Foreground = FindBrush("TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap
        };
        content.Children.Add(tipCard);

        return content;
    }

    private StackPanel BuildStep3Relay()
    {
        var content = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, 0, 0) };

        content.Children.Add(new TextBlock
        {
            Text = Loc.T("RelayWizard.RelayBody"),
            FontFamily = BodyFont,
            FontSize = 13.5,
            Foreground = FindBrush("TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        content.Children.Add(FrameIllustration(RelayIllustration.Value));

        var guideBtn = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0),
            Content = new TextBlock
            {
                Text = Loc.T("RelayWizard.OpenOnlineGuide"),
                FontFamily = BodyFont,
                FontSize = 13,
                Foreground = FindBrush("AccentBrush"),
                TextDecorations = TextDecorations.Underline
            }
        };
        guideBtn.Click += (_, _) => _vm?.OpenGuideUrlCommand.Execute(null);
        content.Children.Add(guideBtn);

        return content;
    }

    private StackPanel BuildStep4Ready()
    {
        var content = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, 0, 0) };

        content.Children.Add(new TextBlock
        {
            Text = Loc.T("RelayWizard.XboxAppIntro"),
            FontFamily = BodyFont,
            FontSize = 13.5,
            Foreground = FindBrush("TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        _summaryPill = new TextBlock
        {
            FontFamily = BodyFont,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = FindBrush("TextMutedBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var pillCard = MakeCard();
        pillCard.Padding = new Thickness(12, 8);
        pillCard.Child = _summaryPill;
        content.Children.Add(pillCard);

        _xboxHeadline = new TextBlock { FontFamily = TitleFont, FontSize = 15.5, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
        _xboxDesc = new TextBlock { FontFamily = BodyFont, FontSize = 13, Foreground = FindBrush("TextMutedBrush"), TextWrapping = TextWrapping.Wrap };

        _progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, Foreground = FindBrush("AccentBrush") };
        _fileProgressBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4, Foreground = new SolidColorBrush(Color.Parse("#6B8F2A")), IsIndeterminate = true };
        _progressLabel = new TextBlock { FontFamily = BodyFont, FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = FindBrush("AccentBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
        _progressPct = new TextBlock { FontFamily = TitleFont, FontSize = 12.5, FontWeight = FontWeight.Bold, Foreground = FindBrush("TextMutedBrush"), Margin = new Thickness(8, 0, 0, 0) };
        var progressHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        progressHeader.Children.Add(_progressLabel);
        Grid.SetColumn(_progressPct, 1);
        progressHeader.Children.Add(_progressPct);
        _currentFileLabel = new TextBlock { FontFamily = BodyFont, FontSize = 11.5, Foreground = FindBrush("TextDimBrush"), TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = false };
        _progressPanel = new StackPanel { Spacing = 6, IsVisible = false, Children = { progressHeader, _progressBar, _fileProgressBar, _currentFileLabel } };

        _errorText = new TextBlock { FontFamily = BodyFont, FontSize = 12.5, Foreground = new SolidColorBrush(Color.Parse("#FFCAC4")), TextWrapping = TextWrapping.Wrap };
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

        _installBtnText = new TextBlock { FontFamily = BodyFont, FontSize = 14, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        _installBtn = new Button
        {
            Classes = { "Accent" },
            Padding = new Thickness(18, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsVisible = false,
            Content = _installBtnText
        };
        _installBtn.Click += (_, _) => _vm?.Installer?.InstallOrUpdateCommand.Execute(null);

        _launchBtn = new Button
        {
            Padding = new Thickness(18, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsVisible = false,
            Content = new TextBlock { Text = Loc.T("RelayWizard.LaunchXboxAppBtn"), FontFamily = BodyFont, FontSize = 14, FontWeight = FontWeight.SemiBold }
        };
        _launchBtn.Click += (_, _) => _vm?.Installer?.LaunchXboxAppCommand.Execute(null);

        _launchStatus = new TextBlock
        {
            FontFamily = BodyFont,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.Parse("#C8FCD4")),
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        var card = MakeCard();
        card.Child = new StackPanel
        {
            Spacing = 12,
            Children = { _xboxHeadline, _xboxDesc, _progressPanel, _errorBox, _installBtn, _launchBtn, _launchStatus }
        };
        content.Children.Add(card);

        content.Children.Add(new TextBlock
        {
            Text = Loc.T("RelayWizard.LaterHint"),
            FontFamily = BodyFont,
            FontSize = 12,
            Foreground = FindBrush("TextDimBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        return content;
    }

    // ── Navigate ─────────────────────────────────────────────────────
    private void NavigateToStep(int step)
    {
        if (_vm is null) return;
        _vm.CurrentStep = step;
        SyncToVm();

        switch (step)
        {
            case 0:
                Wizard.SetStepHero("setupwizard-wizard-100.png", Loc.T("Mobile.SetupWizard.Step.Welcome"), Loc.T("Mobile.SetupWizard.Hero.WelcomeSubtitle"));
                Wizard.SetStepContent(0, _step0Content);
                Wizard.SetFinishMode(false);
                Wizard.SetNextButtonEnabled(true);
                break;
            case 1:
                Wizard.SetStepHero("setupwizard-wizard-100.png", Loc.T("Mobile.SetupWizard.Hero.ConsoleTitle"),
                    Loc.T("Mobile.SetupWizard.Hero.ConsoleSubtitle"));
                Wizard.SetStepContent(1, _step1Content);
                Wizard.SetFinishMode(false);
                UpdateNextEnabled();
                break;
            case 2:
                Wizard.SetStepHero("setupwizard-wizard-100.png", Loc.T("Mobile.SetupWizard.Hero.AuthTitle"),
                    Loc.T("Mobile.SetupWizard.Hero.AuthSubtitle"));
                Wizard.SetStepContent(2, _step2Content);
                Wizard.SetFinishMode(false);
                UpdateNextEnabled();
                break;
            case 3:
                Wizard.SetStepHero("setupwizard-wizard-100.png", Loc.T("RelayWizard.RelayHeading"),
                    Loc.T("Mobile.SetupWizard.Hero.RelaySubtitle"));
                Wizard.SetStepContent(3, _step3Content);
                Wizard.SetFinishMode(false);
                Wizard.SetNextButtonEnabled(true);
                break;
            case 4:
                _summaryPill.Text = _vm.ConnectionSummary;
                Wizard.SetStepHero("mainwindow-xbox-80.png", Loc.T("RelayWizard.XboxAppHeading"),
                    Loc.T("RelayWizard.Step.XboxApp"), folderOverride: "MainWindow");
                Wizard.SetStepContent(4, _step4Content);
                Wizard.SetFinishMode(true, Loc.T("Mobile.Common.Finish"));
                SyncInstallerUi();
                _ = _vm.BeginXboxInstallStepAsync();
                break;
        }
    }

    // ── Navigation handlers ──────────────────────────────────────────
    private void SyncToVm()
    {
        if (_vm is null) return;
        _vm.Address = _addressBox.Text;
        _vm.Port = _portBox.Text ?? string.Empty;
        _vm.UseHttps = _httpsCheck.IsChecked ?? true;
        _vm.Username = _usernameBox.Text;
        _vm.Password = _passwordBox.Text;
    }

    private void UpdateNextEnabled()
    {
        if (_vm is null) return;
        SyncToVm();
        Wizard.SetNextButtonEnabled(AreCurrentFieldsValid());
    }

    private void OnWizardStepChanged(object? sender, int step)
    {
        if (_vm is null || _vm.IsInstalling) return;
        _vm.CurrentStep = step;
        NavigateToStep(step);
    }

    private void OnWizardCancel(object? sender, EventArgs e)
    {
        _vm?.CancelCommand.Execute(null);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnWizardBack(object? sender, EventArgs e)
    {
        if (_vm is null || _vm.IsInstalling) return;
        SyncToVm();
        if (_vm.CurrentStep > 0)
        {
            _vm.CurrentStep--;
            NavigateToStep(_vm.CurrentStep);
        }
        else
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnWizardFinish(object? sender, EventArgs e)
    {
        if (_vm is null || _vm.IsInstalling) return;
        SyncToVm();
        _vm.FinishCommand.Execute(null);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnDevModeLinkClick(object? sender, RoutedEventArgs e)
    {
        try { PlatformHelper.OpenUrl(AppUrls.EmulationRevival); } catch { /* ignore */ }
    }

    public event EventHandler? CloseRequested;

    // ── UI helpers ───────────────────────────────────────────────────

    private static Border FrameIllustration(Bitmap bitmap) => new()
    {
        BorderBrush = FindBrush("CardBorderBrush"),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(3),
        CornerRadius = new CornerRadius(6),
        HorizontalAlignment = HorizontalAlignment.Center,
        Child = new Image
        {
            Source = bitmap,
            MaxWidth = 336,
            MaxHeight = 189,
            Stretch = Stretch.Uniform
        }
    };

    private static Border MakeCard() => new()
    {
        Background = FindBrush("SurfaceAltBrush"),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(18, 16),
        BorderBrush = FindBrush("CardBorderBrush"),
        BorderThickness = new Thickness(1)
    };

    private static TextBlock MakeFieldLabel(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontFamily = TitleFont,
        FontSize = 11,
        FontWeight = FontWeight.Bold,
        Foreground = FindBrush("TextDimBrush"),
        Margin = new Thickness(0, 4, 0, 0)
    };

    private static TextBox MakeTextBox(string placeholder) => new()
    {
        PlaceholderText = placeholder,
        FontSize = 15,
        FontFamily = BodyFont,
        Margin = new Thickness(0, 2, 0, 0),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 10)
    };

    private static (TextBlock Value, StackPanel Row) MakeSummaryRow(string label)
    {
        var valueBlock = new TextBlock
        {
            Text = "",
            FontFamily = TitleFont,
            FontSize = 13,
            FontWeight = FontWeight.Bold,
            Foreground = FindBrush("TextBrush")
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children =
            {
                new Border
                {
                    Width = 80,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = label,
                        FontFamily = BodyFont,
                        FontSize = 12,
                        Foreground = FindBrush("TextDimBrush")
                    }
                },
                new Border
                {
                    Background = FindBrush("SurfaceBrush"),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12, 6),
                    Child = valueBlock
                }
            }
        };
        return (valueBlock, row);
    }

    private static TextBlock MakeErrorText() => new()
    {
        FontFamily = BodyFont,
        FontSize = 12,
        Foreground = new SolidColorBrush(Color.Parse("#E74C3C")),
        IsVisible = false,
        Margin = new Thickness(0, -8, 0, 0)
    };

}
