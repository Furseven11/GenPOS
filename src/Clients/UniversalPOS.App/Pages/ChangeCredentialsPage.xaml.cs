using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class ChangeCredentialsPage : ContentPage
{
    private readonly ChangeCredentialsViewModel _viewModel;

    public ChangeCredentialsPage(ChangeCredentialsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}
