using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class PurchaseOrderPage : ContentPage, IQueryAttributable
{
    private readonly PurchaseOrderViewModel _viewModel;
    private Guid? _orderId;
    private Guid? _supplierId;
    private bool _loaded;

    public PurchaseOrderPage(PurchaseOrderViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _orderId = query.TryGetValue(Routes.IdParameter, out var id) && id is Guid g ? g : null;
        _supplierId = query.TryGetValue(Routes.SupplierParameter, out var s) && s is Guid sg ? sg : null;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_loaded)
        {
            _loaded = true;
            await _viewModel.LoadAsync(_orderId, _supplierId);
        }
    }
}
