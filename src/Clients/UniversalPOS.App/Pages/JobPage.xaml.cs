using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class JobPage : ContentPage, IQueryAttributable
{
    private readonly JobViewModel _viewModel;
    private IDictionary<string, object> _query = new Dictionary<string, object>();
    private bool _loaded;

    public JobPage(JobViewModel viewModel)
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
        await _viewModel.LoadAsync(Get<Guid>(Routes.IdParameter), _query.TryGetValue(Routes.JobParameter, out var start) ? start as JobStart : null);
    }

    private T? Get<T>(string key)
        where T : struct => _query.TryGetValue(key, out var value) && value is T found ? found : null;
}
