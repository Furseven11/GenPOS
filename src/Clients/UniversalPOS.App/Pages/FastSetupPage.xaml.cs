using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class FastSetupPage : ContentPage
{
    private readonly FastSetupViewModel _viewModel;

    public FastSetupPage(FastSetupViewModel viewModel)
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
