using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.App.Pages;

public partial class StockDocumentPage : ContentPage, IQueryAttributable
{
    private readonly StockDocumentViewModel _viewModel;
    private Guid? _id;
    private StockDocumentType? _type;
    private Guid? _product;
    private bool _loaded;

    public StockDocumentPage(StockDocumentViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _viewModel.Area = query.AreaOf() ?? _viewModel.Area;
        _id = query.TryGetValue(Routes.IdParameter, out var value) && value is Guid id ? id : null;
        _type = query.TryGetValue(Routes.TypeParameter, out var t) && t is StockDocumentType type ? type : null;
        _product = query.TryGetValue(Routes.ProductParameter, out var p) && p is Guid product ? product : null;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await _viewModel.LoadAsync(_id, _type, _product);
    }
}
