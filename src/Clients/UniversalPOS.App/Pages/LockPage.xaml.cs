using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Shown modally over the current screen while the session is locked.</summary>
public partial class LockPage : ContentPage
{
    public LockPage(LockViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
        PinPad.SubmitCommand = viewModel.UnlockCommand;
        PasswordBox.ReturnCommand = viewModel.UnlockCommand;
    }

    // The Android back button must not get past the lock screen.
    protected override bool OnBackButtonPressed() => true;
}
