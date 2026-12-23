using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class TodaysMenuPage : ContentPage, IQueryAttributable
{
    private readonly TodaysMenuViewModel _viewModel;

    public TodaysMenuPage(TodaysMenuViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _viewModel.Area = query.AreaOf() ?? _viewModel.Area;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}
