using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class ReadingsPage : ContentPage
{
    private readonly ReadingsViewModel _viewModel;

    public ReadingsPage(ReadingsViewModel viewModel)
    {
        Resources.Add("IsNotNullOrEmptyConverter", new CommunityToolkit.Maui.Converters.IsStringNotNullOrEmptyConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    /// <summary>Reloads every time: the shift and readings change on other screens.</summary>
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}
