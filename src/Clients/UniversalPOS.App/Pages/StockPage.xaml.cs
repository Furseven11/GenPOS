using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.App.Pages;

public partial class StockPage : ContentPage, IQueryAttributable
{
    /// <summary>Changes of other tills that come together are shown together.</summary>
    private static readonly TimeSpan Gather = TimeSpan.FromSeconds(2);

    private readonly StockViewModel _viewModel;
    private readonly StockSyncState _stock;
    private bool _refreshing;

    public StockPage(StockViewModel viewModel, StockSyncState stock)
    {
        _stock = stock;
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _viewModel.Area = query.AreaOf() ?? _viewModel.Area;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _stock.StockChanged -= OnStockChanged;
        _stock.StockChanged += OnStockChanged;
        await _viewModel.LoadAsync();
    }

    protected override void OnDisappearing()
    {
        _stock.StockChanged -= OnStockChanged;
        base.OnDisappearing();
    }

    /// <summary>Android's Back closes the filter panel first.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (!_viewModel.FilterOpen)
        {
            return base.OnBackButtonPressed();
        }

        _viewModel.FilterOpen = false;
        return true;
    }

    private void OnStockChanged(object? sender, EventArgs e) => Dispatcher.Dispatch(async () =>
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        await Task.Delay(Gather);
        _refreshing = false;
        await _viewModel.RefreshAsync();
    });
}
