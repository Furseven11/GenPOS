using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>One delivery of the Delivery report.</summary>
public partial class DeliveryPage : ContentPage, IQueryAttributable
{
    private readonly DeliveryViewModel _viewModel;

    public DeliveryPage(DeliveryViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.TryGetValue(Routes.DeliveryParameter, out var value) && value is DeliveryPageData data)
        {
            _viewModel.Show(data);
        }
    }
}
