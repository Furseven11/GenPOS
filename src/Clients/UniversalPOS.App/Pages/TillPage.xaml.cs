using System.ComponentModel;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class TillPage : ContentPage, IQueryAttributable
{
    private bool _openOrders;
    private (Guid? Quotation, Guid? Reservation, Guid? Job) _agreed;

    /// <summary>Below this width (the Z108's portrait screen) the cart sits above the tiles instead of beside them.</summary>
    private const double SideBySideWidth = 900;

    private static bool IsPhone => DeviceInfo.Idiom == DeviceIdiom.Phone;

    private readonly TillViewModel _viewModel;
    private bool? _wide;

    public TillPage(TillViewModel viewModel)
    {
        Resources.Add("InvertedBoolConverter", new CommunityToolkit.Maui.Converters.InvertedBoolConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        if (IsPhone)
        {
            ScrollOptionsWithCart();
            MoveToolsAboveTiles();
        }

        _viewModel.PropertyChanged += OnViewModelChanged;
        Root.SizeChanged += (_, _) => Arrange();
    }

    /// <summary>The Carinderia screen opens this page as the Carinderia till, optionally on the Orders panel.</summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _viewModel.SetMode(query.TryGetValue(Routes.ModeParameter, out var mode) && mode is string m && m == Routes.FoodMode);
        _openOrders = query.TryGetValue(Routes.PanelParameter, out var panel) && panel is string p && p == Routes.OrdersPanel;
        Guid? Id(string key) => query.TryGetValue(key, out var value) && value is Guid id ? id : null;
        _agreed = (Id(Routes.QuotationParameter), Id(Routes.ReservationParameter), Id(Routes.JobParameter));
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ScanEntry.Focus();
        await _viewModel.LoadAsync();
        if (_openOrders)
        {
            _openOrders = false;
            await _viewModel.ShowOrdersCommand.ExecuteAsync(null);
        }

        if (_agreed != default)
        {
            var (quotation, reservation, job) = _agreed;
            _agreed = default;
            await _viewModel.OpenAgreedAsync(quotation, reservation, job);
        }
    }

    protected override void OnDisappearing()
    {
        _viewModel.Unload();
        base.OnDisappearing();
    }

    /// <summary>
    /// Phones: the order buttons and the discount and customer rows scroll with the items instead of staying above the
    /// total, where they left the items no room. The total and Pay stay in view.
    /// </summary>
    private void ScrollOptionsWithCart()
    {
        foreach (var options in new View[] { OrderButtons, SaleOptions })
        {
            ((Layout)options.Parent).Remove(options);
            CartList.Add(options);
        }
    }

    /// <summary>
    /// Phones: Drawer, Held carts, Sales and the other buttons share one sideways-scrolling row that scrolls away with the
    /// tiles. In rows of their own they took the height that the cart items need.
    /// </summary>
    private void MoveToolsAboveTiles()
    {
        SaleTools.Remove(DrawerButton);
        ((Layout)SaleTools.Parent).Remove(SaleTools);
        var tools = new List<View> { DrawerButton };
        tools.AddRange(ScanRow.Children.OfType<View>().Where(v => v != ScanBox));
        tools.Add(SaleTools);
        foreach (var tool in tools)
        {
            ScanRow.Remove(tool);
            tool.Margin = new Thickness(0, 0, 8, 8);
            PhoneTools.Add(tool);
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TillViewModel.ShowTiles))
        {
            SizeStackedRows();
        }
        else if (e.PropertyName == nameof(TillViewModel.Selected) && _viewModel.Selected is not null)
        {
            // The list is rebuilt on every change: wait for its new layout before looking up where the line is.
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(100), ShowSelectedLine);
        }
    }

    /// <summary>New items go to the end of the cart: bring the selected one into view. Does nothing when it is already visible.</summary>
    private void ShowSelectedLine()
    {
        if (_viewModel.Selected is { } selected && _viewModel.Lines.IndexOf(selected) is >= 0 and var at && at < CartLines.Count
            && CartLines[at] is Element line)
        {
            _ = CartScroll.ScrollToAsync(line, ScrollToPosition.MakeVisible, animated: false);
        }
    }

    /// <summary>Phones: the cart gets a little more than half while selling; payment and the other panels get an even half.</summary>
    private void SizeStackedRows()
    {
        if (_wide != false)
        {
            return;
        }

        var (cart, side) = !IsPhone ? (5, 6) : _viewModel.ShowTiles ? (13, 11) : (1, 1);
        Root.RowDefinitions[0].Height = new GridLength(cart, GridUnitType.Star);
        Root.RowDefinitions[1].Height = new GridLength(side, GridUnitType.Star);
    }

    /// <summary>Layout only: two columns on wide screens, two rows on narrow ones.</summary>
    private void Arrange()
    {
        var wide = Root.Width >= SideBySideWidth;
        if (_wide == wide || Root.Width <= 0)
        {
            return;
        }

        _wide = wide;
        Root.ColumnDefinitions.Clear();
        Root.RowDefinitions.Clear();
        if (wide)
        {
            // Products on the left, the sale on the right.
            Root.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(3, GridUnitType.Star)));
            Root.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(2, GridUnitType.Star)));
            Root.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            Grid.SetRow(SidePane, 0);
            Grid.SetColumn(SidePane, 0);
            Grid.SetRow(CartPane, 0);
            Grid.SetColumn(CartPane, 1);
        }
        else
        {
            Root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            Root.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            Root.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            SizeStackedRows();
            Grid.SetRow(CartPane, 0);
            Grid.SetColumn(CartPane, 0);
            Grid.SetRow(SidePane, 1);
            Grid.SetColumn(SidePane, 0);
        }
    }
}
