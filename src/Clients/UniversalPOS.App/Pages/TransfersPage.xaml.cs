using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class TransfersPage : ContentPage
{
    private readonly TransfersViewModel _viewModel;

    public TransfersPage(TransfersViewModel viewModel)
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
