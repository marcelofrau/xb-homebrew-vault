#nullable enable
using System;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using XBVault.Controls;
using XBVault.ViewModels;

namespace XBVault.Views;

public partial class MobileUpdateAllView : UserControl
{
    private UpdateAllWizardViewModel? _vm;

    private readonly StackPanel _step0Content;
    private readonly StackPanel _step1Content;
    private readonly StackPanel _step2Content;
    private readonly StackPanel _step3Content;

    private TextBlock _scanStatusText = null!;
    private TextBlock _scanErrorText = null!;
    private TextBlock _selectionSummaryText = null!;
    private Button _selectAllBtn = null!;
    private StackPanel _selectListPanel = null!;
    private TextBlock _noUpdatesText = null!;
    private Border _migrationNoteBorder = null!;
    private TextBlock _confirmHeaderText = null!;
    private StackPanel _confirmListPanel = null!;
    private StackPanel _updatingHeaderPanel = null!;
    private TextBlock _updatingHeaderText = null!;
    private TextBlock _updatingStatusText = null!;
    private ProgressBar _overallProgressBar = null!;
    private ProgressBar _itemProgressBar = null!;
    private Button _abortBtn = null!;
    private Border _summaryBanner = null!;
    private TextBlock _summaryTitleText = null!;
    private TextBlock _summarySubtitleText = null!;
    private StackPanel _progressListPanel = null!;

    private static IBrush FindBrush(string name) => (IBrush)Application.Current!.FindResource(name)!;

    public MobileUpdateAllView()
    {
        InitializeComponent();
        _step0Content = BuildStep0();
        _step1Content = BuildStep1();
        _step2Content = BuildStep2();
        _step3Content = BuildStep3();
    }

    public void SetViewModel(UpdateAllWizardViewModel vm)
    {
        _vm = vm;
        _selectAllBtn.Command = vm.ToggleSelectAllCommand;
        _abortBtn.Command = vm.AbortCommand;

        Wizard.BackRequested += (_, _) => vm.GoBackCommand.Execute(null);
        Wizard.CancelRequested += (_, _) =>
        {
            if (vm.CanCancel)
                vm.CancelCommand.Execute(null);
        };
        Wizard.StepChanged += (_, targetStep) =>
        {
            if (targetStep > vm.CurrentStep)
                vm.GoNextCommand.Execute(null);
            else if (targetStep < vm.CurrentStep)
                vm.GoBackCommand.Execute(null);
        };
        Wizard.FinishClicked += (_, _) => vm.CloseCommand.Execute(null);

        Wizard.InitSteps(Loc.T("Mobile.UpdateAll.Title"), [Loc.T("Mobile.UpdateAll.Step.Scan"), Loc.T("Mobile.UpdateAll.Step.Select"), Loc.T("Mobile.UpdateAll.Step.Confirm"), Loc.T("Mobile.UpdateAll.Step.Update")], "custominstall-step", "CustomInstallWindow");

        vm.Items.CollectionChanged += OnItemsChanged;
        vm.SelectedItems.CollectionChanged += OnSelectedItemsChanged;
        vm.PropertyChanged += OnVmPropertyChanged;

        NavigateToStep(vm.CurrentStep);
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildSelectList();

    private void OnSelectedItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildConfirmList();
        RebuildProgressList();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;

        switch (e.PropertyName)
        {
            case nameof(UpdateAllWizardViewModel.CurrentStep):
                NavigateToStep(_vm.CurrentStep);
                break;
            case nameof(UpdateAllWizardViewModel.ScanStatusText):
                _scanStatusText.Text = _vm.ScanStatusText;
                break;
            case nameof(UpdateAllWizardViewModel.ScanError):
            case nameof(UpdateAllWizardViewModel.HasScanError):
            case nameof(UpdateAllWizardViewModel.HasItems):
            case nameof(UpdateAllWizardViewModel.HasNoUpdates):
            case nameof(UpdateAllWizardViewModel.SelectionSummary):
            case nameof(UpdateAllWizardViewModel.SelectAllButtonText):
            case nameof(UpdateAllWizardViewModel.HasMigrationItems):
            case nameof(UpdateAllWizardViewModel.CanGoNext):
                UpdateSelectState();
                break;
            case nameof(UpdateAllWizardViewModel.IsUpdating):
            case nameof(UpdateAllWizardViewModel.IsComplete):
            case nameof(UpdateAllWizardViewModel.SummaryTitle):
            case nameof(UpdateAllWizardViewModel.SummarySubtitle):
                UpdateProgressState();
                break;
            case nameof(UpdateAllWizardViewModel.OverallProgress):
                _overallProgressBar.Value = _vm.OverallProgress;
                break;
            case nameof(UpdateAllWizardViewModel.ItemProgress):
                _itemProgressBar.Value = _vm.ItemProgress;
                break;
            case nameof(UpdateAllWizardViewModel.UpdatingHeaderText):
                _updatingHeaderText.Text = _vm.UpdatingHeaderText;
                break;
            case nameof(UpdateAllWizardViewModel.CurrentStatusText):
                _updatingStatusText.Text = _vm.CurrentStatusText;
                break;
        }
    }

    private void NavigateToStep(int step)
    {
        if (_vm is null) return;

        switch (step)
        {
            case 0:
                Wizard.SetStepHero("custominstall-analyze-100.png", Loc.T("Mobile.UpdateAll.Hero.ScanTitle"),
                    Loc.T("Mobile.UpdateAll.Hero.ScanSubtitle"), "CustomInstallWindow");
                Wizard.SetStepContent(0, _step0Content);
                Wizard.SetFinishMode(false);
                Wizard.SetNextButtonEnabled(false);
                _scanStatusText.Text = _vm.ScanStatusText;
                break;
            case 1:
                Wizard.SetStepHero("custominstall-packages-100.png", Loc.T("Mobile.UpdateAll.Hero.SelectTitle"),
                    Loc.T("Mobile.UpdateAll.Hero.SelectSubtitle"), "CustomInstallWindow");
                Wizard.SetStepContent(1, _step1Content);
                RebuildSelectList();
                UpdateSelectState();
                break;
            case 2:
                Wizard.SetStepHero("custominstall-install-100.png", Loc.T("Mobile.UpdateAll.Hero.ConfirmTitle"),
                    _vm.ConfirmHeaderText, "CustomInstallWindow");
                Wizard.SetStepContent(2, _step2Content);
                _confirmHeaderText.Text = _vm.ConfirmHeaderText;
                RebuildConfirmList();
                Wizard.SetFinishMode(false);
                Wizard.SetNextButtonEnabled(_vm.CanGoNext);
                break;
            case 3:
                Wizard.SetStepHero("custominstall-download-100.png", Loc.T("Mobile.UpdateAll.Hero.UpdatingTitle"),
                    Loc.T("Mobile.UpdateAll.Hero.UpdatingSubtitle"), "CustomInstallWindow");
                Wizard.SetStepContent(3, _step3Content);
                RebuildProgressList();
                UpdateProgressState();
                break;
        }
    }

    private void UpdateSelectState()
    {
        if (_vm is null || _vm.CurrentStep != 1) return;

        _scanErrorText.Text = _vm.ScanError ?? string.Empty;
        _scanErrorText.IsVisible = _vm.HasScanError;
        _selectionSummaryText.Text = _vm.SelectionSummary;
        _selectionSummaryText.IsVisible = _vm.HasItems;
        _selectAllBtn.Content = _vm.SelectAllButtonText;
        _selectAllBtn.IsVisible = _vm.HasItems;
        _noUpdatesText.IsVisible = _vm.HasNoUpdates;
        _migrationNoteBorder.IsVisible = _vm.HasMigrationItems;

        if (!_vm.HasItems)
        {
            Wizard.SetFinishMode(true, Loc.T("Mobile.Common.Done"));
            Wizard.SetNextButtonEnabled(true);
        }
        else
        {
            Wizard.SetFinishMode(false);
            Wizard.SetNextButtonEnabled(_vm.CanGoNext);
        }
    }

    private void UpdateProgressState()
    {
        if (_vm is null || _vm.CurrentStep != 3) return;

        _updatingHeaderPanel.IsVisible = _vm.IsUpdating;
        _summaryBanner.IsVisible = _vm.IsComplete;
        _summaryTitleText.Text = _vm.SummaryTitle;
        _summarySubtitleText.Text = _vm.SummarySubtitle;

        if (_vm.IsComplete)
        {
            Wizard.SetStepHero(_vm.AllSucceeded ? "custominstall-success-100.png" : "custominstall-failure-100.png",
                _vm.SummaryTitle, _vm.SummarySubtitle, "CustomInstallWindow");
            Wizard.SetFinishMode(true, Loc.T("Mobile.Common.Done"));
            Wizard.SetNextButtonEnabled(true);
        }
        else
        {
            Wizard.SetFinishMode(false);
            Wizard.SetNextButtonEnabled(false);
        }
    }

    private void RebuildSelectList()
    {
        _selectListPanel.Children.Clear();
        if (_vm is null) return;

        foreach (var item in _vm.Items)
        {
            var cb = new CheckBox
            {
                IsChecked = item.IsSelected,
                IsEnabled = item.CanSelect,
                VerticalAlignment = VerticalAlignment.Center
            };
            cb.IsCheckedChanged += (_, _) =>
            {
                if (item.CanSelect)
                    item.IsSelected = cb.IsChecked == true;
            };
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(UpdateAllItem.IsSelected))
                    cb.IsChecked = item.IsSelected;
            };

            var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = item.Name, FontSize = 14, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock { Text = item.VersionSummary, FontSize = 12, Foreground = FindBrush("AccentBrush") });
            if (item.NeedsMigration)
            {
                info.Children.Add(new TextBlock
                {
                    Text = Loc.T("Mobile.UpdateAll.LegacyIdNotice"),
                    FontSize = 11,
                    Foreground = FindBrush("WarningBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
            grid.Children.Add(cb);
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            _selectListPanel.Children.Add(new Border
            {
                Background = FindBrush("SurfaceBrush"),
                BorderBrush = FindBrush("BorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8),
                Child = grid
            });
        }
    }

    private void RebuildConfirmList()
    {
        _confirmListPanel.Children.Clear();
        if (_vm is null) return;

        foreach (var item in _vm.SelectedItems)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            grid.Children.Add(new TextBlock
            {
                Text = item.Name,
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var ver = new TextBlock
            {
                Text = item.VersionSummary,
                FontSize = 12,
                Foreground = FindBrush("AccentBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(ver, 1);
            grid.Children.Add(ver);

            _confirmListPanel.Children.Add(new Border
            {
                Background = FindBrush("SurfaceBrush"),
                BorderBrush = FindBrush("BorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8),
                Child = grid
            });
        }
    }

    private void RebuildProgressList()
    {
        _progressListPanel.Children.Clear();
        if (_vm is null) return;

        foreach (var item in _vm.SelectedItems)
        {
            var statusText = new TextBlock
            {
                Text = item.StatusLabel,
                FontSize = 12,
                FontWeight = FontWeight.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            var detailText = new TextBlock
            {
                Text = item.StatusDetail ?? string.Empty,
                FontSize = 11,
                Foreground = FindBrush("TextMutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                IsVisible = item.HasStatusDetail
            };

            void SyncRow()
            {
                statusText.Text = item.Status switch
                {
                    UpdateAllItemStatus.Succeeded => Loc.T("Mobile.UpdateAll.StatusUpdated"),
                    UpdateAllItemStatus.Failed => Loc.T("Mobile.UpdateAll.StatusFailed"),
                    _ => item.StatusLabel
                };
                statusText.Foreground = item.Status switch
                {
                    UpdateAllItemStatus.Succeeded => FindBrush("SuccessBrush"),
                    UpdateAllItemStatus.Failed => FindBrush("DangerBrush"),
                    UpdateAllItemStatus.Updating => FindBrush("AccentBrush"),
                    UpdateAllItemStatus.Cancelled => FindBrush("WarningBrush"),
                    _ => FindBrush("TextMutedBrush")
                };
                detailText.Text = item.StatusDetail ?? string.Empty;
                detailText.IsVisible = item.HasStatusDetail;
            }

            SyncRow();
            item.PropertyChanged += (_, _) => SyncRow();

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock { Text = item.Name, FontSize = 14, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock { Text = item.VersionSummary, FontSize = 11, Foreground = FindBrush("TextMutedBrush") });
            info.Children.Add(detailText);

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            grid.Children.Add(info);
            Grid.SetColumn(statusText, 1);
            grid.Children.Add(statusText);

            _progressListPanel.Children.Add(new Border
            {
                Background = FindBrush("SurfaceBrush"),
                BorderBrush = FindBrush("BorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8),
                Child = grid
            });
        }
    }

    private StackPanel BuildStep0()
    {
        _scanStatusText = new TextBlock
        {
            Text = Loc.T("Mobile.UpdateAll.CheckingPackages"),
            FontSize = 13,
            Foreground = FindBrush("TextMutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center
        };

        return new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0),
            Children =
            {
                new CdSpinner { HorizontalAlignment = HorizontalAlignment.Center },
                _scanStatusText
            }
        };
    }

    private StackPanel BuildStep1()
    {
        _scanErrorText = new TextBlock
        {
            FontSize = 13,
            Foreground = FindBrush("DangerBrush"),
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };
        _selectionSummaryText = new TextBlock
        {
            FontSize = 13,
            Foreground = FindBrush("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };
        _selectAllBtn = new Button
        {
            Content = Loc.T("Mobile.UpdateAll.DeselectAll"),
            Padding = new Thickness(12, 6),
            FontSize = 13
        };
        var topBar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        topBar.Children.Add(_selectionSummaryText);
        Grid.SetColumn(_selectAllBtn, 1);
        topBar.Children.Add(_selectAllBtn);

        _noUpdatesText = new TextBlock
        {
            Text = Loc.T("Mobile.UpdateAll.AllUpToDate"),
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0),
            IsVisible = false
        };

        _selectListPanel = new StackPanel { Spacing = 8 };
        _migrationNoteBorder = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#1AF39C12")),
            BorderBrush = new SolidColorBrush(Color.Parse("#55F39C12")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            IsVisible = false,
            Child = new TextBlock
            {
                Text = Loc.T("Mobile.UpdateAll.MigrationNote"),
                FontSize = 12,
                Foreground = FindBrush("WarningBrush"),
                TextWrapping = TextWrapping.Wrap
            }
        };

        return new StackPanel
        {
            Spacing = 10,
            Children = { _scanErrorText, topBar, _noUpdatesText, _selectListPanel, _migrationNoteBorder }
        };
    }

    private StackPanel BuildStep2()
    {
        _confirmHeaderText = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = FindBrush("AccentBrush")
        };
        _confirmListPanel = new StackPanel { Spacing = 8 };
        var note = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#1A9ACA3C")),
            BorderBrush = new SolidColorBrush(Color.Parse("#449ACA3C")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            Child = new TextBlock
            {
                Text = Loc.T("Mobile.UpdateAll.ConfirmNote"),
                FontSize = 12,
                Foreground = FindBrush("TextBrush"),
                TextWrapping = TextWrapping.Wrap
            }
        };

        return new StackPanel
        {
            Spacing = 10,
            Children = { _confirmHeaderText, _confirmListPanel, note }
        };
    }

    private StackPanel BuildStep3()
    {
        _updatingHeaderText = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        _updatingStatusText = new TextBlock { FontSize = 12, Foreground = FindBrush("TextMutedBrush"), TextWrapping = TextWrapping.Wrap };
        _overallProgressBar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 8, Foreground = FindBrush("AccentBrush") };
        _itemProgressBar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 4, Foreground = FindBrush("AccentDimBrush") };
        _abortBtn = new Button { Content = Loc.T("Mobile.UpdateAll.StopUpdates"), Classes = { "Danger" }, Padding = new Thickness(14, 8), HorizontalAlignment = HorizontalAlignment.Right };

        _updatingHeaderPanel = new StackPanel
        {
            Spacing = 8,
            Children = { _updatingHeaderText, _updatingStatusText, _overallProgressBar, _itemProgressBar, _abortBtn }
        };

        _summaryTitleText = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold };
        _summarySubtitleText = new TextBlock { FontSize = 12, Foreground = FindBrush("TextMutedBrush"), TextWrapping = TextWrapping.Wrap };
        _summaryBanner = new Border
        {
            Background = FindBrush("SurfaceBrush"),
            BorderBrush = FindBrush("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            IsVisible = false,
            Child = new StackPanel { Spacing = 4, Children = { _summaryTitleText, _summarySubtitleText } }
        };

        _progressListPanel = new StackPanel { Spacing = 8 };

        return new StackPanel
        {
            Spacing = 12,
            Children = { _updatingHeaderPanel, _summaryBanner, _progressListPanel }
        };
    }
}
