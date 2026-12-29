using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Application.Navigation;

namespace UniversalPOS.App.Pages;

/// <summary>Orders or Settings of one service (docs/SPRINT-25.md); the menu says which service and which tool.</summary>
public partial class ServiceToolPage : ContentPage, IQueryAttributable
{
    private readonly ServiceToolViewModel _viewModel;

    public ServiceToolPage(ServiceToolViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _viewModel.Area = query.AreaOf() ?? _viewModel.Area;
        _viewModel.Tool = query.TryGetValue(Routes.ToolParameter, out var value) && value is ServiceTool tool ? tool : _viewModel.Tool;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}
