using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.Pages;

public partial class ReportsPage : ContentPage, IQueryAttributable
{
    private readonly ReportsViewModel _viewModel;
    private bool _bir;
    private BusinessArea? _area;
    private bool _tool;
    private bool _loaded;

    public ReportsPage(ReportsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _bir = query.TryGetValue(Routes.TypeParameter, out var value) && value is string s && s == ReportsViewModel.BirMode;
        _area = query.AreaOf();
        _tool = query.ContainsKey(Routes.ToolParameter);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_loaded)
        {
            _loaded = true;
            await _viewModel.LoadAsync(_bir, _area, _tool);
        }
    }
}
