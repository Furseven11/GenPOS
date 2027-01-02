using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>QR orders (docs/SPRINT-48.md): the list, with the open order beside it where there is room.</summary>
public partial class StoreOrdersPage : ContentPage, IQueryAttributable, IGoesBack
{
    private const double SideBySideWidth = 820;

    private readonly StoreOrdersViewModel _viewModel;
    private bool _shown;

    public StoreOrdersPage(StoreOrdersViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        Root.SizeChanged += (_, _) => Arrange();
    }

    /// <summary>The menu sends the service and the tool; there is only one list.</summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _shown = true;
        _viewModel.Start();
        await _viewModel.LoadAsync();
    }

    protected override void OnDisappearing()
    {
        _shown = false;
        _viewModel.Stop();
        base.OnDisappearing();
    }

    public bool GoBack()
    {
        var open = _viewModel.Order.AsksMissing;
        _viewModel.Order.AsksMissing = false;
        return open;
    }

    private void Arrange()
    {
        var wide = Root.Width >= SideBySideWidth;
        if (Root.Width <= 0 || (wide == _viewModel.IsWide && Root.ColumnDefinitions.Count > 0))
        {
            return;
        }

        _viewModel.IsWide = wide;
        Root.ColumnDefinitions = wide
            ? [new ColumnDefinition(new GridLength(5, GridUnitType.Star)), new ColumnDefinition(new GridLength(7, GridUnitType.Star))]
            : [new ColumnDefinition(GridLength.Star)];
        OrderPane.IsVisible = wide;
        if (_shown)
        {
            _ = _viewModel.LoadAsync();
        }
    }
}
