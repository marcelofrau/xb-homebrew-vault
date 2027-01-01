#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using XBVault.Helpers;
using XBVault.Services;
using XBVault.ViewModels;

namespace XBVault.Views;

public partial class SetupWizardWindow : Window
{
    private SetupWizardViewModel? _subscribedVm;

    public SetupWizardWindow()
    {
        try
        {
            InitializeComponent();
            Logger.Info("SetupWizardWindow InitializeComponent OK");
        }
        catch (System.Exception ex)
        {
            Logger.Error(ex, "SetupWizardWindow InitializeComponent FAILED");
            throw;
        }
        Opened += OnWindowOpened;
        Closed += OnWindowClosed;
        AddHandler(KeyDownEvent, OnWizardKeyDown, RoutingStrategies.Tunnel);
        PortTextBox.KeyDown += OnPortKeyDown;
        PortTextBox.TextChanged += OnPortTextChanged;
    }

    private void OnWindowOpened(object? sender, System.EventArgs e)
    {
        WindowFitHelper.ApplyScale(this, SettingsService.Current.UiScale);
        if (DataContext is SetupWizardViewModel vm)
        {
            _subscribedVm = vm;
            _subscribedVm.PropertyChanged += OnVmPropertyChanged;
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
        if (sender is SetupWizardViewModel vm
            && (e.PropertyName == nameof(SetupWizardViewModel.CurrentStep)
                || (e.PropertyName == nameof(SetupWizardViewModel.CanFinish) && vm.IsReadyStep && vm.CanFinish)))
            FocusCurrentStep(vm);
    }

    private void FocusCurrentStep(SetupWizardViewModel vm)
    {
        Dispatcher.UIThread.Post(() =>
        {
            Control? target = vm.CurrentStep switch
            {
                0 => LanguageComboBox,
                1 => AddressTextBox,
                2 => UsernameTextBox,
                3 => vm.IsDesktopPlatform ? StartAtLoginCheckBox : NextButton,
                4 => FinishButton.IsEnabled ? FinishButton : null,
                _ => null
            };
            target?.Focus();
        }, DispatcherPriority.Input);
    }

    private void OnWizardKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SetupWizardViewModel vm) return;

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (IsInsideOpenComboBox(focused))
            return;

        if (e.Key is Key.Enter or Key.Return)
        {
            // Let a focused Button execute its own action (Back, Cancel, Launch, Link, etc.)
            if (focused is Button)
                return;

            // Smart field jump if the next required field on the same step is still empty
            if (focused == AddressTextBox && string.IsNullOrWhiteSpace(vm.Port))
            {
                PortTextBox.Focus();
                e.Handled = true;
                return;
            }
            if (focused == UsernameTextBox && string.IsNullOrWhiteSpace(vm.Password))
            {
                PasswordTextBox.Focus();
                e.Handled = true;
                return;
            }

            if (vm.IsReadyStep)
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
            // Never hijack Backspace while typing in a TextBox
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
                vm.CancelCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    private static bool IsInsideOpenComboBox(IInputElement? focused)
    {
        if (focused is ComboBox cb && cb.IsDropDownOpen)
            return true;
        if (focused is Visual visual)
        {
            var ancestor = visual.FindAncestorOfType<ComboBox>();
            if (ancestor is { IsDropDownOpen: true })
                return true;
        }
        return false;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SetupWizardViewModel vm)
            vm.CancelCommand.Execute(null);
        else
            Close();
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void OnDevModeLinkClick(object? sender, RoutedEventArgs e)
    {
        Logger.Info("Opening Emulation Revival Dev Mode info");
        Process.Start(new ProcessStartInfo(AppUrls.EmulationRevival) { UseShellExecute = true });
    }

    private static void OnPortKeyDown(object? sender, KeyEventArgs e)
    {
        var key = e.Key;
        if (key is Key.D0 or Key.D1 or Key.D2 or Key.D3 or Key.D4
            or Key.D5 or Key.D6 or Key.D7 or Key.D8 or Key.D9
            or Key.NumPad0 or Key.NumPad1 or Key.NumPad2 or Key.NumPad3 or Key.NumPad4
            or Key.NumPad5 or Key.NumPad6 or Key.NumPad7 or Key.NumPad8 or Key.NumPad9
            or Key.Back or Key.Delete or Key.Left or Key.Right or Key.Tab
            or Key.Home or Key.End or Key.Enter or Key.Return or Key.Escape)
            return;
        if ((key is Key.A or Key.C or Key.V or Key.X) && (e.KeyModifiers & KeyModifiers.Control) != 0) return;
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
}
