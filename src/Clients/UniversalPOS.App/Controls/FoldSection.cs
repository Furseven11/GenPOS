using UniversalPOS.App.Resources.Styles;

namespace UniversalPOS.App.Controls;

/// <summary>A card with a title that opens and closes, so a long form starts as a short list of what can be changed.</summary>
[ContentProperty(nameof(Body))]
public sealed class FoldSection : ContentView
{
    public static readonly BindableProperty TitleProperty = BindableProperty.Create(nameof(Title), typeof(string), typeof(FoldSection), string.Empty,
        propertyChanged: (b, _, v) => ((FoldSection)b)._title.Text = (string)v);

    public static readonly BindableProperty DetailProperty = BindableProperty.Create(nameof(Detail), typeof(string), typeof(FoldSection), string.Empty,
        propertyChanged: (b, _, v) => ((FoldSection)b)._detail.Text = (string)v);

    public static readonly BindableProperty IsOpenProperty = BindableProperty.Create(nameof(IsOpen), typeof(bool), typeof(FoldSection), false,
        BindingMode.TwoWay, propertyChanged: (b, _, _) => ((FoldSection)b).ShowOpen());

    public static readonly BindableProperty BodyProperty = BindableProperty.Create(nameof(Body), typeof(View), typeof(FoldSection), null,
        propertyChanged: (b, _, v) => ((FoldSection)b)._body.Content = (View?)v);

    private readonly Label _title = new() { FontFamily = "InterSemiBold", FontSize = 17 };
    private readonly Label _detail = new() { FontSize = 14 };
    private readonly AppIcon _arrow = new() { Name = Symbols.ExpandMore, Size = 24, VerticalOptions = LayoutOptions.Center };
    private readonly ContentView _body = new() { IsVisible = false, Margin = new Thickness(0, 12, 0, 0) };

    public FoldSection()
    {
        var resources = Microsoft.Maui.Controls.Application.Current!.Resources;
        _title.TextColor = (Color)resources["Heading"];
        _detail.Style = (Style)resources["Caption"];
        var words = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = { _title, _detail } };
        var head = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
            ColumnSpacing = 12,
            MinimumHeightRequest = 44,
            BackgroundColor = Colors.Transparent,
            Children = { words, _arrow },
        };
        Grid.SetColumn(_arrow, 1);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => IsOpen = !IsOpen;
        head.GestureRecognizers.Add(tap);
        Content = new Border
        {
            Style = (Style)resources["Card"],
            Padding = new Thickness(16, 10),
            Content = new VerticalStackLayout { Children = { head, _body } },
        };
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>What is inside, in a few words.</summary>
    public string Detail
    {
        get => (string)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public View? Body
    {
        get => (View?)GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    private void ShowOpen()
    {
        _body.IsVisible = IsOpen;
        _arrow.Rotation = IsOpen ? 180 : 0;
    }
}
