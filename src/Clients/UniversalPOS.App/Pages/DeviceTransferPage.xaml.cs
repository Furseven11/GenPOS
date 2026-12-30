using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Loads once per visit, so returning from the lock screen keeps what was typed.</summary>
public partial class DeviceTransferPage : ContentPage
{
    private readonly DeviceTransferViewModel _viewModel;
    private bool _loaded;

    public DeviceTransferPage(DeviceTransferViewModel viewModel)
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
