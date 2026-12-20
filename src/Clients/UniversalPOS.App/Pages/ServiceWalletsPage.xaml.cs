using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class ServiceWalletsPage : ContentPage
{
    private readonly ServiceWalletsViewModel _viewModel;

    public ServiceWalletsPage(ServiceWalletsViewModel viewModel)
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
