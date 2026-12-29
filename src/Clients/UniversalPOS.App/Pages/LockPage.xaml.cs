using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Shown modally over the current screen while the session is locked.</summary>
public partial class LockPage : ContentPage
{
    public LockPage(LockViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
        PinBox.ReturnCommand = viewModel.UnlockCommand;
        PasswordBox.ReturnCommand = viewModel.UnlockCommand;
    }

    // On a PC the PIN can be typed at once. Not on Android, where it would open the keyboard over the digits.
    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (DeviceInfo.Current.Platform == DevicePlatform.WinUI)
        {
            Dispatcher.Dispatch(() => PinBox.Focus());
        }
    }

    // The Android back button must not get past the lock screen.
    protected override bool OnBackButtonPressed() => true;
}
