using UniversalPOS.App.ViewModels;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.Pages;

/// <summary>Everything of one business on one screen (docs/SPRINT-15.md); each business has its own route and page type below.</summary>
public partial class BusinessHubPage : ContentPage
{
    private readonly BusinessHubViewModel _viewModel;

    protected BusinessHubPage(BusinessHubViewModel viewModel, BusinessArea area)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        viewModel.Area = area;
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}

public sealed class StoreHubPage(BusinessHubViewModel viewModel) : BusinessHubPage(viewModel, BusinessArea.Store);

public sealed class CarinderiaHubPage(BusinessHubViewModel viewModel) : BusinessHubPage(viewModel, BusinessArea.Carinderia);

public sealed class FastFoodHubPage(BusinessHubViewModel viewModel) : BusinessHubPage(viewModel, BusinessArea.FastFood);

public sealed class GadgetsHubPage(BusinessHubViewModel viewModel) : BusinessHubPage(viewModel, BusinessArea.Gadgets);
