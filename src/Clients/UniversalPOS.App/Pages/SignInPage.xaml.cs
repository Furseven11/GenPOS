using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class SignInPage : ContentPage
{
    private readonly SignInViewModel _viewModel;

    public SignInPage(SignInViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        PinPad.SubmitCommand = viewModel.SignInCommand;
        PasswordBox.ReturnCommand = viewModel.SignInCommand;
        UsernameBox.ReturnCommand = new Command(() => PinPad.FocusPin());

        // Layout only: fade the card out once sign-in has succeeded and Home is ready.
        viewModel.LeaveAnimation = () => Motion.LeaveAsync(Root);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await Motion.EnterAsync(Root);
        await _viewModel.LoadAsync();
    }
}
