using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class BirRegistrationPage : ContentPage
{
    private readonly BirRegistrationViewModel _viewModel;
    private bool _loaded;

    public BirRegistrationPage(BirRegistrationViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_loaded)
        {
            _loaded = true;
            await _viewModel.LoadAsync();
        }
    }
}
