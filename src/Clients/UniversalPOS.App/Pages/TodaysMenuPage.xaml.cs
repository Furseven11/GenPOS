using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class TodaysMenuPage : ContentPage
{
    private readonly TodaysMenuViewModel _viewModel;

    public TodaysMenuPage(TodaysMenuViewModel viewModel)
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
