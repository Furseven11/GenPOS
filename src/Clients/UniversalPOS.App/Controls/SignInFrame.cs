using Microsoft.Maui.Controls.Shapes;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.Controls;

/// <summary>
/// The look of the sign-in and lock screens on every device (owner's concept, Dec 25, 2026): light top with a curved edge,
/// blue card and round logo. Upright screens (phones, the Z108, tablets) have the logo over the top of the card; wide
/// ones (a PC) have it beside the form, so everything fits a low window. The page gives only the <see cref="Form"/>.
/// </summary>
[ContentProperty(nameof(Form))]
public sealed class SignInFrame : Grid
{
    // From this width on, and wider than high, the logo goes beside the form.
    private const double WideFrom = 840;
    private const double SideWidth = 330;

    private readonly CurvedBand _backdrop;
    private readonly ContentView _body = new();
    private readonly Label _name;
    private readonly Label _tagline;
    private readonly Label _version;
    private readonly Border _card;
    private readonly Grid _cardGrid;
    private readonly CurvedBand _cap;
    private readonly Grid _side;
    private readonly LogoBadge _badge;
    private readonly ContentView _form = new();
    private readonly Color _upright;
    private readonly Color _wide;
    private (double Width, double Height) _arranged;

    public SignInFrame()
    {
        var resources = Microsoft.Maui.Controls.Application.Current!.Resources;
        Color Colour(string key) => (Color)resources[key];
        Label Text(string text, string font, double size, Color colour) => new()
        {
            Text = text, FontFamily = font, FontSize = size, TextColor = colour, HorizontalTextAlignment = TextAlignment.Center,
        };

        (_upright, _wide) = (Colour("PrimaryHover"), Colour("Sidebar"));
        var version = AppChrome.Current?.Version ?? $"v{AppInfo.Current.VersionString}";

        // The colours run behind the status and navigation bars; everything to read or tap stays clear of them.
        SafeAreaEdges = SafeAreaEdges.None;
        _backdrop = new CurvedBand { Color = Colour("PageBackground"), VerticalOptions = LayoutOptions.Start };
        Add(_backdrop);

        _name = Text(AppChrome.ProductName, "InterExtraBold", 24, Colour("Heading"));
        _tagline = Text(AppChrome.Tagline, "InterMedium", 14, Colour("Teal"));
        _version = Text(version, "Inter", 12, Colors.White);
        _cap = new CurvedBand { Color = Colour("PrimaryHover"), EdgeSize = 62, HeightRequest = 96, VerticalOptions = LayoutOptions.Start };
        _badge = new LogoBadge { HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Start };

        _side = new Grid
        {
            Children =
            {
                new CurvedBand { Color = Colour("PrimaryHover"), Sideways = true, EdgeSize = SideWidth - 44 },
                new VerticalStackLayout
                {
                    Padding = new Thickness(20, 20, 50, 20),
                    Spacing = 6,
                    VerticalOptions = LayoutOptions.Center,
                    Children =
                    {
                        new LogoBadge { HorizontalOptions = LayoutOptions.Center },
                        new BoxView { HeightRequest = 14, Color = Colors.Transparent },
                        Text(AppChrome.ProductName, "InterExtraBold", 25, Colors.White),
                        Text(AppChrome.Tagline, "InterMedium", 14, Colors.White),
                        Text(version, "Inter", 12, Colors.White),
                    },
                },
            },
        };

        _cardGrid = new Grid { ColumnDefinitions = { new ColumnDefinition(0), new ColumnDefinition(GridLength.Star) } };
        _cardGrid.Add(_side, 0);
        _cardGrid.Add(_cap, 1);
        _cardGrid.Add(_form, 1);
        _card = new Border
        {
            BackgroundColor = Colour("Primary"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 32 },
            Shadow = new Shadow { Brush = new SolidColorBrush(Colour("Heading")), Offset = new Point(0, 6), Radius = 18, Opacity = 0.35f },
            Content = _cardGrid,
        };

        _body.Content = new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                new VerticalStackLayout { Spacing = 0, Children = { _name, _tagline } },
                new Grid { Children = { _card, _badge } },
                _version,
            },
        };
        Add(new Grid
        {
            SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container),
            Children = { new ScrollView { Content = _body }, new ToastHost() },
        });
        SizeChanged += (_, _) => Arrange();
    }

    /// <summary>What the page puts on the blue card.</summary>
    public View? Form
    {
        get => _form.Content;
        set => _form.Content = value;
    }

    /// <summary>The lock screen: a little tighter on phones, so Unlock and Switch user show without scrolling.</summary>
    public bool Compact { get; set; }

    /// <summary>What fades in when the screen opens; the colours behind it stay.</summary>
    public View Body => _body;

    private void Arrange()
    {
        if (Width <= 0 || Height <= 0 || _arranged == (Width, Height))
        {
            return;
        }

        _arranged = (Width, Height);
        var wide = Width >= WideFrom && Width > Height;
        var phone = Width < 500;
        var tight = Compact && phone;

        // A low upright screen leaves the logo out, so the button under the digits stays in view.
        var low = !wide && Height < (phone ? 660 : 760);

        // Wide: the navy of the app's side menu, so the darker half of the card stands out from it.
        BackgroundColor = wide ? _wide : _upright;
        _name.IsVisible = _version.IsVisible = !wide;
        _badge.IsVisible = _cap.IsVisible = !wide && !low;
        _tagline.IsVisible = !wide && !tight && !low;
        _side.IsVisible = wide;
        _cardGrid.ColumnDefinitions[0].Width = wide ? SideWidth : 0;

        // Upright: the card keeps its place while the form changes, a little above the middle on tall screens.
        var top = phone ? 0 : Math.Max(0, (Height - 860) * 0.4);
        _body.VerticalOptions = wide ? LayoutOptions.Center : LayoutOptions.Start;
        _body.MaximumWidthRequest = wide ? 860 : 480;
        _body.Padding = wide ? new Thickness(24, 16) : new Thickness(24, (tight || low ? 4 : 16) + top, 24, 20);
        _card.Margin = new Thickness(0, wide || low ? 0 : 48, 0, 0);
        _card.MinimumHeightRequest = wide ? 480 : -1;
        _form.VerticalOptions = wide ? LayoutOptions.Center : LayoutOptions.Fill;
        _form.Padding = wide ? new Thickness(28, 22, 44, 16) : new Thickness(22, low ? 18 : tight ? 102 : 106, 22, 14);

        _backdrop.EdgeSize = wide ? Height * 0.36 : 250 + top;
        _backdrop.HeightRequest = _backdrop.EdgeSize + (wide ? 130 : phone ? 70 : 100);
    }
}
