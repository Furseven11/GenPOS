using System.ComponentModel;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

public partial class TillPage : ContentPage, IQueryAttributable
{
    private bool _openOrders;
    private (Guid? Quotation, Guid? Reservation, Guid? Job) _agreed;

    /// <summary>Below this width the cart and the tiles sit above each other instead of side by side.</summary>
    private const double SideBySideWidth = 900;

    /// <summary>Counter terminals: product cards are about this wide or more, but there are always at least two in a row.</summary>
    private const double MinTileWidth = 240;

    /// <summary>Counter terminals: from this page height the row with Drawer, Held carts and Sales starts open.</summary>
    private const double RoomForTools = 1000;

    /// <summary>Counter terminals: below this page height (Android's largest display size) the sale gets a little more than half.</summary>
    private const double TightHeight = 600;

    public static readonly BindableProperty TileWidthProperty = BindableProperty.Create(nameof(TileWidth), typeof(double), typeof(TillPage), MinTileWidth);

    private static bool IsPhone => DeviceInfo.Idiom == DeviceIdiom.Phone;

    private readonly TillViewModel _viewModel;
    private readonly bool _counter = IsCounterTerminal();
    private bool? _wide;
    private bool _fullList;

    /// <summary>Width of a product card on a counter terminal with the gap after it: the cards share the row evenly.</summary>
    public double TileWidth
    {
        get => (double)GetValue(TileWidthProperty);
        private set => SetValue(TileWidthProperty, value);
    }

    public TillPage(TillViewModel viewModel)
    {
        Resources.Add("InvertedBoolConverter", new CommunityToolkit.Maui.Converters.InvertedBoolConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        if (IsPhone || _counter)
        {
            ScrollOptionsWithCart();
            MoveToolsAboveTiles();
        }

        if (_counter)
        {
            UseCounterLayout();
        }

        _viewModel.PropertyChanged += OnViewModelChanged;
        Root.SizeChanged += (_, _) => Arrange();
        SidePane.SizeChanged += (_, _) => ShareTileRow();
    }

    /// <summary>
    /// Android terminals and small tablets held upright, such as the Z108 (8", 800 × 1280). Its Android display size setting
    /// decides how many units wide that is (400 to 800) and whether Android calls it a phone, so neither is enough alone:
    /// it is told apart from a real phone by its width or, at the largest setting, by its less tall shape.
    /// </summary>
    private static bool IsCounterTerminal()
    {
        if (DeviceInfo.Platform != DevicePlatform.Android || DeviceDisplay.MainDisplayInfo is not { Density: > 0, Width: > 0, Height: > 0 } screen)
        {
            return false;
        }

        var width = screen.Width / screen.Density;
        var shape = screen.Height / screen.Width;
        return width < SideBySideWidth && (!IsPhone || width >= 480 || shape < 1.7);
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

    /// <summary>
    /// Counter terminals: products on top as low, wide cards and the sale below them. Total and Pay share one line, Hold and
    /// Clear sit in the sale's title line, and the seldom-used buttons open with More, so both lists keep the height.
    /// </summary>
    private void UseCounterLayout()
    {
        Root.Padding = 10;
        Root.RowSpacing = 10;
        CartPane.Padding = 10;

        // The Carinderia till shows Dine-in and Take-out in this line instead of the title.
        CartTitle.SetBinding(IsVisibleProperty, static (TillViewModel v) => v.FoodEnabled,
            converter: (IValueConverter)Resources["InvertedBoolConverter"]);

        foreach (var button in new[] { ClearButton, HoldButton })
        {
            PayRow.Remove(button);
            button.Style = (Style)Resources["Small"];
            button.MinimumWidthRequest = 64;
            CounterCartButtons.Add(button);
        }

        CounterActions.IsVisible = true;

        ((Layout)TotalPanel.Parent).Remove(TotalPanel);
        PayRow.ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)];
        PayRow.Add(TotalPanel, 0);
        Grid.SetColumn(PayButton, 1);
        PayButton.MinimumWidthRequest = 140;
        TotalPanel.Padding = new Thickness(12, 6);
        TotalLabel.FontSize = 28;

        SummaryLabel.LineBreakMode = LineBreakMode.TailTruncation;
        SummaryLabel.MaxLines = 1;

        foreach (var button in new[] { OrdersButton, MoreButton })
        {
            PhoneTools.Remove(button);
            ScanRow.Add(button);
            FlexLayout.SetGrow(button, 0);
        }

        FlexLayout.SetBasis(ScanBox, 200);
        MoreButton.IsVisible = true;

        BindableLayout.SetItemTemplate(TileList, (DataTemplate)Resources["CounterTile"]);
        TileScroll.Margin = new Thickness(0, 0, -8, 0);
        ShowCounterPanes();
    }

    /// <summary>
    /// Counter terminals: the sale takes only the height it needs while it is empty, half the screen while selling, or all of it
    /// with "Full list". Payment and the other panels get the screen to themselves. While selling the scan box always stays, so
    /// that a scan is never lost.
    /// </summary>
    private void ShowCounterPanes()
    {
        var selling = _viewModel.ShowTiles;
        _fullList &= selling && _viewModel.HasLines;
        FullListButton.Text = _fullList ? "Products" : "Full list";
        CategoryRow.IsVisible = !_fullList;
        TileScroll.IsVisible = !_fullList;
        CartScroll.IsVisible = selling;
        FullListButton.IsEnabled = selling;

        // Beside a panel the pane stays for its messages and, where the sale can still change, its total and buttons.
        // The payment panel shows its own errors.
        CartPane.IsVisible = _viewModel.CanEditCart || _viewModel.HasInfo || (_viewModel.HasError && !_viewModel.ShowPayment);
        SizeStackedRows();
    }

    private void OnFullListClicked(object? sender, EventArgs e)
    {
        _fullList = !_fullList;
        ShowCounterPanes();
    }

    /// <summary>The buttons sit above the products, so from the full list More goes back to the products and shows them.</summary>
    private void OnMoreClicked(object? sender, EventArgs e)
    {
        ToolsRow.IsVisible = _fullList || !ToolsRow.IsVisible;
        _fullList = false;
        ShowCounterPanes();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_counter && e.PropertyName is nameof(TillViewModel.CanEditCart) or nameof(TillViewModel.HasLines) or nameof(TillViewModel.HasInfo)
                or nameof(TillViewModel.HasError))
        {
            ShowCounterPanes();
        }
        else if (e.PropertyName == nameof(TillViewModel.ShowTiles))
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

        if (_counter)
        {
            // Products or the open panel on top, the sale below.
            var sharesScreen = _viewModel.ShowTiles && _viewModel.HasLines;
            var tight = Root.Height is > 0 and < TightHeight;
            Root.RowDefinitions[0].Height = _fullList ? GridLength.Auto : new GridLength(sharesScreen && tight ? 0.8 : 1, GridUnitType.Star);
            Root.RowDefinitions[1].Height = sharesScreen ? GridLength.Star : GridLength.Auto;
            return;
        }

        var (cart, side) = !IsPhone ? (5, 6) : _viewModel.ShowTiles ? (13, 11) : (1, 1);
        Root.RowDefinitions[0].Height = new GridLength(cart, GridUnitType.Star);
        Root.RowDefinitions[1].Height = new GridLength(side, GridUnitType.Star);
    }

    private void ShareTileRow()
    {
        if (_counter && SidePane.Width > 0)
        {
            const double Gap = 8; // each card has it on its right; the list is that much wider than the pane
            var columns = Math.Max(2, Math.Floor(SidePane.Width / MinTileWidth));
            TileWidth = Math.Floor((SidePane.Width + Gap) / columns);
        }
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
            Grid.SetRow(CartPane, _counter ? 1 : 0);
            Grid.SetColumn(CartPane, 0);
            Grid.SetRow(SidePane, _counter ? 0 : 1);
            Grid.SetColumn(SidePane, 0);
            if (_counter)
            {
                ToolsRow.IsVisible = Root.Height >= RoomForTools;
                if (Root.Width < 480)
                {
                    CartTitle.RemoveBinding(IsVisibleProperty);
                    CartTitle.IsVisible = false; // the top bar already says Sell
                }
            }
        }
    }
}
