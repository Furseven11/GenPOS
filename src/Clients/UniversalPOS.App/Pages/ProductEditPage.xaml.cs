using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Loads once per visit, so returning from the approval or lock screen keeps what was typed.</summary>
public partial class ProductEditPage : ContentPage, IQueryAttributable
{
    private readonly ProductEditViewModel _viewModel;
    private Guid? _id;
    private string? _barcode;
    private bool _loaded;

    public ProductEditPage(ProductEditViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _id = query.TryGetValue(Routes.IdParameter, out var value) && value is Guid id ? id : null;
        _barcode = query.TryGetValue(Routes.BarcodeParameter, out var code) ? code as string : null;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await _viewModel.LoadAsync(_id, _barcode);
    }
}
