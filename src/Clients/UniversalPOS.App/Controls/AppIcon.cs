using Microsoft.Maui.Controls.Shapes;
using UniversalPOS.App.Resources.Styles;

namespace UniversalPOS.App.Controls;

/// <summary>Which drawing of an icon suits the place it is shown in.</summary>
public enum IconLook
{
    /// <summary>Navy and orange, on white and light places.</summary>
    Light,

    /// <summary>White and orange, on navy and blue places.</summary>
    Dark,

    /// <summary>On its own blue block, for the menus and cards.</summary>
    Tile,
}

/// <summary>
/// One icon of the owner's set (<see cref="Icons"/>), or a <see cref="Symbols"/> sign in the same colours where the set has
/// none. It is only a picture: it takes no taps and screen readers skip it, so the words beside it must say what it means.
/// </summary>
public sealed class AppIcon : Grid
{
    // The corner of the set's own blue blocks: 27 on a 120 wide drawing.
    private const double TileCorner = 27d / 120d;

    public static readonly BindableProperty NameProperty =
        BindableProperty.Create(nameof(Name), typeof(string), typeof(AppIcon), propertyChanged: (b, _, _) => ((AppIcon)b).Draw());

    public static readonly BindableProperty LookProperty =
        BindableProperty.Create(nameof(Look), typeof(IconLook), typeof(AppIcon), IconLook.Light, propertyChanged: (b, _, _) => ((AppIcon)b).Draw());

    public static readonly BindableProperty SizeProperty =
        BindableProperty.Create(nameof(Size), typeof(double), typeof(AppIcon), 24d, propertyChanged: (b, _, _) => ((AppIcon)b).Draw());

    public AppIcon()
    {
        InputTransparent = true;
        HorizontalOptions = LayoutOptions.Center;
        VerticalOptions = LayoutOptions.Center;
        AutomationProperties.SetIsInAccessibleTree(this, false);
    }

    /// <summary>A constant of <see cref="Icons"/> or <see cref="Symbols"/>.</summary>
    public string? Name
    {
        get => (string?)GetValue(NameProperty);
        set => SetValue(NameProperty, value);
    }

    public IconLook Look
    {
        get => (IconLook)GetValue(LookProperty);
        set => SetValue(LookProperty, value);
    }

    /// <summary>Width and height.</summary>
    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    private void Draw()
    {
        WidthRequest = Size;
        HeightRequest = Size;
        Children.Clear();
        if (string.IsNullOrEmpty(Name))
        {
            return;
        }

        // A font sign is one character; the set's names are words.
        Children.Add(Name.Length == 1 ? Symbol(Name) : new Image { Source = FileOf(Name), Aspect = Aspect.AspectFit });
    }

    private string FileOf(string name) => Look switch
    {
        IconLook.Dark => $"ic_{name}_dark.png",
        IconLook.Tile => $"tile_{name}.png",
        _ => $"ic_{name}.png",
    };

    private View Symbol(string glyph)
    {
        var colours = Microsoft.Maui.Controls.Application.Current!.Resources;
        var label = new Label
        {
            Text = glyph,
            FontFamily = Symbols.FontFamily,
            FontSize = Look is IconLook.Tile ? Size * 0.6 : Size,
            FontAutoScalingEnabled = false,
            TextColor = Look is IconLook.Light ? (Color)colours["Heading"] : Colors.White,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center,
        };
        return Look is not IconLook.Tile ? label : new Border
        {
            StrokeThickness = 0,
            Padding = 0,
            BackgroundColor = (Color)colours["Primary"],
            StrokeShape = new RoundRectangle { CornerRadius = Size * TileCorner },
            Content = label,
        };
    }
}
