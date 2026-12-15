using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class CustomerPage : ContentPage, IQueryAttributable
{
    private readonly CustomerViewModel _viewModel;
    private Guid _id;

    public CustomerPage(CustomerViewModel viewModel)
    {
        Resources.Add("IsNotNullOrEmptyConverter", new CommunityToolkit.Maui.Converters.IsStringNotNullOrEmptyConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _id = query.TryGetValue(Routes.IdParameter, out var value) && value is Guid id ? id : Guid.Empty;
    }

    // Reload every time so the balance is fresh after Edit.
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.LoadAsync(_id);
    }
}
