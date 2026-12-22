using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class MenuBoardPage : ContentPage
{
    private readonly MenuBoardViewModel _viewModel;

    public MenuBoardPage(MenuBoardViewModel viewModel)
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
