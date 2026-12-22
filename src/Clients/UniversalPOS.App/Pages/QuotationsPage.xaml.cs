using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class QuotationsPage : ContentPage
{
    private readonly QuotationsViewModel _viewModel;

    public QuotationsPage(QuotationsViewModel viewModel)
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
