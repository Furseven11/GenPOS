using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Application.Catalog;

namespace UniversalPOS.App.Pages;

public partial class ProductsPage : ContentPage, IQueryAttributable
{
    private readonly ProductsViewModel _viewModel;

    public ProductsPage(ProductsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _viewModel.Area = query.AreaOf() ?? _viewModel.Area;
        _viewModel.Kind = query.TryGetValue(Routes.KindParameter, out var kind) && kind is ProductKind k ? k : _viewModel.Kind;
        _viewModel.Picking |= query.TryGetValue(Routes.ModeParameter, out var mode) && mode is string m && m == Routes.PickMode;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}
