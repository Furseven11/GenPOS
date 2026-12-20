using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class StockDocumentsPage : ContentPage
{
    private readonly StockDocumentsViewModel _viewModel;

    public StockDocumentsPage(StockDocumentsViewModel viewModel)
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
