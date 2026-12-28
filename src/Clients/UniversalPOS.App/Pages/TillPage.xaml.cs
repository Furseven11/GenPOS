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

    /// <summary>Upright Android screens: product cards are about this wide or more, but there are at least two in a row, except on phones.</summary>
    private const double MinTileWidth = 240;

    /// <summary>Upright Android screens: from this page height the row with Drawer, Held carts and Sales starts open.</summary>
    private const double RoomForTools = 1000;

    /// <summary>Upright Android screens: below this page height (small phones, or the largest display size) the sale gets a little more than half.</summary>
    private const double TightHeight = 700;

    /// <summary>Upright Android screens: below this width (phones) a sale line has its name on a row of its own.</summary>
    private const double PhoneWidth = 480;

    public static readonly BindableProperty TileWidthProperty = BindableProperty.Create(nameof(TileWidth), typeof(double), typeof(TillPage), MinTileWidth);

    private static bool IsPhone => DeviceInfo.Idiom == DeviceIdiom.Phone;

    private readonly TillViewModel _viewModel;
    private readonly bool _upright = IsUprightAndroid();
    private bool? _wide;
    private bool _fullList;
    private bool _phone;

    /// <summary>Width of a product card on an upright Android screen with the gap after it: the cards share the row evenly.</summary>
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
        if (_upright)
        {
            ScrollOptionsWithCart();
            MoveToolsAboveTiles();
            UseUprightLayout();
        }

        _viewModel.PropertyChanged += OnViewModelChanged;
        Root.SizeChanged += (_, _) => Arrange();
        SidePane.SizeChanged += (_, _) => ShareTileRow();
    }

    /// <summary>
    /// Phones, Android terminals such as the Z108 (8", 800 × 1280) and small tablets, all held upright. The Z108's display size
    /// setting decides whether Android calls it a phone or a tablet, so its width counts too.
    /// </summary>
    private static bool IsUprightAndroid() =>
        DeviceInfo.Platform == DevicePlatform.Android
        && (IsPhone || DeviceDisplay.MainDisplayInfo is { Density: > 0, Width: > 0 } screen && screen.Width / screen.Density < SideBySideWidth);

    /// <summary>The Carinderia screen opens this page as the Carinderia till, optionally on the Orders panel.</summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _viewModel.SetMode(query.TryGetValue(Routes.ModeParameter, out var mode) && mode is string m && m == Routes.FoodMode);
        _viewModel.Area = query.AreaOf();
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
    /// Upright Android screens: the order buttons and the discount and customer rows scroll with the items instead of staying above the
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
    /// Upright Android screens: Drawer, Held carts, Sales and the other buttons share one sideways-scrolling row above the tiles. In rows of their own they took the height that the cart items need.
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
    /// Upright Android screens: products on top as low, wide cards and the sale below them. Total and Pay share one line, Hold and
    /// Clear sit in the sale's title line, and the seldom-used buttons open with More, so both lists keep the height.
    /// </summary>
    private void UseUprightLayout()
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
            SaleButtons.Add(button);
        }

        SaleActions.IsVisible = true;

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

        BindableLayout.SetItemTemplate(TileList, (DataTemplate)Resources["WideTile"]);
        TileScroll.Margin = new Thickness(0, 0, -8, 0);
        ShowUprightPanes();
    }

    /// <summary>Phones, on top of the upright layout: one product per row, names on a row of their own, and smaller buttons and total.</summary>
    private void UsePhoneSizes()
    {
        _phone = true;
        BindableLayout.SetItemTemplate(TileList, (DataTemplate)Resources["PhoneTile"]);
        BindableLayout.SetItemTemplate(CartLines, (DataTemplate)Resources["PhoneLine"]);
        FlexLayout.SetBasis(ScanBox, 120);
        CartPane.Padding = 8;

        // The top bar already says Sell.
        CartTitle.RemoveBinding(IsVisibleProperty);
        CartTitle.IsVisible = false;
        foreach (var button in new[] { ClearButton, HoldButton, FullListButton })
        {
            button.MinimumHeightRequest = 40;
        }

        // The amount over "3 items · VAT ₱41.47": beside each other, a large total hides the words.
        TotalCaption.IsVisible = false;
        ((Layout)TotalLabel.Parent).Remove(TotalLabel);
        ((Layout)TotalCaption.Parent).Insert(0, TotalLabel);
        TotalLabel.FontSize = 24;
        PayButton.MinimumWidthRequest = 120;
        ShareTileRow();
        PlaceSaleButtons();
    }

    /// <summary>Phones: Dine-in and Take-out leave no room for Hold and Clear in that line, so there they follow the items.</summary>
    private void PlaceSaleButtons()
    {
        Layout place = _viewModel.FoodEnabled ? CartList : SaleActions;
        if (_phone && SaleButtons.Parent != place)
        {
            ((Layout)SaleButtons.Parent).Remove(SaleButtons);
            place.Insert(_viewModel.FoodEnabled ? place.Count : 0, SaleButtons);
        }
    }

    /// <summary>
    /// Upright Android screens: the sale takes only the height it needs while it is empty, half the screen while selling, or all of it
    /// with "Full list". Payment and the other panels get the screen to themselves. While selling the scan box always stays, so
    /// that a scan is never lost.
    /// </summary>
    private void ShowUprightPanes()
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
        ShowUprightPanes();
    }

    /// <summary>The buttons sit above the products, so from the full list More goes back to the products and shows them.</summary>
    private void OnMoreClicked(object? sender, EventArgs e)
    {
        ToolsRow.IsVisible = _fullList || !ToolsRow.IsVisible;
        _fullList = false;
        ShowUprightPanes();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_upright && e.PropertyName is nameof(TillViewModel.CanEditCart) or nameof(TillViewModel.HasLines) or nameof(TillViewModel.HasInfo)
                or nameof(TillViewModel.HasError))
        {
            ShowUprightPanes();
        }
        else if (e.PropertyName == nameof(TillViewModel.FoodEnabled))
        {
            PlaceSaleButtons();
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

    /// <summary>Screens where the sale and the products are above each other: how they share the height.</summary>
    private void SizeStackedRows()
    {
        if (_wide != false)
        {
            return;
        }

        if (_upright)
        {
            // Products or the open panel on top, the sale below.
            var sharesScreen = _viewModel.ShowTiles && _viewModel.HasLines;
            var tight = Root.Height is > 0 and < TightHeight;
            Root.RowDefinitions[0].Height = _fullList ? GridLength.Auto : new GridLength(sharesScreen && tight ? 0.8 : 1, GridUnitType.Star);
            Root.RowDefinitions[1].Height = sharesScreen ? GridLength.Star : GridLength.Auto;
            return;
        }

        Root.RowDefinitions[0].Height = new GridLength(5, GridUnitType.Star);
        Root.RowDefinitions[1].Height = new GridLength(6, GridUnitType.Star);
    }

    private void ShareTileRow()
    {
        if (_upright && SidePane.Width > 0)
        {
            const double Gap = 8; // each card has it on its right; the list is that much wider than the pane
            var columns = _phone ? 1 : Math.Max(2, Math.Floor(SidePane.Width / MinTileWidth));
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
            Grid.SetRow(CartPane, _upright ? 1 : 0);
            Grid.SetColumn(CartPane, 0);
            Grid.SetRow(SidePane, _upright ? 0 : 1);
            Grid.SetColumn(SidePane, 0);
            if (_upright)
            {
                ToolsRow.IsVisible = Root.Height >= RoomForTools;
                if (Root.Width < PhoneWidth && !_phone)
                {
                    UsePhoneSizes();
                }
            }
        }
    }
}
