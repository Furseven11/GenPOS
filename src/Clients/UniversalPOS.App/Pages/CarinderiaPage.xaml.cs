using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class CarinderiaPage : ContentPage
{
    private readonly CarinderiaViewModel _viewModel;

    public CarinderiaPage(CarinderiaViewModel viewModel)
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
