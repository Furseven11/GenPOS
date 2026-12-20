using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Shown modally over the current screen while the session is locked.</summary>
public partial class LockPage : ContentPage
{
    public LockPage(LockViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = ViewModel = viewModel;
        PinPad.SubmitCommand = viewModel.UnlockCommand;
        PasswordBox.ReturnCommand = viewModel.UnlockCommand;
    }

    public LockViewModel ViewModel { get; }

    // The Android back button must not get past the lock screen.
    protected override bool OnBackButtonPressed() => true;
}
