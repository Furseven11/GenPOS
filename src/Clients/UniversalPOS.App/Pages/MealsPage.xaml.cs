using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class MealsPage : ContentPage
{
    private readonly MealsViewModel _viewModel;

    public MealsPage(MealsViewModel viewModel)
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
