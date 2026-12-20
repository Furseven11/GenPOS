using Microsoft.Maui.Controls.Shapes;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.Controls;

/// <summary>
/// Product name, maker and tagline for the screens shown before sign-in (start, setup, sign-in, lock). With
/// <see cref="ShowVersion"/> it also shows the app version (one source: ApplicationDisplayVersion, via AppChrome).
/// </summary>
public sealed class BrandHeader : ContentView
{
    public static readonly BindableProperty ShowVersionProperty =
        BindableProperty.Create(nameof(ShowVersion), typeof(bool), typeof(BrandHeader), false,
            propertyChanged: (b, _, n) => ((BrandHeader)b)._version.IsVisible = (bool)n);

    private readonly Label _version;

    public bool ShowVersion
    {
        get => (bool)GetValue(ShowVersionProperty);
        set => SetValue(ShowVersionProperty, value);
    }

    public BrandHeader()
    {
        var resources = Microsoft.Maui.Controls.Application.Current!.Resources;
        var mark = new Border
        {
            WidthRequest = 56,
            HeightRequest = 56,
            BackgroundColor = (Color)resources["Primary"],
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            VerticalOptions = LayoutOptions.Center,
            Content = new Label
            {
                Text = Icons.Storefront,
                FontFamily = Icons.FontFamily,
                FontSize = 34,
                TextColor = Colors.White,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
            },
        };
        var text = new VerticalStackLayout
        {
            Spacing = 0,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label { Text = AppChrome.ProductName, FontFamily = "InterExtraBold", FontSize = 26, TextColor = (Color)resources["Heading"] },
                new Label { Text = AppChrome.Maker, FontSize = 13, TextColor = (Color)resources["Muted"] },
                new Label { Text = AppChrome.Tagline, FontFamily = "InterMedium", FontSize = 14, TextColor = (Color)resources["Teal"] },
            },
        };
        _version = new Label
        {
            Text = AppChrome.Current?.Version ?? $"v{AppInfo.Current.VersionString}",
            FontFamily = "InterSemiBold",
            FontSize = 12,
            TextColor = (Color)resources["Primary"],
            BackgroundColor = (Color)resources["PrimarySoft"],
            Padding = new Thickness(8, 3),
            VerticalOptions = LayoutOptions.Start,
            IsVisible = false,
        };
        SemanticProperties.SetDescription(_version, $"Version {_version.Text.TrimStart('v')}");
        var grid = new Grid { ColumnSpacing = 14, Margin = new Thickness(0, 0, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.Add(mark, 0);
        grid.Add(text, 1);
        grid.Add(_version, 2);
        Content = grid;
    }
}
