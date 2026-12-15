using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class CatalogSetupPage : ContentPage
{
    private readonly CatalogSetupViewModel _viewModel;
    private bool _loaded;

    public CatalogSetupPage(CatalogSetupViewModel viewModel)
    {
        Resources.Add("InvertedBoolConverter", new CommunityToolkit.Maui.Converters.InvertedBoolConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await _viewModel.LoadAsync();
    }
}
