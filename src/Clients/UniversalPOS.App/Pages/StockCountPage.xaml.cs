using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class StockCountPage : ContentPage, IQueryAttributable
{
    private readonly StockCountViewModel _viewModel;
    private Guid _id;
    private bool _loaded;

    public StockCountPage(StockCountViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _viewModel.Area = query.AreaOf();
        _id = query.TryGetValue(Routes.IdParameter, out var value) && value is Guid id ? id : Guid.Empty;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await _viewModel.LoadAsync(_id);
    }
}
