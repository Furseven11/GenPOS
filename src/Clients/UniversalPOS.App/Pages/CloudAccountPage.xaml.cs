using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Loads once per visit, so returning from the approval or lock screen keeps what was typed.</summary>
public partial class CloudAccountPage : ContentPage
{
    private readonly CloudAccountViewModel _viewModel;
    private bool _loaded;

    public CloudAccountPage(CloudAccountViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await _viewModel.LoadAsync();
    }
}
