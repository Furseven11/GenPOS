using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class WholeBusinessPage : ContentPage
{
    private readonly WholeBusinessViewModel _viewModel;

    public WholeBusinessPage(WholeBusinessViewModel viewModel)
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
