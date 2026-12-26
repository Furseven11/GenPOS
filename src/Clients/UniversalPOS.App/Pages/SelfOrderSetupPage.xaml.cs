using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class SelfOrderSetupPage : ContentPage
{
    private readonly SelfOrderSetupViewModel _viewModel;

    public SelfOrderSetupPage(SelfOrderSetupViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }

    protected override void OnDisappearing()
    {
        _viewModel.Unload();
        base.OnDisappearing();
    }
}
