using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class InstallmentsPage : ContentPage
{
    private readonly InstallmentsViewModel _viewModel;

    public InstallmentsPage(InstallmentsViewModel viewModel)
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
