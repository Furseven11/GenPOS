using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class RecipeEditPage : ContentPage, IQueryAttributable
{
    private readonly RecipeEditViewModel _viewModel;

    public RecipeEditPage(RecipeEditViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.TryGetValue(Routes.IdParameter, out var id) && id is Guid product && query.TryGetValue(Routes.UnitParameter, out var unit) && unit is Guid size)
        {
            _viewModel.Open(product, size);
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}
