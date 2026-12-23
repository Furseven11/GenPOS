using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class JobsPage : ContentPage
{
    private readonly JobsViewModel _viewModel;

    public JobsPage(JobsViewModel viewModel)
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
