using Microsoft.Maui.Controls.Shapes;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.Controls;

/// <summary>
/// The app frame used as the ControlTemplate of every signed-in screen (resource "AppChrome"): the menu, a white top bar
/// (back, title, branch, date and time, user, Lock) and the page content. A PC has the navy sidebar with every service
/// and its tools; phones and the Z108 have a bar at the bottom with the four places, and the tools of a service as tabs
/// under the top bar (docs/SPRINT-25.md). The header search box sits in the top bar; on phones it opens as a row under
/// the top bar from a search button. Layout only; the state lives in <see cref="AppChrome"/> and
/// <see cref="HeaderSearch"/>.
/// </summary>
public sealed class ChromeLayout : Grid
{
    /// <summary>From this width the menu is the sidebar; below it, the bar at the bottom.</summary>
    public const double WideWidth = 1000;

    private const double SidebarWidth = 244;

    /// <summary>Lower than this (the keyboard is open) the bottom bar and the tabs give their room to the screen.</summary>
    private const double RoomForBars = 440;

    /// <summary>Below this width the search box moves out of the top bar into its own row (phones).</summary>
    private const double InlineSearchWidth = 600;

    /// <summary>Wide screens show the store, clock and user chips from this width (room for the search box).</summary>
    private const double ChipsWidth = 1360;

    private static readonly NotEmptyConverter NotEmpty = new();

    private readonly Grid _main;
    private readonly View _sidebar;
    private readonly Grid _places;
    private readonly EvenGrid _tabs;
    private readonly Border _sellSwitch;
    private readonly Label _backButton;
    private readonly Label _title;
    private readonly HorizontalStackLayout _chips;
    private readonly Border _storeChip;
    private readonly Border _clockChip;
    private readonly Label _clockLabel;
    private readonly Border _profileButton;
    private readonly Label _profileName;
    private readonly Label _profileChevron;
    private readonly Border _profileMenu;
    private readonly BoxView _profileShade;
    private readonly BusyStrip _busy;
    private bool? _fullClock;
    private readonly Grid _topBar;
    private readonly HeaderSearch _search;
    private readonly Border _searchBox;
    private readonly Entry _searchEntry;
    private readonly Grid _searchButton;
    private readonly Grid _bagButton;
    private readonly Grid _searchRow;
    private readonly Border _results;
    private readonly BoxView _resultsShade;
    private bool? _inlineSearch;
    private bool _searchRowOpen;
    private bool? _wide;

    /// <summary>Layout of the last screen, so a new screen opens already arranged instead of jumping into place.</summary>
    private static bool? s_lastWide;

    /// <summary>The route of the page this frame is around; known once it is loaded.</summary>
    private string? _route;

    private bool _onTopOfMenuScreen;

    public ChromeLayout()
    {
        var chrome = AppChrome.Current ?? throw new InvalidOperationException("AppChrome must be created before any screen.");
        BindingContext = chrome;
        BackgroundColor = Res("PageBackground");

        _sidebar = BuildSidebar(chrome);
        _places = BuildPlaces(chrome);
        // Every tool in view: two even rows on a phone, one row where they fit. Nothing to slide, so nothing is missed.
        _tabs = new EvenGrid
        {
            MinColumnWidth = 82,
            MaxColumns = 8,
            Gap = 0,
            Padding = new Thickness(4, 0),
            BackgroundColor = Colors.White,
            IsVisible = false,
        };
        _sellSwitch = BuildSellSwitch(chrome);

        _backButton = IconButton(Symbols.ArrowBack, async () => await chrome.BackAsync());
        SemanticProperties.SetDescription(_backButton, "Back");
        _backButton.IsVisible = false;
        _title = new Label
        {
            FontFamily = "InterBold",
            FontSize = 20,
            TextColor = Res("Heading"),
            VerticalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
        };
        _chips = new HorizontalStackLayout { Spacing = 8, VerticalOptions = LayoutOptions.Center };
        _storeChip = Chip(Icons.Home, BindingBase.Create(static (AppChrome c) => c.StoreName),
            BindingBase.Create(static (AppChrome c) => c.StoreName, converter: NotEmpty));
        (_clockChip, _clockLabel) = ClockChip();
        _chips.Add(_storeChip);
        _chips.Add(_clockChip);

        (_profileButton, _profileName, _profileChevron) = BuildProfileButton(chrome);
        _profileMenu = BuildProfileMenu(chrome);
        _profileShade = new BoxView { Color = Colors.Transparent, IsVisible = false };
        _profileShade.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => SetProfileMenu(false)) });
        _busy = new BusyStrip();

        _search = chrome.CreateSearch();
        _search.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HeaderSearch.IsOpen))
            {
                ShowResults();
            }
        };
        (_searchBox, _searchEntry) = BuildSearchBox(_search);
        _searchButton = PictureButton(Icons.Search, "Search the app", () => SetSearchRow(!_searchRowOpen));
        _bagButton = BagButton(chrome);
        _searchRow = new Grid { Padding = new Thickness(12, 0, 12, 10), BackgroundColor = Colors.White, IsVisible = false };
        _results = BuildResults(_search);
        _resultsShade = new BoxView { Color = Colors.Transparent, IsVisible = false };
        _resultsShade.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => _search.Close()) });

        _topBar = new Grid
        {
            HeightRequest = 64,
            Padding = new Thickness(12, 0, 16, 0),
            ColumnSpacing = 8,
            BackgroundColor = Colors.White,
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
            },
        };
        _topBar.Add(_backButton, 0);
        _topBar.Add(_title, 1);
        _topBar.Add(_sellSwitch, 2);
        _topBar.Add(_chips, 4);
        _topBar.Add(_bagButton, 5);
        _topBar.Add(_searchButton, 6);
        _topBar.Add(_profileButton, 7);

        _main = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
            },
        };
        _main.Add(_topBar, 0, 0);
        _main.Add(_searchRow, 0, 1);
        var underBar = new VerticalStackLayout { Spacing = 0, Children = { _tabs, new BoxView { HeightRequest = 1, Color = Res("CardBorder") }, _busy } };
#if BETA
        underBar.Insert(0, new UniversalPOS.App.Beta.BetaStrip());
#endif
        _main.Add(underBar, 0, 2);
        _main.Add(new ContentPresenter(), 0, 3);
        _main.Add(_resultsShade, 0, 3);
        _main.Add(_results, 0, 3);
        _main.Add(_profileShade, 0, 3);
        _main.Add(_profileMenu, 0, 3);
        _main.Add(new ToastHost(), 0, 3);
        _main.Add(_places, 0, 4);
        _searchBox.SizeChanged += (_, _) => PlaceResults();

        Add(_main);
        Add(_sidebar);

        if (s_lastWide is { } lastWide)
        {
            ApplyLayout(lastWide);
        }

        var startWidth = Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Width ?? 0;
        ApplySearchLayout(startWidth <= 0 || startWidth >= InlineSearchWidth);

        SizeChanged += (_, _) => Arrange();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object? sender, EventArgs e)
    {
        var page = FindPage();
        if (page is not null)
        {
            ShowScreen(page);
        }

        if (page?.BindingContext is UniversalPOS.App.ViewModels.PageViewModel viewModel)
        {
            _busy.SetBinding(BusyStrip.IsBusyProperty, static (UniversalPOS.App.ViewModels.PageViewModel v) => v.IsBusy, source: viewModel);
            _busy.SetBinding(BusyStrip.IsSlowProperty, static (UniversalPOS.App.ViewModels.PageViewModel v) => v.IsSlow, source: viewModel);
        }

        var location = Shell.Current?.CurrentState?.Location?.OriginalString ?? string.Empty;
        AppChrome.Current?.SetActive(location);
        AppChrome.Current?.StartClock(Dispatcher);
        if (AppChrome.Current is { } chrome)
        {
            if (chrome.IsFresh)
            {
                chrome.IsFresh = false;
                return;
            }

            await chrome.RefreshAsync();
        }
    }

    /// <summary>Title, Back, tabs and the Sell switch of the page on show.</summary>
    private void ShowScreen(Page page)
    {
        _route = Routing.GetRoute(page);
        var depth = Shell.Current?.Navigation?.NavigationStack?.Count ?? 0;

        // Menu screens sit straight on Home and need no Back: the menu is always there, except under a full-screen till (ShowBars).
        _onTopOfMenuScreen = depth > 2;
        var tabs = AppChrome.Current?.TabsOf(_route) ?? [];
        if (tabs.Count > 0)
        {
            BindableLayout.SetItemTemplate(_tabs, new DataTemplate(() => TabButton(AppChrome.Current!)));
            BindableLayout.SetItemsSource(_tabs, tabs);
        }

        var switches = AppChrome.IsSell(_route) && depth <= 2 && AppChrome.Current is { SellTitle.Length: > 0, SellChoices.Count: > 1 };
        _sellSwitch.IsVisible = switches;
        _title.IsVisible = !switches;
        if (AppChrome.TitleOf(_route, true) is null)
        {
            _title.SetBinding(Label.TextProperty, static (Page p) => p.Title, source: page);
        }

        ShowBars();
    }

    private void ShowBars()
    {
        var wide = _wide == true;
        var room = Height <= 0 || Height >= RoomForBars;
        var fullScreen = !wide && AppChrome.IsFullScreen(_route ?? AppChrome.Current?.OpeningRoute);
        _places.IsVisible = !wide && room && !fullScreen;
        _backButton.IsVisible = _onTopOfMenuScreen || fullScreen;
        _bagButton.IsVisible = AppChrome.IsSell(_route ?? AppChrome.Current?.OpeningRoute);
        _tabs.IsVisible = !wide && room && _tabs.Count > 0;
        if (AppChrome.TitleOf(_route, wide) is { } title)
        {
            _title.Text = title;
        }
    }

    private Page? FindPage()
    {
        Element? element = this;
        while (element is not null and not Page)
        {
            element = element.Parent;
        }

        return element as Page;
    }

    private void Arrange()
    {
        if (Width <= 0)
        {
            return;
        }

        var wide = Width >= WideWidth;
        if (_wide != wide)
        {
            ApplyLayout(wide);
        }

        ShowBars();
        ArrangeChips(Width);
        var inline = Width >= InlineSearchWidth;
        if (_inlineSearch != inline)
        {
            ApplySearchLayout(inline);
        }

        PlaceResults();
    }

    /// <summary>Puts the one search box in the top bar (inline) or in the row under it that the search button opens.</summary>
    private void ApplySearchLayout(bool inline)
    {
        _inlineSearch = inline;
        if (_searchBox.Parent is Layout parent)
        {
            parent.Remove(_searchBox);
        }

        if (inline)
        {
            _topBar.Add(_searchBox, 3);
            _searchRowOpen = false;
            _searchRow.IsVisible = false;
        }
        else
        {
            _searchRow.Add(_searchBox);
        }

        _searchButton.IsVisible = !inline;

        // On a phone the title gets all the space between the buttons (about 135 of 360) and may take two lines, so it is not
        // cut off; on wider screens the search box takes the spare space.
        Grid.SetColumn(_title, inline ? 1 : 3);
        Grid.SetColumn(_sellSwitch, inline ? 2 : 3);
        _title.MaximumWidthRequest = inline ? 280 : double.PositiveInfinity;
        _title.FontSize = inline ? 20 : 16;
        _title.MaxLines = inline ? 1 : 2;
        _title.LineBreakMode = inline ? LineBreakMode.TailTruncation : LineBreakMode.WordWrap;
        _topBar.HeightRequest = inline ? 64 : 54;
        _topBar.ColumnSpacing = inline ? 8 : 4;
        _topBar.Padding = inline ? new Thickness(12, 0, 16, 0) : new Thickness(8, 0, 12, 0);
        _profileChevron.IsVisible = inline;
        _profileButton.Padding = inline ? new Thickness(4, 3, 6, 3) : new Thickness(4, 3);
    }

    private void SetSearchRow(bool open)
    {
        _searchRowOpen = open && _inlineSearch == false;
        _searchRow.IsVisible = _searchRowOpen;
        if (_searchRowOpen)
        {
            _searchEntry.Focus();
        }
        else
        {
            _search.Close();
        }
    }

    private void ShowResults()
    {
        var open = _search.IsOpen;
        _results.IsVisible = open;
        _resultsShade.IsVisible = open;
        if (open)
        {
            PlaceResults();
        }
        else if (_inlineSearch == false && !_search.HasQuery && !_searchEntry.IsFocused)
        {
            _searchRowOpen = false;
            _searchRow.IsVisible = false;
        }
    }

    /// <summary>The results panel hangs under the search box (wide) or spans the screen (phone).</summary>
    private void PlaceResults()
    {
        if (_inlineSearch == true && _searchBox.Width > 0 && _main.Width > 0)
        {
            var width = Math.Min(Math.Max(_searchBox.Width, 420), _main.Width - 16);
            var left = Math.Clamp(_searchBox.X, 8, Math.Max(8, _main.Width - width - 8));
            _results.WidthRequest = width;
            _results.HorizontalOptions = LayoutOptions.Start;
            _results.Margin = new Thickness(left, 4, 0, 0);
        }
        else
        {
            _results.WidthRequest = -1;
            _results.HorizontalOptions = LayoutOptions.Fill;
            _results.Margin = new Thickness(8, 4, 8, 0);
        }
    }

    private static (Border Box, Entry Entry) BuildSearchBox(HeaderSearch search)
    {
        var icon = new AppIcon { Name = Icons.Search, Size = 20 };
        var entry = new Entry
        {
            Placeholder = "Search products, customers, settings…",
            ReturnType = ReturnType.Search,
            FontSize = 15,
            BackgroundColor = Colors.Transparent,
            ClearButtonVisibility = ClearButtonVisibility.Never,
            VerticalOptions = LayoutOptions.Center,
            IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false,
        };
        entry.SetBinding(Entry.TextProperty, static (HeaderSearch s) => s.Query, BindingMode.TwoWay, source: search);
        entry.ReturnCommand = search.SubmitCommand;
        AutomationProperties.SetName(entry, "Search the app");

        var clear = new Label { Text = Symbols.Close, FontFamily = Symbols.FontFamily, FontSize = 18, TextColor = Res("Muted"), WidthRequest = 32,
                                HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center };
        clear.SetBinding(IsVisibleProperty, static (HeaderSearch s) => s.HasQuery, source: search);
        clear.GestureRecognizers.Add(new TapGestureRecognizer { Command = search.ClearCommand });

        var grid = new Grid
        {
            ColumnSpacing = 6,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
        };
        grid.Add(icon, 0);
        grid.Add(entry, 1);
        grid.Add(clear, 2);
        var box = new Border
        {
            BackgroundColor = Res("SoftBackground"),
            Stroke = Res("CardBorder"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(10, 0, 4, 0),
            HeightRequest = 42,
            MaximumWidthRequest = 520,
            VerticalOptions = LayoutOptions.Center,
            Content = grid,
        };
        return (box, entry);
    }

    private static Border BuildResults(HeaderSearch search)
    {
        var list = new VerticalStackLayout { Spacing = 0 };
        BindableLayout.SetItemsSource(list, search.Results);
        BindableLayout.SetItemTemplate(list, new DataTemplate(() => ResultRow(search)));

        var message = new Label { FontSize = 14, TextColor = Res("Muted"), Padding = new Thickness(12, 10) };
        message.SetBinding(Label.TextProperty, static (HeaderSearch s) => s.Message, source: search);
        message.SetBinding(IsVisibleProperty, static (HeaderSearch s) => s.HasMessage, source: search);

        return new Border
        {
            BackgroundColor = Colors.White,
            Stroke = Res("CardBorder"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(4),
            VerticalOptions = LayoutOptions.Start,
            IsVisible = false,
            ZIndex = 10,
            Shadow = new Shadow { Brush = new SolidColorBrush(Microsoft.Maui.Graphics.Color.FromArgb("#330B1F3A")), Offset = new Point(0, 6), Radius = 18,
                                  Opacity = 0.5f },
            Content = new ScrollView
            {
                MaximumHeightRequest = 460,
                Content = new VerticalStackLayout { Children = { list, message } },
            },
        };
    }

    private static View ResultRow(HeaderSearch search)
    {
        var icon = new AppIcon { Size = 24 };
        icon.SetBinding(AppIcon.NameProperty, static (HeaderSearchRow r) => r.Icon);
        var title = new Label { FontFamily = "InterSemiBold", FontSize = 15, TextColor = Res("Heading"), LineBreakMode = LineBreakMode.TailTruncation };
        title.SetBinding(Label.TextProperty, static (HeaderSearchRow r) => r.Title);
        var detail = new Label { FontSize = 12, TextColor = Res("Muted"), LineBreakMode = LineBreakMode.TailTruncation };
        detail.SetBinding(Label.TextProperty, static (HeaderSearchRow r) => r.Detail);

        var grid = new Grid { ColumnSpacing = 10, ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
        grid.Add(icon, 0);
        grid.Add(new VerticalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center, Children = { title, detail } }, 1);
        var row = new Border
        {
            StrokeThickness = 0,
            BackgroundColor = Colors.Transparent,
            StrokeShape = new RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(8, 6),
            MinimumHeightRequest = 48,
            Content = grid,
        };
        var tap = new TapGestureRecognizer { Command = search.OpenCommand };
        tap.SetBinding(TapGestureRecognizer.CommandParameterProperty, static (HeaderSearchRow r) => r);
        row.GestureRecognizers.Add(tap);
        var hover = new PointerGestureRecognizer();
        hover.PointerEntered += (_, _) => row.BackgroundColor = Res("SoftBackground");
        hover.PointerExited += (_, _) => row.BackgroundColor = Colors.Transparent;
        row.GestureRecognizers.Add(hover);
        return row;
    }

    private void ApplyLayout(bool wide)
    {
        _wide = wide;
        s_lastWide = wide;
        var width = Width > 0 ? Width : Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Width ?? 0;
        ArrangeChips(width);
        _main.Margin = new Thickness(wide ? SidebarWidth : 0, 0, 0, 0);
        _sidebar.IsVisible = wide;
        ShowBars();
    }

    /// <summary>
    /// Store chip on very wide screens; date and time from tablet width (time only below <see cref="WideWidth"/>);
    /// on phones the time is in the profile menu. The name beside the profile button shows when there is room.
    /// </summary>
    private void ArrangeChips(double width)
    {
        _chips.IsVisible = width >= InlineSearchWidth;
        _storeChip.IsVisible = width >= ChipsWidth && !string.IsNullOrEmpty(AppChrome.Current?.StoreName);
        _clockChip.IsVisible = width >= InlineSearchWidth;
        var fullClock = width >= WideWidth;
        if (_fullClock != fullClock)
        {
            _fullClock = fullClock;
            _clockLabel.SetBinding(Label.TextProperty, fullClock
                ? BindingBase.Create(static (AppChrome c) => c.Clock)
                : BindingBase.Create(static (AppChrome c) => c.ClockTime));
        }

        _profileName.IsVisible = width >= ChipsWidth;
    }

    private void SetProfileMenu(bool open)
    {
        _profileMenu.IsVisible = open;
        _profileShade.IsVisible = open;
        if (open)
        {
            _search.Close();
            _ = Motion.EnterAsync(_profileMenu, Motion.ToastMs);
        }
    }

    private (Border Chip, Label Text) ClockChip()
    {
        var icon = new Label { Text = Symbols.Schedule, FontFamily = Symbols.FontFamily, FontSize = 18, TextColor = Res("Muted"), VerticalTextAlignment = TextAlignment.Center };
        var label = new Label { FontFamily = "InterSemiBold", FontSize = 14, TextColor = Microsoft.Maui.Graphics.Color.FromArgb("#344054"),
                               VerticalTextAlignment = TextAlignment.Center };
        AutomationProperties.SetName(label, "Date and time");
        var chip = new Border
        {
            BackgroundColor = Res("SoftBackground"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(10, 6),
            Content = new HorizontalStackLayout { Spacing = 6, Children = { icon, label } },
        };
        return (chip, label);
    }

    /// <summary>Round button with the user's initials (and name on wide screens) that opens the profile menu.</summary>
    private (Border Button, Label Name, Label Chevron) BuildProfileButton(AppChrome chrome)
    {
        var avatar = Avatar(36, 14);
        var name = new Label { FontFamily = "InterSemiBold", FontSize = 14, TextColor = Res("Heading"), VerticalTextAlignment = TextAlignment.Center,
                              LineBreakMode = LineBreakMode.TailTruncation, MaximumWidthRequest = 160 };
        name.SetBinding(Label.TextProperty, static (AppChrome c) => c.UserName);
        var chevron = new Label { Text = Symbols.ExpandMore, FontFamily = Symbols.FontFamily, FontSize = 20, TextColor = Res("Muted"),
                                 VerticalTextAlignment = TextAlignment.Center };
        var button = new Border
        {
            StrokeThickness = 1,
            Stroke = Res("CardBorder"),
            BackgroundColor = Colors.White,
            StrokeShape = new RoundRectangle { CornerRadius = 22 },
            Padding = new Thickness(4, 3, 6, 3),
            MinimumHeightRequest = 44,
            VerticalOptions = LayoutOptions.Center,
            Content = new HorizontalStackLayout { Spacing = 8, Children = { avatar, name, chevron } },
        };
        button.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => SetProfileMenu(!_profileMenu.IsVisible)) });
        var hover = new PointerGestureRecognizer();
        hover.PointerEntered += (_, _) => button.BackgroundColor = Res("SoftBackground");
        hover.PointerExited += (_, _) => button.BackgroundColor = Colors.White;
        button.GestureRecognizers.Add(hover);
        SemanticProperties.SetDescription(button, "Profile menu");
        SemanticProperties.SetHint(button, "Shows your name, role, change PIN, lock and sign out");
        return (button, name, chevron);
    }

    private static Border Avatar(double size, double fontSize)
    {
        var initials = new Label { FontFamily = "InterBold", FontSize = fontSize, TextColor = Colors.White,
                                  HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
        initials.SetBinding(Label.TextProperty, static (AppChrome c) => c.Initials);
        return new Border
        {
            WidthRequest = size,
            HeightRequest = size,
            StrokeThickness = 0,
            BackgroundColor = Res("Primary"),
            StrokeShape = new RoundRectangle { CornerRadius = size / 2 },
            Content = initials,
            InputTransparent = true,
        };
    }

    /// <summary>The profile menu: who is signed in (name, role, store, time) and Change PIN, Lock and Sign out.</summary>
    private Border BuildProfileMenu(AppChrome chrome)
    {
        var name = new Label { FontFamily = "InterBold", FontSize = 16, TextColor = Res("Heading"), LineBreakMode = LineBreakMode.TailTruncation };
        name.SetBinding(Label.TextProperty, static (AppChrome c) => c.UserName);
        var role = new Label { FontSize = 13, TextColor = Res("Teal"), FontFamily = "InterMedium" };
        role.SetBinding(Label.TextProperty, static (AppChrome c) => c.RoleText);
        role.SetBinding(IsVisibleProperty, static (AppChrome c) => c.RoleText, converter: NotEmpty);
        var store = new Label { FontSize = 13, TextColor = Res("Muted") };
        store.SetBinding(Label.TextProperty, static (AppChrome c) => c.StoreName);
        var clock = new Label { FontSize = 13, TextColor = Res("Muted") };
        clock.SetBinding(Label.TextProperty, static (AppChrome c) => c.Clock);

        var head = new Grid { ColumnSpacing = 12, Padding = new Thickness(8, 8, 8, 10),
                              ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
        head.Add(Avatar(44, 17), 0);
        head.Add(new VerticalStackLayout { Spacing = 1, VerticalOptions = LayoutOptions.Center, Children = { name, role, store, clock } }, 1);

        var list = new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                head,
                new BoxView { HeightRequest = 1, Color = Res("CardBorder"), Margin = new Thickness(0, 2) },
                MenuRow(Icons.Approve, "PIN, password and fingerprint", Res("Heading"), chrome.ChangeCredentialsCommand),
                MenuRow(Icons.Lock, "Lock screen", Res("Heading"), chrome.LockCommand),
                new BoxView { HeightRequest = 1, Color = Res("CardBorder"), Margin = new Thickness(0, 2) },
                MenuRow(Symbols.Logout, "Sign out", Res("Danger"), chrome.SignOutCommand),
            },
        };

        return new Border
        {
            BackgroundColor = Colors.White,
            Stroke = Res("CardBorder"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(6),
            WidthRequest = 300,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(8, 4, 12, 0),
            IsVisible = false,
            ZIndex = 20,
            Shadow = new Shadow { Brush = new SolidColorBrush(Microsoft.Maui.Graphics.Color.FromArgb("#330B1F3A")), Offset = new Point(0, 6), Radius = 18,
                                  Opacity = 0.5f },
            Content = list,
        };
    }

    private View MenuRow(string name, string text, Color color, System.Windows.Input.ICommand command)
    {
        var icon = new AppIcon { Name = name, Size = 24 };
        var label = new Label { Text = text, FontFamily = "InterMedium", FontSize = 15, TextColor = color, VerticalTextAlignment = TextAlignment.Center };
        var grid = new Grid { ColumnSpacing = 10, ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
        grid.Add(icon, 0);
        grid.Add(label, 1);
        var row = new Border
        {
            StrokeThickness = 0,
            BackgroundColor = Colors.Transparent,
            StrokeShape = new RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(10, 0),
            HeightRequest = 48,
            Content = grid,
        };
        row.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(() =>
            {
                SetProfileMenu(false);
                if (command.CanExecute(null))
                {
                    command.Execute(null);
                }
            }),
        });
        var hover = new PointerGestureRecognizer();
        hover.PointerEntered += (_, _) => row.BackgroundColor = Res("SoftBackground");
        hover.PointerExited += (_, _) => row.BackgroundColor = Colors.Transparent;
        row.GestureRecognizers.Add(hover);
        SemanticProperties.SetDescription(row, text);
        return row;
    }

    private View BuildSidebar(AppChrome chrome)
    {
        var mark = new Image { Source = AppChrome.LogoImage, WidthRequest = 40, HeightRequest = 40 };
        var placeText = new Label { FontSize = 12, TextColor = Res("SidebarText"), LineBreakMode = LineBreakMode.TailTruncation };
        placeText.SetBinding(Label.TextProperty, static (AppChrome c) => c.PlaceText);
        var brand = new VerticalStackLayout
        {
            Spacing = 0,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label { Text = chrome.Name, FontFamily = "InterBold", FontSize = 16, TextColor = Colors.White },
                placeText,
            },
        };
        var header = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
                                ColumnSpacing = 10, Padding = new Thickness(8, 0, 4, 10) };
        header.Add(mark, 0);
        header.Add(brand, 1);

        var menu = new VerticalStackLayout { Spacing = 2 };
        BindableLayout.SetItemsSource(menu, chrome.Items);
        BindableLayout.SetItemTemplate(menu, new DataTemplate(() => NavRow(chrome)));

        var footer = new VerticalStackLayout
        {
            Padding = new Thickness(8, 8, 8, 0),
            Children =
            {
                new Label { Text = chrome.Slogan, FontSize = 11, TextColor = Res("SidebarMuted") },
                new Label { Text = $"{chrome.By} · {chrome.Version}", FontSize = 11, TextColor = Res("SidebarMuted") },
            },
        };

        var layout = new Grid
        {
            WidthRequest = SidebarWidth,
            HorizontalOptions = LayoutOptions.Start,
            BackgroundColor = Res("Sidebar"),
            Padding = new Thickness(12, 14, 12, 10),
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) },
        };
        layout.Add(header, 0, 0);
        layout.Add(new ScrollView { Content = menu }, 0, 1);
        layout.Add(footer, 0, 2);
        return layout;
    }

    /// <summary>A row of the sidebar. Tools are lower, without an icon, and stand in from the service they belong to.</summary>
    private static View NavRow(AppChrome chrome)
    {
        var row = new Border
        {
            StrokeThickness = 0,
            BackgroundColor = Colors.Transparent,
            StrokeShape = new RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(10, 0, 8, 0),
            HeightRequest = 40,
        };
        row.Triggers.Add(When(typeof(Border), IsTool(), HeightRequestProperty, 34d));
        row.Triggers.Add(When(typeof(Border), IsActive(), BackgroundColorProperty, Res("Primary")));

        var icon = new AppIcon { Look = IconLook.Dark, Size = 24 };
        icon.SetBinding(AppIcon.NameProperty, static (NavItem i) => i.Icon);
        icon.Triggers.Add(When(typeof(AppIcon), IsTool(), OpacityProperty, 0d));
        var text = new Label { FontFamily = "InterMedium", FontSize = 14, TextColor = Res("SidebarText"), VerticalTextAlignment = TextAlignment.Center,
                               LineBreakMode = LineBreakMode.TailTruncation };
        text.SetBinding(Label.TextProperty, static (NavItem i) => i.MenuText);
        text.Triggers.Add(When(typeof(Label), IsTool(), Label.FontSizeProperty, 13.5d));
        text.Triggers.Add(When(typeof(Label), IsOpen(), Label.TextColorProperty, Colors.White));
        text.Triggers.Add(When(typeof(Label), IsActive(), Label.TextColorProperty, Colors.White));
        var arrow = new Label { FontFamily = Symbols.FontFamily, FontSize = 18, Text = Symbols.ChevronRight, TextColor = Res("SidebarMuted"),
                                VerticalTextAlignment = TextAlignment.Center };
        arrow.SetBinding(IsVisibleProperty, static (NavItem i) => i.IsService);
        arrow.Triggers.Add(When(typeof(Label), IsOpen(), Label.TextProperty, Symbols.ExpandMore));
        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 8,
        };
        grid.Add(icon, 0);
        grid.Add(text, 1);
        grid.Add(arrow, 2);
        row.Content = grid;

        var tap = new TapGestureRecognizer { Command = chrome.GoCommand };
        tap.SetBinding(TapGestureRecognizer.CommandParameterProperty, static (NavItem i) => i);
        row.GestureRecognizers.Add(tap);

        // The first row of a group carries its name ("Manage", "Whole business").
        var heading = new Label { FontFamily = "InterSemiBold", FontSize = 11, CharacterSpacing = 0.6, TextTransform = TextTransform.Uppercase,
                                  TextColor = Res("SidebarMuted"), Margin = new Thickness(12, 12, 8, 4) };
        heading.SetBinding(Label.TextProperty, static (NavItem i) => i.Heading);
        heading.SetBinding(IsVisibleProperty, static (NavItem i) => i.HasHeading);
        var item = new VerticalStackLayout { Spacing = 0, Children = { heading, row } };
        item.SetBinding(IsVisibleProperty, static (NavItem i) => i.IsVisible);
        return item;
    }

    private static BindingBase IsTool() => BindingBase.Create(static (NavItem i) => i.IsTool);

    private static BindingBase IsOpen() => BindingBase.Create(static (NavItem i) => i.IsOpen);

    private static BindingBase IsActive() => BindingBase.Create(static (NavItem i) => i.IsActive);

    /// <summary>Sets a property while the binding is true.</summary>
    private static DataTrigger When(Type target, BindingBase isTrue, BindableProperty property, object value)
    {
        var trigger = new DataTrigger(target) { Binding = isTrue, Value = true };
        trigger.Setters.Add(new Setter { Property = property, Value = value });
        return trigger;
    }

    /// <summary>The bar at the bottom of phones and the Z108: Home, Sell, Manage, Whole business.</summary>
    private static Grid BuildPlaces(AppChrome chrome)
    {
        var bar = new Grid { HeightRequest = 56, BackgroundColor = Colors.White, IsVisible = false };
        var column = 0;
        foreach (var place in chrome.Places)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var icon = new AppIcon { Name = place.Icon, Size = 24 };
            var text = new Label { Text = place.TabText, FontFamily = "InterMedium", FontSize = 11, TextColor = Res("Muted"),
                                   HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.TailTruncation };
            text.Triggers.Add(When(typeof(Label), IsActive(), Label.TextColorProperty, Res("Primary")));
            text.Triggers.Add(When(typeof(Label), IsActive(), Label.FontFamilyProperty, "InterBold"));
            var mark = new BoxView { HeightRequest = 3, Color = Colors.Transparent, VerticalOptions = LayoutOptions.Start };
            mark.Triggers.Add(When(typeof(BoxView), IsActive(), BoxView.ColorProperty, Res("Primary")));
            var button = new Grid
            {
                BindingContext = place,
                BackgroundColor = Colors.Transparent,
                Children = { mark, new VerticalStackLayout { Spacing = 1, VerticalOptions = LayoutOptions.Center, Children = { icon, text } } },
            };
            button.SetBinding(IsVisibleProperty, static (NavItem i) => i.IsVisible);
            button.GestureRecognizers.Add(new TapGestureRecognizer { Command = chrome.GoCommand, CommandParameter = place });
            SemanticProperties.SetDescription(button, place.Title);
            bar.Add(button, column++);
        }

        var line = new BoxView { HeightRequest = 1, Color = Res("CardBorder"), VerticalOptions = LayoutOptions.Start, InputTransparent = true };
        Grid.SetColumnSpan(line, column);
        bar.Insert(0, line);
        return bar;
    }

    /// <summary>One tool of the service, above its screens on phones and the Z108.</summary>
    private static View TabButton(AppChrome chrome)
    {
        var text = new Label { FontFamily = "InterSemiBold", FontSize = 14, TextColor = Res("Muted"), LineBreakMode = LineBreakMode.TailTruncation,
                               VerticalTextAlignment = TextAlignment.Center, HorizontalTextAlignment = TextAlignment.Center };
        text.SetBinding(Label.TextProperty, static (NavItem i) => i.TabText);
        text.Triggers.Add(When(typeof(Label), IsActive(), Label.TextColorProperty, Res("Primary")));
        var mark = new BoxView { HeightRequest = 3, Color = Colors.Transparent, VerticalOptions = LayoutOptions.End, Margin = new Thickness(8, 0) };
        mark.Triggers.Add(When(typeof(BoxView), IsActive(), BoxView.ColorProperty, Res("Primary")));
        var tab = new Grid { HeightRequest = 34, BackgroundColor = Colors.Transparent, Children = { text, mark } };
        tab.SetBinding(IsVisibleProperty, static (NavItem i) => i.IsAllowed);
        var tap = new TapGestureRecognizer { Command = chrome.GoCommand };
        tap.SetBinding(TapGestureRecognizer.CommandParameterProperty, static (NavItem i) => i);
        tab.GestureRecognizers.Add(tap);
        return tab;
    }

    /// <summary>"Store ▾" in the top bar of Sell, when this counter sells more than one kind of thing.</summary>
    private static Border BuildSellSwitch(AppChrome chrome)
    {
        var text = new Label { FontFamily = "InterBold", FontSize = 16, TextColor = Res("Primary"), VerticalTextAlignment = TextAlignment.Center,
                               LineBreakMode = LineBreakMode.TailTruncation };
        text.SetBinding(Label.TextProperty, static (AppChrome c) => c.SellTitle, stringFormat: "Sell: {0}");
        var arrow = new Label { Text = Symbols.ExpandMore, FontFamily = Symbols.FontFamily, FontSize = 20, TextColor = Res("Primary"),
                                VerticalTextAlignment = TextAlignment.Center };
        var grid = new Grid { ColumnSpacing = 4, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        grid.Add(text, 0);
        grid.Add(arrow, 1);
        var button = new Border
        {
            BackgroundColor = Res("PrimarySoft"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(10, 0, 6, 0),
            HeightRequest = 40,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Center,
            IsVisible = false,
            Content = grid,
        };
        button.GestureRecognizers.Add(new TapGestureRecognizer { Command = chrome.SwitchSellCommand });
        SemanticProperties.SetDescription(button, "Change what you sell");
        return button;
    }

    private static Label IconButton(string glyph, Action action)
    {
        var label = new Label
        {
            Text = glyph,
            FontFamily = Symbols.FontFamily,
            FontSize = 26,
            TextColor = Res("Heading"),
            WidthRequest = 44,
            HeightRequest = 44,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        label.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(action) });
        return label;
    }

    /// <summary>A top bar button with an icon of the owner's set.</summary>
    private static Grid PictureButton(string name, string says, Action action)
    {
        var button = new Grid { WidthRequest = 44, HeightRequest = 44, VerticalOptions = LayoutOptions.Center, BackgroundColor = Colors.Transparent };
        button.Add(new AppIcon { Name = name, Size = 26 });
        button.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(action) });
        SemanticProperties.SetDescription(button, says);
        return button;
    }

    /// <summary>QR orders on Sell: a bag with the number of new ones.</summary>
    private static Grid BagButton(AppChrome chrome)
    {
        var button = new Grid { WidthRequest = 44, HeightRequest = 44, VerticalOptions = LayoutOptions.Center, BackgroundColor = Colors.Transparent };
        button.SetBinding(IsVisibleProperty, static (AppChrome c) => c.StoreOrdersOn);
        button.Add(new AppIcon { Name = Symbols.ShoppingBag, Size = 26 });
        var number = new Label { FontFamily = "InterBold", FontSize = 11, TextColor = Colors.White, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center };
        number.SetBinding(Label.TextProperty, static (AppChrome c) => c.NewStoreOrders);
        var badge = new Border
        {
            BackgroundColor = Res("Danger"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 9 },
            MinimumWidthRequest = 18,
            HeightRequest = 18,
            Padding = new Thickness(4, 0),
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(0, 3, 1, 0),
            Content = number,
        };
        badge.SetBinding(IsVisibleProperty, static (AppChrome c) => c.NewStoreOrders, converter: NotEmpty);
        button.Add(badge);
        button.GestureRecognizers.Add(new TapGestureRecognizer { Command = chrome.OpenStoreOrdersCommand });
        SemanticProperties.SetDescription(button, "QR orders");
        button.SetBinding(SemanticProperties.HintProperty, static (AppChrome c) => c.NewStoreOrders, stringFormat: "{0} new", targetNullValue: "No new ones");
        return new Grid { IsVisible = false, Children = { button } };
    }

    private static Border Chip(string name, BindingBase text, BindingBase visible)
    {
        var icon = new AppIcon { Name = name, Size = 20 };
        var label = new Label { FontFamily = "InterSemiBold", FontSize = 14, TextColor = Microsoft.Maui.Graphics.Color.FromArgb("#344054"),
                               VerticalTextAlignment = TextAlignment.Center };
        label.SetBinding(Label.TextProperty, text);
        var chip = new Border
        {
            BackgroundColor = Res("SoftBackground"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(10, 6),
            Content = new HorizontalStackLayout { Spacing = 6, Children = { icon, label } },
        };
        chip.SetBinding(IsVisibleProperty, visible);
        return chip;
    }

    private static Color Res(string key) =>
        (Color)Microsoft.Maui.Controls.Application.Current!.Resources[key];

    private sealed class NotEmptyConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            value is string { Length: > 0 };

        public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
