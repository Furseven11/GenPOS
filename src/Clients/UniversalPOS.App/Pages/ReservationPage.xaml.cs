using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class ReservationPage : ContentPage, IQueryAttributable
{
    private readonly ReservationViewModel _viewModel;
    private IDictionary<string, object> _query = new Dictionary<string, object>();
    private bool _loaded;

    public ReservationPage(ReservationViewModel viewModel)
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
        await _viewModel.LoadAsync(Get<Guid>(Routes.IdParameter), Get<Guid>(Routes.QuotationParameter), Get<bool>(Routes.TypeParameter) == true);
    }

    private T? Get<T>(string key)
        where T : struct => _query.TryGetValue(key, out var value) && value is T found ? found : null;
}
