using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class StockItemPage : ContentPage, IQueryAttributable
{
    private readonly StockItemViewModel _viewModel;
    private Guid _id;

    public StockItemPage(StockItemViewModel viewModel)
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

    // Reloads on every visit so the numbers are current after posting a document.
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync(_id);
    }
}
