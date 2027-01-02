using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>The Delivery report: a table where it fits, and one card per delivery on phones and the Z108.</summary>
public partial class DeliveryReportPage : ContentPage, IQueryAttributable
{
    /// <summary>The table needs this much room.</summary>
    private const double TableWidth = 820;

    private readonly DeliveryReportViewModel _viewModel;
    private bool? _table;
    private bool _loaded;

    public DeliveryReportPage(DeliveryReportViewModel viewModel)
    {
        InitializeComponent();
        if (DeviceInfo.Idiom != DeviceIdiom.Desktop)
        {
            // A small screen keeps its rows: the choices and the total slide away with the list.
            TopPlace.Content = null;
            List.Header = Top;
        }

        BindingContext = _viewModel = viewModel;
        Body.SizeChanged += (_, _) => Arrange(Body.Width);
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query) => _viewModel.Area = query.AreaOf() ?? _viewModel.Area;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_loaded)
        {
            _loaded = true;
            await _viewModel.LoadAsync();
        }
    }

    private void Arrange(double width)
    {
        var table = width >= TableWidth;
        if (width <= 0 || table == _table)
        {
            return;
        }

        _table = table;
        Columns.IsVisible = table;
        List.ItemTemplate = (DataTemplate)Resources[table ? "TableRow" : "DeliveryCard"];
    }
}
