using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Sign-in on phones. Layout only: <see cref="SignInViewModel"/> does the same work as on <see cref="SignInPage"/>.</summary>
public partial class SignInPhonePage : ContentPage
{
    private readonly SignInViewModel _viewModel;

    public SignInPhonePage(SignInViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        PinBox.ReturnCommand = viewModel.SignInCommand;
        PasswordBox.ReturnCommand = viewModel.SignInCommand;
        UsernameBox.ReturnCommand = new Command(() => PinBox.Focus());
        VersionLabel.Text = AppChrome.Current?.Version ?? $"v{AppInfo.Current.VersionString}";

        viewModel.LeaveAnimation = () => Motion.LeaveAsync(Root);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await Motion.EnterAsync(Body);
        await _viewModel.LoadAsync();
    }
}
