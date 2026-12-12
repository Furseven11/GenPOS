using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class HomePage : ContentPage
{
    private readonly HomeViewModel _viewModel;

    public HomePage(HomeViewModel viewModel)
    {
        Resources.Add("IsNotNullConverter", new CommunityToolkit.Maui.Converters.IsNotNullConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.RefreshCommand.ExecuteAsync(null);
    }
}
