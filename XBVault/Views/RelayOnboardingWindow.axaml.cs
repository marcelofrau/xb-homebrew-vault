#nullable enable
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using XBVault.Helpers;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Views;

public partial class RelayOnboardingWindow : Window
{
    private RelayOnboardingViewModel? _subscribedVm;

    public RelayOnboardingWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
        Closed += OnWindowClosed;
        AddHandler(KeyDownEvent, OnWizardKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnWindowOpened(object? sender, System.EventArgs e)
    {
        WindowFitHelper.ApplyScale(this, SettingsService.Current.UiScale);
        if (DataContext is RelayOnboardingViewModel vm)
        {
            _subscribedVm = vm;
            _subscribedVm.PropertyChanged += OnVmPropertyChanged;
            if (vm.IsInstallStep)
                _ = vm.EnterInstallStepAsync();
            FocusCurrentStep(vm);
        }
    }

    private void OnWindowClosed(object? sender, System.EventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.PropertyChanged -= OnVmPropertyChanged;
            _subscribedVm = null;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is RelayOnboardingViewModel vm
            && (e.PropertyName == nameof(RelayOnboardingViewModel.CurrentStep)
                || (e.PropertyName == nameof(RelayOnboardingViewModel.CanFinish) && vm.IsInstallStep && vm.CanFinish)))
        {
            FocusCurrentStep(vm);
        }
    }

    private void FocusCurrentStep(RelayOnboardingViewModel vm)
    {
        Dispatcher.UIThread.Post(() =>
        {
            Control? target = vm.CurrentStep switch
            {
                0 => NextButton,
                1 => vm.IsDesktopPlatform ? StartAtLoginCheckBox : NextButton,
                2 => FinishButton.IsEnabled ? FinishButton : null,
                _ => null
            };
            target?.Focus();
        }, DispatcherPriority.Input);
    }

    private void OnWizardKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not RelayOnboardingViewModel vm) return;

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();

        if (e.Key is Key.Enter or Key.Return)
        {
            // Let a focused Button execute its own action (Skip, Back, Launch, Guide, Firewall, etc.)
            if (focused is Button)
                return;

            if (vm.IsInstallStep)
            {
                if (vm.CanFinish)
                {
                    vm.FinishCommand.Execute(null);
                    e.Handled = true;
                }
            }
            else if (vm.CanGoNext)
            {
                _ = vm.GoNextCommand.ExecuteAsync(null);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Back)
        {
            if (focused is TextBox)
                return;

            if (vm.CanGoBack)
            {
                vm.GoBackCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (vm.CanGoBack)
            {
                vm.GoBackCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.CurrentStep == 0)
            {
                vm.SkipCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RelayOnboardingViewModel vm)
            vm.SkipCommand.Execute(null);
        else
            Close();
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }
}
