using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class FirstUserPage : ContentPage
{
    private readonly FirstUserViewModel _viewModel;

    public FirstUserPage(FirstUserViewModel viewModel)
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
