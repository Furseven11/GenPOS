using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class ManagePage : ContentPage
{
    private readonly ManageViewModel _viewModel;

    public ManagePage(ManageViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Load();
    }
}
