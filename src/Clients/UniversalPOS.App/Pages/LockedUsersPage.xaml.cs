using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class LockedUsersPage : ContentPage
{
    private readonly LockedUsersViewModel _viewModel;

    public LockedUsersPage(LockedUsersViewModel viewModel)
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
