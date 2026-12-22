using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class GadgetSettingsPage : ContentPage
{
    private readonly GadgetSettingsViewModel _viewModel;

    public GadgetSettingsPage(GadgetSettingsViewModel viewModel)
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
