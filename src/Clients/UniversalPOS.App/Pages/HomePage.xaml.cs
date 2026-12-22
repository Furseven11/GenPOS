using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Home dashboard: greeting, today's numbers, quick actions and what needs attention.</summary>
public partial class HomePage : ContentPage
{
    private readonly HomeViewModel _viewModel;

    public HomePage(HomeViewModel viewModel)
    {
        Resources.Add("InvertedBoolConverter", new CommunityToolkit.Maui.Converters.InvertedBoolConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.RefreshCommand.ExecuteAsync(null);
        await _viewModel.AskWhatIsSoldAsync();
    }
}
