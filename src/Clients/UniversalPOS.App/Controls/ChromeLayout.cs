using Microsoft.Maui.Controls.Shapes;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.Controls;

/// <summary>
/// The app frame used as the ControlTemplate of every signed-in screen (resource "AppChrome"): a navy sidebar menu,
/// a white top bar (back, title, store, date and time, user, Lock) and the page content. On narrow screens (the
/// Z108 in portrait) the sidebar hides behind a menu button. Layout only; the state lives in <see cref="AppChrome"/>.
/// </summary>
public sealed class ChromeLayout : Grid
{
    /// <summary>Below this width the sidebar becomes a slide-over menu.</summary>
    public const double WideWidth = 1000;

    private const double SidebarWidth = 228;

    private static readonly NotEmptyConverter NotEmpty = new();

    private readonly Grid _main;
    private readonly View _sidebar;
    private readonly BoxView _shade;
    private readonly Label _menuButton;
    private readonly Label _backButton;
    private readonly Label _title;
    private readonly HorizontalStackLayout _chips;
    private bool? _wide;

    /// <summary>Layout of the last screen, so a new screen opens already arranged instead of jumping into place.</summary>
    private static bool? s_lastWide;
    private bool _menuOpen;

    public ChromeLayout()
    {
        var chrome = AppChrome.Current ?? throw new InvalidOperationException("AppChrome must be created before any screen.");
        BindingContext = chrome;
        BackgroundColor = Res("PageBackground");

        _sidebar = BuildSidebar(chrome);
        _shade = new BoxView { Color = Microsoft.Maui.Graphics.Color.FromArgb("#730B1F3A"), IsVisible = false };
        _shade.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => SetMenu(false)) });

        _menuButton = IconButton(Icons.Menu, () => SetMenu(!_menuOpen));
        _backButton = IconButton(Icons.ArrowBack, async () => await Shell.Current.GoToAsync(".."));
        _title = new Label
        {
            FontFamily = "InterBold",
            FontSize = 20,
            TextColor = Res("Heading"),
            VerticalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
        };
        _chips = new HorizontalStackLayout { Spacing = 8, VerticalOptions = LayoutOptions.Center };
        _chips.Add(Chip(Icons.Storefront, BindingBase.Create(static (AppChrome c) => c.StoreName),
            BindingBase.Create(static (AppChrome c) => c.StoreName, converter: NotEmpty)));
        _chips.Add(Chip(Icons.Schedule, BindingBase.Create(static (AppChrome c) => c.Clock),
            BindingBase.Create(static (AppChrome c) => c.Clock, converter: NotEmpty)));
        _chips.Add(Chip(Icons.Person, BindingBase.Create(static (AppChrome c) => c.UserName),
            BindingBase.Create(static (AppChrome c) => c.UserName, converter: NotEmpty)));

        var lockButton = new Button
        {
            Text = "Lock",
            Style = (Style)Microsoft.Maui.Controls.Application.Current!.Resources["SecondaryButton"],
            MinimumHeightRequest = 42,
            Padding = new Thickness(16, 4),
            FontSize = 15,
            VerticalOptions = LayoutOptions.Center,
        };
        lockButton.Command = chrome.LockCommand;

        var topBar = new Grid
        {
            HeightRequest = 64,
            Padding = new Thickness(12, 0, 16, 0),
            ColumnSpacing = 8,
            BackgroundColor = Colors.White,
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
            },
        };
        topBar.Add(_menuButton, 0);
        topBar.Add(_backButton, 1);
        topBar.Add(_title, 2);
        topBar.Add(_chips, 3);
        topBar.Add(lockButton, 4);

        _main = new Grid
        {
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) },
        };
        _main.Add(topBar, 0, 0);
        _main.Add(new BoxView { HeightRequest = 1, Color = Res("CardBorder") }, 0, 1);
        _main.Add(new ContentPresenter(), 0, 2);

        Add(_main);
        Add(_shade);
        Add(_sidebar);

        if (s_lastWide is { } lastWide)
        {
            ApplyLayout(lastWide);
        }

        SizeChanged += (_, _) => Arrange();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object? sender, EventArgs e)
    {
        var page = FindPage();
        if (page is not null)
        {
            _title.SetBinding(Label.TextProperty, static (Page p) => p.Title, source: page);
        }

        var stack = Shell.Current?.Navigation?.NavigationStack;
        _backButton.IsVisible = stack is { Count: > 1 };
        var location = Shell.Current?.CurrentState?.Location?.OriginalString ?? string.Empty;
        AppChrome.Current?.SetActive(location.TrimEnd('/').Split('/').LastOrDefault());
        AppChrome.Current?.StartClock(Dispatcher);
        if (AppChrome.Current is { } chrome)
        {
            await chrome.RefreshAsync();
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

        _chips.IsVisible = Width >= 1200 || !wide && Width >= 760;
    }

    private void ApplyLayout(bool wide)
    {
        _wide = wide;
        s_lastWide = wide;
        _menuButton.IsVisible = !wide;
        var width = Width > 0 ? Width : Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Width ?? 0;
        _chips.IsVisible = width >= 1200 || !wide && width >= 760;
        _main.Margin = new Thickness(wide ? SidebarWidth : 0, 0, 0, 0);
        SetMenu(false);
    }

    private void SetMenu(bool open)
    {
        _menuOpen = open && _wide == false;
        _sidebar.IsVisible = _wide == true || _menuOpen;
        _shade.IsVisible = _menuOpen;
    }

    private View BuildSidebar(AppChrome chrome)
    {
        var mark = new Border
        {
            WidthRequest = 40,
            HeightRequest = 40,
            BackgroundColor = Res("Primary"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Content = new Label { Text = Icons.Storefront, FontFamily = Icons.FontFamily, FontSize = 24, TextColor = Colors.White,
                                  HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center },
        };
        var brand = new VerticalStackLayout
        {
            Spacing = 0,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label { Text = chrome.Name, FontFamily = "InterBold", FontSize = 16, TextColor = Colors.White },
                new Label { Text = chrome.By, FontSize = 11, TextColor = Res("SidebarMuted") },
            },
        };
        var header = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
                                ColumnSpacing = 10, Padding = new Thickness(8, 4, 4, 18) };
        header.Add(mark, 0);
        header.Add(brand, 1);

        var menu = new VerticalStackLayout { Spacing = 2 };
        BindableLayout.SetItemsSource(menu, chrome.Items);
        BindableLayout.SetItemTemplate(menu, new DataTemplate(() => NavRow(chrome)));

        var footer = new VerticalStackLayout
        {
            Padding = new Thickness(8, 12, 8, 0),
            Children =
            {
                new Label { Text = chrome.Slogan, FontSize = 11, TextColor = Res("SidebarMuted") },
                new Label { Text = chrome.Version, FontSize = 11, TextColor = Res("SidebarMuted") },
            },
        };

        var layout = new Grid
        {
            WidthRequest = SidebarWidth,
            HorizontalOptions = LayoutOptions.Start,
            BackgroundColor = Res("Sidebar"),
            Padding = new Thickness(12, 16, 12, 14),
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) },
        };
        layout.Add(header, 0, 0);
        layout.Add(new ScrollView { Content = menu }, 0, 1);
        layout.Add(footer, 0, 2);
        return layout;
    }

    private View NavRow(AppChrome chrome)
    {
        var row = new Border
        {
            StrokeThickness = 0,
            BackgroundColor = Colors.Transparent,
            StrokeShape = new RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(12, 0),
            HeightRequest = 46,
        };
        var icon = new Label { FontFamily = Icons.FontFamily, FontSize = 22, TextColor = Res("SidebarText"), VerticalTextAlignment = TextAlignment.Center };
        icon.SetBinding(Label.TextProperty, static (NavItem i) => i.Icon);
        var text = new Label { FontFamily = "InterMedium", FontSize = 15, TextColor = Res("SidebarText"), VerticalTextAlignment = TextAlignment.Center };
        text.SetBinding(Label.TextProperty, static (NavItem i) => i.Title);
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 12 };
        grid.Add(icon, 0);
        grid.Add(text, 1);
        row.Content = grid;
        row.SetBinding(IsVisibleProperty, static (NavItem i) => i.IsVisible);

        var active = new DataTrigger(typeof(Border)) { Binding = BindingBase.Create(static (NavItem i) => i.IsActive), Value = true };
        active.Setters.Add(new Setter { Property = BackgroundColorProperty, Value = Res("Primary") });
        row.Triggers.Add(active);
        var activeIcon = new DataTrigger(typeof(Label)) { Binding = BindingBase.Create(static (NavItem i) => i.IsActive), Value = true };
        activeIcon.Setters.Add(new Setter { Property = Label.TextColorProperty, Value = Colors.White });
        icon.Triggers.Add(activeIcon);
        var activeText = new DataTrigger(typeof(Label)) { Binding = BindingBase.Create(static (NavItem i) => i.IsActive), Value = true };
        activeText.Setters.Add(new Setter { Property = Label.TextColorProperty, Value = Colors.White });
        text.Triggers.Add(activeText);

        var tap = new TapGestureRecognizer { Command = chrome.GoCommand };
        tap.SetBinding(TapGestureRecognizer.CommandParameterProperty, static (NavItem i) => i);
        tap.Tapped += (_, _) => SetMenu(false);
        row.GestureRecognizers.Add(tap);
        return row;
    }

    private static Label IconButton(string glyph, Action action)
    {
        var label = new Label
        {
            Text = glyph,
            FontFamily = Icons.FontFamily,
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

    private static Border Chip(string glyph, BindingBase text, BindingBase visible)
    {
        var icon = new Label { Text = glyph, FontFamily = Icons.FontFamily, FontSize = 18, TextColor = Res("Muted"), VerticalTextAlignment = TextAlignment.Center };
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
