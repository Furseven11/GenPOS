using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class SerialsPage : ContentPage, IQueryAttributable
{
    private readonly SerialsViewModel _viewModel;
    private IDictionary<string, object> _query = new Dictionary<string, object>();
    private bool _loaded;

    public SerialsPage(SerialsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _query = new Dictionary<string, object>(query);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded)
        {
            await _viewModel.ReturnAsync();
            return;
        }

        _loaded = true;
        await _viewModel.LoadAsync(_query.TryGetValue(Routes.SerialParameter, out var serial) ? serial as string : null);
    }
}
