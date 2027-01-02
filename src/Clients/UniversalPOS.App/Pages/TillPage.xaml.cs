using System.ComponentModel;
using SkiaSharp.Extended.UI.Controls;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Pages;

/// <summary>
/// The Sell and Carinderia till. Wide screens show the products and the sale side by side. Phones, the Z108 and narrow windows give the
/// whole screen to one of them at a time (docs/SPRINT-34.md): the products with the cart bar below, or the sale with Pay.
/// </summary>
public partial class TillPage : ContentPage, IQueryAttributable, IGoesBack
{
    private enum ScreenKind
    {
        Unknown,

        /// <summary>Products and sale side by side.</summary>
        Wide,

        /// <summary>One at a time: the Z108, upright tablets, narrow windows.</summary>
        Narrow,

        /// <summary>As narrow, with smaller texts and the name of a sale line on a row of its own.</summary>
        Phone,
    }

    private bool _openOrders;
    private Guid? _storeOrder;
    private (Guid? Quotation, Guid? Reservation, Guid? Job) _agreed;

    /// <summary>From this width the products and the sale sit side by side.</summary>
    private const double SideBySideWidth = 900;

    /// <summary>Below this width a screen counts as a phone.</summary>
    private const double PhoneWidth = 480;

    /// <summary>Narrow screens: product cards are about this wide or more, but there are at least two in a row.</summary>
    private const double MinTileWidth = 240;

    /// <summary>Narrow windows on a PC: a message under the products takes less height than this, and the cards keep their size.</summary>
    private const double MessageHeight = 70;

    private const string SmallTilesKey = "till.smalltiles";

    private const string ListViewKey = "till.listview";

    public static readonly BindableProperty TileWidthProperty = BindableProperty.Create(nameof(TileWidth), typeof(double), typeof(TillPage), 168.0);

    public static readonly BindableProperty TileHeightProperty = BindableProperty.Create(nameof(TileHeight), typeof(double), typeof(TillPage), 150.0);

    public static readonly BindableProperty InitialsSizeProperty = BindableProperty.Create(nameof(InitialsSize), typeof(double), typeof(TillPage), 26.0);

    private readonly TillViewModel _viewModel;

    /// <summary>How to put back what the narrow layout moved and changed; a PC window can be made wide again.</summary>
    private readonly Stack<Action> _undo = new();
    private ScreenKind _kind;
    private bool _smallTiles = Preferences.Default.Get(SmallTilesKey, true);
    private bool _listView = Preferences.Default.Get(ListViewKey, false);
    private bool _cartOpen;
    private bool _hadLines;
    private Size _tileArea;

    /// <summary>Width of a product card on a narrow screen with the gap after it: the cards share the row evenly.</summary>
    public double TileWidth
    {
        get => (double)GetValue(TileWidthProperty);
        private set => SetValue(TileWidthProperty, value);
    }

    /// <summary>Height of a product card on a narrow screen with the gap under it: two or three rows fill the screen.</summary>
    public double TileHeight
    {
        get => (double)GetValue(TileHeightProperty);
        private set => SetValue(TileHeightProperty, value);
    }

    /// <summary>Initials of a product without a photo: smaller on low cards, where they stand under the stock.</summary>
    public double InitialsSize
    {
        get => (double)GetValue(InitialsSizeProperty);
        private set => SetValue(InitialsSizeProperty, value);
    }

    public TillPage(TillViewModel viewModel)
    {
        Resources.Add("InvertedBoolConverter", new CommunityToolkit.Maui.Converters.InvertedBoolConverter());
        Resources.Add("IsNotNullConverter", new CommunityToolkit.Maui.Converters.IsNotNullConverter());
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelChanged;
        Root.SizeChanged += (_, _) => Arrange();
        TileScroll.SizeChanged += (_, _) => SizeTiles();
    }

    /// <summary>The Carinderia screen opens this page as the Carinderia till, optionally on the Orders panel.</summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _viewModel.SetMode(query.TryGetValue(Routes.ModeParameter, out var mode) && mode is string m && m == Routes.FoodMode);
        _viewModel.Area = query.AreaOf();
        _openOrders = query.TryGetValue(Routes.PanelParameter, out var panel) && panel is string p && p == Routes.OrdersPanel;
        Guid? Id(string key) => query.TryGetValue(key, out var value) && value is Guid id ? id : null;
        _agreed = (Id(Routes.QuotationParameter), Id(Routes.ReservationParameter), Id(Routes.JobParameter));
        _storeOrder = Id(Routes.StoreOrderParameter);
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

        if (_storeOrder is { } order)
        {
            _storeOrder = null;
            await _viewModel.OpenStoreOrderAsync(order);
        }
    }

    protected override void OnDisappearing()
    {
        _viewModel.Unload();
        base.OnDisappearing();
    }

    /// <summary>Back from the payment goes to the sale, and from the sale to the products, before it leaves the till.</summary>
    public bool GoBack()
    {
        if (_viewModel.SaleDoneOpen)
        {
            _viewModel.CloseSaleDoneCommand.Execute(null);
            return true;
        }

        if (_kind is not (ScreenKind.Narrow or ScreenKind.Phone))
        {
            return false;
        }

        if (_viewModel.ShowTiles)
        {
            var wasOpen = _cartOpen;
            _cartOpen = false;
            ShowPanes();
            return wasOpen;
        }

        _viewModel.BackToTilesCommand.Execute(null);
        return true;
    }

    /// <summary>The Back key of Android does what Back in the top bar does; that one asks about a sale that is not paid.</summary>
    protected override bool OnBackButtonPressed()
    {
        _ = AppChrome.Current?.BackAsync();
        return true;
    }

    /// <summary>Layout only: side by side on wide screens, one at a time on narrow ones.</summary>
    private void Arrange()
    {
        if (Root.Width <= 0)
        {
            return;
        }

        var kind = Root.Width >= SideBySideWidth ? ScreenKind.Wide : Root.Width >= PhoneWidth ? ScreenKind.Narrow : ScreenKind.Phone;
        if (_kind == kind)
        {
            return;
        }

        while (_undo.TryPop(out var undo))
        {
            undo();
        }

        _kind = kind;
        _tileArea = default;
        Root.ColumnDefinitions.Clear();
        Root.RowDefinitions.Clear();
        Root.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(3, GridUnitType.Star)));
        Root.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        if (kind == ScreenKind.Wide)
        {
            // Products on the left, the sale on the right.
            Root.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(2, GridUnitType.Star)));
            Grid.SetRow(CartPane, 0);
            Grid.SetColumn(CartPane, 1);
            Grid.SetRow(BottomBar, 0);
        }
        else
        {
            // Below the products: the cart bar, or the open sale.
            Root.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(CartPane, 1);
            Grid.SetColumn(CartPane, 0);
            Grid.SetRow(BottomBar, 1);
            UseNarrowLayout();
            if (kind == ScreenKind.Phone)
            {
                UsePhoneSizes();
            }
        }

        ShowPanes();
    }

    private void Set(BindableObject target, BindableProperty property, object? value)
    {
        var was = target.IsSet(property);
        var old = target.GetValue(property);
        _undo.Push(() =>
        {
            if (was)
            {
                target.SetValue(property, old);
            }
            else
            {
                target.ClearValue(property);
            }
        });
        target.SetValue(property, value);
    }

    private void Move(View view, Layout to, int? at = null)
    {
        var from = (Layout)view.Parent;
        var index = from.IndexOf(view);
        from.Remove(view);
        to.Insert(at ?? to.Count, view);
        _undo.Push(() =>
        {
            to.Remove(view);
            from.Insert(index, view);
        });
    }

    private void UseNarrowLayout()
    {
        Set(Root, Microsoft.Maui.Controls.Layout.PaddingProperty, new Thickness(10));
        Set(Root, Grid.RowSpacingProperty, 8.0);
        Set(CartPane, Border.PaddingProperty, new Thickness(10));

        // Products: categories first, then the scan box, then the cards.
        Set(CategoryRow, Grid.RowProperty, 0);
        Set(ScanRow, Grid.RowProperty, 1);
        Set(ScanBox, FlexLayout.BasisProperty, new Microsoft.Maui.Layouts.FlexBasis(120));
        Set(TileList, BindableLayout.ItemTemplateProperty, Resources[_listView ? "ListTile" : "GridTile"]);
        MarkView();
        Set(TileScroll, View.MarginProperty, new Thickness(0, 0, -8, 0));

        // Drawer, Held carts, Sales and the others share one sideways-scrolling row that More opens, under the choice of view.
        var tools = new List<View> { DrawerButton };
        tools.AddRange(ScanRow.Children.OfType<View>().Where(v => v != ScanBox && v != OrdersButton && v != MoreButton));
        foreach (var tool in tools)
        {
            Move(tool, PhoneTools);
            Set(tool, View.MarginProperty, new Thickness(0, 0, 8, 8));
        }

        foreach (var button in new[] { OrdersButton, MoreButton })
        {
            Set(button, FlexLayout.GrowProperty, 0f);
        }

        // The sale: the order buttons and the discount and customer rows scroll with the items; Hold and Clear sit on top, and the
        // total shares a line with Pay, so the items keep the height.
        Move(OrderButtons, CartList);
        Move(SaleOptions, CartList);
        foreach (var button in new[] { ClearButton, HoldButton })
        {
            Move(button, SaleButtons);
            Set(button, StyleProperty, Resources["Small"]);
            Set(button, MinimumWidthRequestProperty, 64.0);
        }

        Set(SaleTools, IsVisibleProperty, false);
        Set(SaleButtons, IsVisibleProperty, true);
        Set(AddItemsButton, IsVisibleProperty, true);
        Set(PayRow, Grid.ColumnDefinitionsProperty,
            new ColumnDefinitionCollection(new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)));
        Move(TotalPanel, PayRow);
        Set(PayButton, Grid.ColumnProperty, 1);
        Set(PayButton, MinimumWidthRequestProperty, 140.0);
        Set(TotalPanel, Border.PaddingProperty, new Thickness(12, 6));
        Set(TotalLabel, Label.FontSizeProperty, 28.0);
        Set(SummaryLabel, Label.LineBreakModeProperty, LineBreakMode.TailTruncation);
        Set(SummaryLabel, Label.MaxLinesProperty, 1);
    }

    /// <summary>Phones, on top of the narrow layout: names of sale lines on a row of their own, and a smaller total.</summary>
    private void UsePhoneSizes()
    {
        Set(CartLines, BindableLayout.ItemTemplateProperty, Resources["PhoneLine"]);
        Set(CartPane, Border.PaddingProperty, new Thickness(8));
        Set(CartTitle, IsVisibleProperty, false);
        foreach (var button in SaleButtons.Children.OfType<Button>().Append(AddItemsButton))
        {
            Set(button, Button.PaddingProperty, new Thickness(9, 4));
            Set(button, Button.FontSizeProperty, 15.0);
            Set(button, MinimumWidthRequestProperty, 48.0);
        }


        // The amount over "3 items · VAT ₱41.47": beside each other, a large total hides the words.
        Set(TotalCaption, IsVisibleProperty, false);
        Move(TotalLabel, (Layout)TotalCaption.Parent, 0);
        Set(TotalLabel, Label.FontSizeProperty, 24.0);
        Set(PayButton, MinimumWidthRequestProperty, 120.0);
    }

    /// <summary>
    /// Narrow screens: the products with the cart bar, the open sale, or a panel such as the payment. While selling the scan box always
    /// stays, so that a scan is never lost.
    /// </summary>
    private void ShowPanes()
    {
        var narrow = _kind is ScreenKind.Narrow or ScreenKind.Phone;
        var cart = narrow && _cartOpen && _viewModel.ShowTiles;
        CategoryRow.IsVisible = !cart;
        TileScroll.IsVisible = !cart;
        MoreButton.IsVisible = narrow && !cart;
        CartPane.IsVisible = !narrow || cart;

        // The payment and the other panels with a sale of their own show their own errors.
        BottomBar.IsVisible = narrow && !cart && _viewModel.CanEditCart;
        if (narrow)
        {
            Root.RowDefinitions[0].Height = cart ? GridLength.Auto : GridLength.Star;
            Root.RowDefinitions[1].Height = cart ? GridLength.Star : GridLength.Auto;
        }
    }

    private void OnCartBarTapped(object? sender, TappedEventArgs e)
    {
        if (!_viewModel.ShowTiles)
        {
            _viewModel.BackToTilesCommand.Execute(null);
        }

        // The whole list, without the boxes for one item; an item sold by weight keeps them, because its kilos or pesos come next.
        if (_viewModel.Selected is { } selected && !_viewModel.CanEditAmount)
        {
            _viewModel.SelectLineCommand.Execute(selected);
        }

        _cartOpen = true;
        ShowPanes();
    }

    private void OnAddItemsClicked(object? sender, EventArgs e)
    {
        _cartOpen = false;
        ShowPanes();
        KeepScanning();
    }

    private void OnMoreClicked(object? sender, EventArgs e)
    {
        ToolsRow.IsVisible = !ToolsRow.IsVisible;
        KeepScanning();
    }

    private void OnViewClicked(object? sender, EventArgs e)
    {
        var list = sender == ListButton;
        if (!list)
        {
            _smallTiles = sender == SmallCardsButton; // a list keeps the last size of the cards
            Preferences.Default.Set(SmallTilesKey, _smallTiles);
        }

        Preferences.Default.Set(ListViewKey, list);
        var changed = list != _listView;
        _listView = list;
        _tileArea = default;
        SizeTiles();
        if (changed)
        {
            BindableLayout.SetItemTemplate(TileList, (DataTemplate)Resources[list ? "ListTile" : "GridTile"]);
        }

        MarkView();
        ToolsRow.IsVisible = false; // chosen: the products get the space back
        KeepScanning();
    }

    private void MarkView()
    {
        var chosen = _listView ? ListButton : _smallTiles ? SmallCardsButton : LargeCardsButton;
        foreach (var button in new[] { LargeCardsButton, SmallCardsButton, ListButton })
        {
            if (button == chosen)
            {
                button.SetDynamicResource(BackgroundColorProperty, "Teal");
                button.SetDynamicResource(Button.BorderColorProperty, "Teal");
                button.TextColor = Colors.White;
            }
            else
            {
                button.ClearValue(BackgroundColorProperty);
                button.ClearValue(Button.BorderColorProperty);
                button.ClearValue(Button.TextColorProperty);
            }
        }
    }

    /// <summary>On a PC a scanner types where the cursor is: after a button it goes back to the scan box. On phones that would open the keyboard.</summary>
    private void KeepScanning()
    {
        if (DeviceInfo.Platform == DevicePlatform.WinUI)
        {
            ScanEntry.Focus();
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TillViewModel.HasLines):
                // Cleared, held or paid: back to the products. An empty sale opened by hand stays open.
                _cartOpen &= _viewModel.HasLines || !_hadLines;
                _hadLines = _viewModel.HasLines;
                ShowPanes();
                break;
            case nameof(TillViewModel.CanEditCart):
                ShowPanes();
                break;
            case nameof(TillViewModel.SaleDoneOpen):
                PlaySaleDoneMark();
                KeepScanning(); // the next sale is open already, and its first scan closes the message
                break;
            case nameof(TillViewModel.Selected) when _viewModel.Selected is not null:
                // The list is rebuilt on every change: wait for its new layout before looking up where the line is.
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(100), ShowSelectedLine);
                break;
        }
    }

    /// <summary>
    /// Plays the check mark from its start each time "Sale complete" opens. Between sales it must be switched off, not only hidden:
    /// a finished animation that is still enabled keeps redrawing about 60 times a second.
    /// </summary>
    private void PlaySaleDoneMark()
    {
        var play = _viewModel.SaleDoneOpen && Motion.Enabled;
        SaleDoneMark.IsAnimationEnabled = false;
        SaleDoneMark.Progress = _viewModel.SaleDoneOpen && !play ? SaleDoneMark.Duration : TimeSpan.Zero;
        SaleDoneMark.IsAnimationEnabled = play;
    }

    // Read from the app's files after the page opens: a first sale can be done before that.
    private void OnSaleDoneMarkLoaded(object? sender, SKLottieAnimationLoadedEventArgs e) => PlaySaleDoneMark();

    private void OnSaleDoneMarkFailed(object? sender, SKLottieAnimationFailedEventArgs e)
    {
        SaleDoneMark.IsVisible = false;
        SaleDoneIcon.IsVisible = true;
    }

    /// <summary>New items go to the end of the cart: bring the selected one into view. Does nothing when it is already visible.</summary>
    private void ShowSelectedLine()
    {
        if (CartPane.IsVisible && _viewModel.Selected is { } selected && _viewModel.Lines.IndexOf(selected) is >= 0 and var at && at < CartLines.Count
            && CartLines[at] is Element line)
        {
            _ = CartScroll.ScrollToAsync(line, ScrollToPosition.MakeVisible, animated: false);
        }
    }

    /// <summary>
    /// Narrow screens: a list line is as wide as the screen, and 2 × 2 or 2 × 3 cards fill the space for products; the larger Z108 and tablets get more of them instead of huge ones.
    /// The keyboard or a message takes height for a moment only, so the cards keep their size then and the list scrolls.
    /// </summary>
    private void SizeTiles()
    {
        const double Gap = 8; // each card has it on its right and below; the list is that much wider than the pane
        if (_kind is not (ScreenKind.Narrow or ScreenKind.Phone) || SidePane.Width <= 0 || TileScroll.Height <= 0)
        {
            return;
        }

        var shrink = DeviceInfo.Platform == DevicePlatform.Android ? double.PositiveInfinity : MessageHeight;
        if (_tileArea.Width == SidePane.Width && TileScroll.Height <= _tileArea.Height && TileScroll.Height > _tileArea.Height - shrink)
        {
            return;
        }

        _tileArea = new Size(SidePane.Width, TileScroll.Height);
        var columns = Math.Max(2, Math.Floor(SidePane.Width / MinTileWidth));
        var large = Rows(2, 320);
        var small = Rows(3, 230);
        LargeCardsButton.Text = $"Grid {columns} × {large}";
        SmallCardsButton.Text = $"Grid {columns} × {small}";
        TileWidth = _listView ? SidePane.Width + Gap : Math.Floor((SidePane.Width + Gap) / columns);
        TileHeight = _listView
            ? Math.Ceiling(18 + (57 * TextScale())) // two lines of a name and the stock; FlexLayout gives a line without a height none at all
            : Math.Max(_smallTiles ? 136 : 190, Math.Floor((_tileArea.Height + Gap) / (_smallTiles ? small : large)));
        InitialsSize = TileHeight < 150 ? 20 : 26;

        // "Font size" in the settings of the device.
        static double TextScale()
        {
#if ANDROID
            return Math.Max(1, Platform.AppContext.Resources?.Configuration?.FontScale ?? 1);
#else
            return 1;
#endif
        }

        int Rows(int fewest, double highest) => Math.Max(fewest, (int)Math.Ceiling((_tileArea.Height + Gap) / highest));
    }
}
