using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Application.Navigation;

namespace UniversalPOS.App.Pages;

public partial class ServiceWalletsPage : ContentPage, IQueryAttributable
{
    private readonly ServiceWalletsViewModel _viewModel;

    public ServiceWalletsPage(ServiceWalletsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    /// <summary>The menu opens this page as Services, Wallets or Settings of E-wallet &amp; bills; other screens open all of it.</summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _viewModel.Tool = query.TryGetValue(Routes.ToolParameter, out var value) && value is ServiceTool tool ? tool : _viewModel.Tool;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync();
    }
}
