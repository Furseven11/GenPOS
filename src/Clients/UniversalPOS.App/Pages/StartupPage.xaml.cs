using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class StartupPage : ContentPage
{
    private readonly StartupViewModel _viewModel;
    private bool _started;

    public StartupPage(StartupViewModel viewModel)
    {
        Resources.Add("InvertedBoolConverter", new CommunityToolkit.Maui.Converters.InvertedBoolConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_started)
        {
            return;
        }

        _started = true;
        var route = await _viewModel.InitializeAsync();
        if (route is not null)
        {
            await Shell.Current.GoToAsync(route);
        }
    }
}
