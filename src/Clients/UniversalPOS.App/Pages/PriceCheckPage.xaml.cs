using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class PriceCheckPage : ContentPage
{
    private readonly PriceCheckViewModel _viewModel;

    public PriceCheckPage(PriceCheckViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Load();
        ScanEntry.Focus();
    }

    protected override void OnDisappearing()
    {
        _viewModel.Unload();
        base.OnDisappearing();
    }
}
