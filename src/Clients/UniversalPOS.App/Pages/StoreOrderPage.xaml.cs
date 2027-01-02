using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Application.StoreOrders;

namespace UniversalPOS.App.Pages;

/// <summary>One QR order on a screen of its own (docs/SPRINT-48.md).</summary>
public partial class StoreOrderPage : ContentPage, IQueryAttributable, IGoesBack
{
    private readonly StoreOrderViewModel _viewModel;
    private readonly StoreOrderSignal _signal;
    private Guid? _id;

    public StoreOrderPage(StoreOrderViewModel viewModel, StoreOrderSignal signal)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _signal = signal;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _id = query.TryGetValue(Routes.IdParameter, out var value) && value is Guid id ? id : _id;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _signal.OrdersChanged -= OnChanged;
        _signal.OrdersChanged += OnChanged;
        await _viewModel.LoadAsync(_id);
    }

    protected override void OnDisappearing()
    {
        _signal.OrdersChanged -= OnChanged;
        base.OnDisappearing();
    }

    public bool GoBack()
    {
        var open = _viewModel.AsksMissing;
        _viewModel.AsksMissing = false;
        return open;
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.Dispatch(() => _ = _viewModel.ReloadAsync());
}
