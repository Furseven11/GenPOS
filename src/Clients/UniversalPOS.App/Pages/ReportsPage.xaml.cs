using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class ReportsPage : ContentPage, IQueryAttributable
{
    private readonly ReportsViewModel _viewModel;
    private bool _bir;
    private bool _food;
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
        _food = value is string f && f == ReportsViewModel.FoodMode;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_loaded)
        {
            _loaded = true;
            await _viewModel.LoadAsync(_bir, _food);
        }
    }
}
