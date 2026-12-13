using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Settings: the setup, records and admin screens that used to sit on Home, plus sync status and sign out.</summary>
public partial class SettingsPage : ContentPage
{
    private readonly HomeViewModel _viewModel;

    public SettingsPage(HomeViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.RefreshCommand.ExecuteAsync(null);
    }
}
