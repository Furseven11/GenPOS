using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class CustomerEditPage : ContentPage, IQueryAttributable
{
    private readonly CustomerEditViewModel _viewModel;
    private Guid? _id;
    private bool _loaded;

    public CustomerEditPage(CustomerEditViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _id = query.TryGetValue(Routes.IdParameter, out var value) && value is Guid id ? id : null;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_loaded)
        {
            _loaded = true;
            await _viewModel.LoadAsync(_id);
        }
    }
}
