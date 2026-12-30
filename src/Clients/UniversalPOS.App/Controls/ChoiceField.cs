using UniversalPOS.App.Pages;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;

namespace UniversalPOS.App.Controls;

/// <summary>
/// A box to choose one from a long list, such as a category or a brand (docs/SPRINT-46.md): looks like a Picker and opens
/// <see cref="ChoicePage"/>, with a search box and groups that open and close. Short lists keep the Picker.
/// </summary>
public sealed class ChoiceField : ContentView
{
    public static readonly BindableProperty TitleProperty = BindableProperty.Create(nameof(Title), typeof(string), typeof(ChoiceField), string.Empty,
        propertyChanged: (b, _, _) => ((ChoiceField)b).ShowChosen());

    public static readonly BindableProperty ChoicesProperty = BindableProperty.Create(nameof(Choices), typeof(IEnumerable<Option>), typeof(ChoiceField));

    public static readonly BindableProperty ChosenProperty = BindableProperty.Create(nameof(Chosen), typeof(Option), typeof(ChoiceField), null,
        BindingMode.TwoWay, propertyChanged: (b, _, _) => ((ChoiceField)b).ShowChosen());

    public static readonly BindableProperty NoneTextProperty = BindableProperty.Create(nameof(NoneText), typeof(string), typeof(ChoiceField));

    public static readonly BindableProperty SearchHintProperty = BindableProperty.Create(nameof(SearchHint), typeof(string), typeof(ChoiceField), "Search");

    public static readonly BindableProperty EmptyHintProperty = BindableProperty.Create(nameof(EmptyHint), typeof(string), typeof(ChoiceField), "Nothing like that.");

    private readonly Label _text = new() { FontSize = 17, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 6) };
    private readonly BoxView _line = new() { HeightRequest = 1, VerticalOptions = LayoutOptions.End };
    private bool _open;

    public ChoiceField()
    {
        var resources = Microsoft.Maui.Controls.Application.Current!.Resources;
        _line.Color = (Color)resources["Border"];
        var arrow = new AppIcon { Name = Symbols.ExpandMore, Size = 24 };
        var box = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
            ColumnSpacing = 8,
            Padding = new Thickness(4, 0),
            MinimumHeightRequest = 52,
            BackgroundColor = (Color)resources["CardBackground"],
            Children = { _text, arrow, _line },
        };
        Grid.SetColumn(arrow, 1);
        Grid.SetColumnSpan(_line, 2);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await OpenAsync();
        box.GestureRecognizers.Add(tap);
        Content = box;
        ShowChosen();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>In the order to show. One with an empty id stands for "none".</summary>
    public IEnumerable<Option>? Choices
    {
        get => (IEnumerable<Option>?)GetValue(ChoicesProperty);
        set => SetValue(ChoicesProperty, value);
    }

    public Option? Chosen
    {
        get => (Option?)GetValue(ChosenProperty);
        set => SetValue(ChosenProperty, value);
    }

    /// <summary>How "none" reads in the list, where "Select category" would say nothing. Blank = its own words.</summary>
    public string? NoneText
    {
        get => (string?)GetValue(NoneTextProperty);
        set => SetValue(NoneTextProperty, value);
    }

    public string SearchHint
    {
        get => (string)GetValue(SearchHintProperty);
        set => SetValue(SearchHintProperty, value);
    }

    /// <summary>What to say when the search finds nothing.</summary>
    public string EmptyHint
    {
        get => (string)GetValue(EmptyHintProperty);
        set => SetValue(EmptyHintProperty, value);
    }

    private void ShowChosen()
    {
        var resources = Microsoft.Maui.Controls.Application.Current!.Resources;
        _text.Text = Chosen?.Title ?? Title;
        _text.TextColor = (Color)resources[Chosen?.IdOrNull is null ? "Muted" : "TextMain"];
        SemanticProperties.SetDescription(this, $"{Title}: {_text.Text}");
        SemanticProperties.SetHint(this, "Opens the list to choose from");
    }

    private async Task OpenAsync()
    {
        if (_open || !IsEnabled || Choices is not { } choices)
        {
            return;
        }

        _open = true;
        try
        {
            SoftKeyboard.Close();
            var page = new ChoicePage(Title, SearchHint, EmptyHint, NoneText, [.. choices], Chosen);
            await Shell.Current.Navigation.PushModalAsync(page, animated: false);
            if (await page.Result is { } chosen)
            {
                Chosen = chosen;
            }
        }
        finally
        {
            _open = false;
        }
    }
}
