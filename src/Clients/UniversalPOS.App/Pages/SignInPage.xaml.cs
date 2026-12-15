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
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}
