using Microsoft.Maui.Controls.Shapes;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.Controls;

/// <summary>Product name, maker and tagline for the screens shown before sign-in (start, setup, sign-in, lock).</summary>
public sealed class BrandHeader : ContentView
{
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
        var grid = new Grid { ColumnSpacing = 14, Margin = new Thickness(0, 0, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        grid.Add(mark, 0);
        grid.Add(text, 1);
        Content = grid;
    }
}
