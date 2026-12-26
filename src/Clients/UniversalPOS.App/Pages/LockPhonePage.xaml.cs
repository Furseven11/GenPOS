using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>The lock screen on phones. Layout only: <see cref="LockViewModel"/> does the same work as on <see cref="LockPage"/>.</summary>
public partial class LockPhonePage : ContentPage
{
    public LockPhonePage(LockViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
        PinBox.ReturnCommand = viewModel.UnlockCommand;
        PasswordBox.ReturnCommand = viewModel.UnlockCommand;
        VersionLabel.Text = AppChrome.Current?.Version ?? $"v{AppInfo.Current.VersionString}";
    }

    // The Android back button must not get past the lock screen.
    protected override bool OnBackButtonPressed() => true;
}
