using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class ItemSizesPage : ContentPage
{
    private readonly ItemSizesViewModel _viewModel;

    public ItemSizesPage(ItemSizesViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}
