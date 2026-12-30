using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Goods from one service of this branch to another (docs/SPRINT-39.md).</summary>
public partial class ServiceMovePage : ContentPage, IQueryAttributable
{
    private readonly ServiceMoveViewModel _viewModel;
    private Guid? _product;

    public ServiceMovePage(ServiceMoveViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _viewModel.Area = query.AreaOf() ?? _viewModel.Area;
        _product = query.TryGetValue(Routes.ProductParameter, out var value) && value is Guid id ? id : null;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync(_product);
    }
}
