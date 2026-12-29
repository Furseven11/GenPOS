using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class StockDocumentsPage : ContentPage, IQueryAttributable
{
    private readonly StockDocumentsViewModel _viewModel;

    public StockDocumentsPage(StockDocumentsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _viewModel.Area = query.AreaOf() ?? _viewModel.Area;
        _viewModel.Counting |= query.TryGetValue(Routes.ModeParameter, out var mode) && mode is Routes.CountMode;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}
