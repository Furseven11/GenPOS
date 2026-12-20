using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>Backup, restore and move to another device; also opened from first run (no sign-in yet).</summary>
public partial class BackupPage : ContentPage
{
    private readonly BackupViewModel _viewModel;

    public BackupPage(BackupViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();
        await _viewModel.LeaveAsync();
    }
}
