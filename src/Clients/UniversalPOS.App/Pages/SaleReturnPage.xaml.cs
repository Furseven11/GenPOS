using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class SaleReturnPage : ContentPage, IQueryAttributable
{
    private readonly SaleReturnViewModel _viewModel;
    private Guid _id;
    private bool _loaded;

    public SaleReturnPage(SaleReturnViewModel viewModel)
    {
        Resources.Add("IsNotNullConverter", new CommunityToolkit.Maui.Converters.IsNotNullConverter());
        Resources.Add("IsNotNullOrEmptyConverter", new CommunityToolkit.Maui.Converters.IsStringNotNullOrEmptyConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _id = query.TryGetValue(Routes.IdParameter, out var value) && value is Guid id ? id : Guid.Empty;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        // Load once: the manager approval screen comes back here and must not clear the entered quantities.
        if (!_loaded)
        {
            _loaded = true;
            await _viewModel.LoadAsync(_id);
        }
    }
}
