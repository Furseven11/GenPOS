using System.ComponentModel;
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
        PinBox.ReturnCommand = viewModel.SignInCommand;
        PasswordBox.ReturnCommand = viewModel.SignInCommand;
        UsernameBox.ReturnCommand = new Command(() => PinBox.Focus());
        viewModel.PropertyChanged += OnViewModelChanged;

        // Layout only: fade the screen out once sign-in has succeeded and Home is ready.
        viewModel.LeaveAnimation = () => Motion.LeaveAsync(SignInLayout);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await Motion.EnterAsync(SignInLayout.Body);
        await _viewModel.LoadAsync();
    }

    // On a PC the PIN can be typed at once. Not on Android, where it would open the keyboard over the digits.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SignInViewModel.SelectedUser) && _viewModel.SelectedUser is not null
            && DeviceInfo.Current.Platform == DevicePlatform.WinUI)
        {
            Dispatcher.Dispatch(() => PinBox.Focus());
        }
    }
}
