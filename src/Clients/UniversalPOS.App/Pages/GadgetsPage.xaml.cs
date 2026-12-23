using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class GadgetsPage : ContentPage
{
    private readonly GadgetsViewModel _viewModel;

    public GadgetsPage(GadgetsViewModel viewModel)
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
