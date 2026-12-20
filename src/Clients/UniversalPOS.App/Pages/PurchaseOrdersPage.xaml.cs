using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class PurchaseOrdersPage : ContentPage
{
    private readonly PurchaseOrdersViewModel _viewModel;

    public PurchaseOrdersPage(PurchaseOrdersViewModel viewModel)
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
