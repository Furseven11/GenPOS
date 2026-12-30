using System.Collections.ObjectModel;
using Microsoft.Maui.Controls.Shapes;
using UniversalPOS.App.Controls;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Application.Catalog;

namespace UniversalPOS.App.Pages;

/// <summary>One line on screen: a group to open or close, or a choice.</summary>
public sealed record ChoiceRow(ChoiceLine Line, bool IsChosen)
{
    public string Title => Line.Name;

    public Thickness Inset => new(16 + (Line.Depth * 24), 6, 12, 6);

    public string Font => Line.IsGroup || IsChosen ? "InterSemiBold" : "Inter";

    public string? Sign => Line.IsGroup ? Symbols.ExpandMore : IsChosen ? Symbols.Check : null;

    public double Turn => Line.IsOpen ? 180 : 0;

    public string Spoken => Line.IsGroup ? $"{Title}, {(Line.IsOpen ? "open. Tap to close" : "closed. Tap to open")}" : IsChosen ? $"{Title}, chosen" : Title;
}

/// <summary>
/// Chooses one from a long list (docs/SPRINT-46.md): a search box on top, and what is inside another shows once that one is tapped.
/// Opened by <see cref="ChoiceField"/>; the form under it keeps everything typed.
/// </summary>
public sealed class ChoicePage : ContentPage
{
    private static ChoicePage? _current;

    private readonly TaskCompletionSource<Option?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ObservableCollection<ChoiceRow> _rows = [];
    private readonly IReadOnlyList<Option> _options;
    private readonly IReadOnlyList<(Guid Id, string Path)> _paths;
    private readonly Option? _none;
    private readonly string _noneText;
    private readonly Guid _chosen;
    private readonly PillEntry _search;
    private readonly CollectionView _list;
    private HashSet<Guid> _turned;

    public ChoicePage(string title, string searchHint, string emptyHint, string? noneText, IReadOnlyList<Option> options, Option? chosen)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _none = options.FirstOrDefault(o => o.IdOrNull is null);
        _noneText = noneText ?? _none?.Title ?? string.Empty;
        _paths = [.. options.Where(o => o.IdOrNull is not null).Select(o => (o.Id, o.Title))];
        _chosen = chosen?.Id ?? Guid.Empty;
        _turned = ChoiceTree.OpenFor(_paths, _chosen);

        var resources = Microsoft.Maui.Controls.Application.Current!.Resources;
        Title = title;
        BackgroundColor = (Color)resources["CardBackground"];
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.All); // the list ends above the keyboard

        var close = new Button
        {
            Text = Symbols.Close,
            FontFamily = Symbols.FontFamily,
            FontSize = 24,
            Padding = 0,
            WidthRequest = 48,
            HeightRequest = 48,
            BackgroundColor = Colors.Transparent,
            TextColor = (Color)resources["Heading"],
        };
        close.Clicked += (_, _) => Finish(null);
        SemanticProperties.SetDescription(close, "Close without choosing");
        var heading = new Label { Text = title, Style = (Style)resources["Title"], FontSize = 20, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation };
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level1);
        var head = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
            Padding = new Thickness(16, 8, 4, 0),
            Children = { heading, close },
        };
        Grid.SetColumn(close, 1);

        _search = new PillEntry { Placeholder = searchHint, ReturnType = ReturnType.Done, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
        SemanticProperties.SetDescription(_search, searchHint);
        _search.TextChanged += (_, _) => Search();
        _search.Completed += (_, _) => TakeOnlyOne();
        var glass = new AppIcon { Name = Icons.Search, Size = 22 };
        var searchBox = new Border
        {
            Stroke = (Color)resources["Border"],
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            BackgroundColor = (Color)resources["PageBackground"],
            Padding = new Thickness(12, 0),
            Margin = new Thickness(16, 4, 16, 8),
            HeightRequest = 52,
            Content = new Grid
            {
                ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)],
                ColumnSpacing = 10,
                Children = { glass, _search },
            },
        };
        Grid.SetColumn(_search, 1);

        _list = new CollectionView
        {
            ItemsSource = _rows,
            SelectionMode = SelectionMode.None,
            ItemTemplate = new DataTemplate(MakeRow),
            EmptyView = new Label
            {
                Text = emptyHint,
                Style = (Style)resources["Caption"],
                Padding = new Thickness(16, 24),
                HorizontalTextAlignment = TextAlignment.Center,
            },
        };
        var body = new Grid
        {
            RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star)],
            MaximumWidthRequest = 600,
            Children = { head, searchBox, _list },
        };
        Grid.SetRow(searchBox, 1);
        Grid.SetRow(_list, 2);
        Content = body;
        Show();
    }

    /// <summary>What was chosen; null when it was closed without choosing.</summary>
    public Task<Option?> Result => _result.Task;

    /// <summary>The user was signed out while the list was open.</summary>
    internal static async Task CloseOpenAsync(Shell shell)
    {
        if (_current is { } page && shell.Navigation.ModalStack is [.., var top] && ReferenceEquals(top, page))
        {
            page._result.TrySetResult(null);
            await shell.Navigation.PopModalAsync(animated: false);
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _current = this;

        // With a real keyboard, type right away. On a phone the keyboard would hide half of the list.
        if (DeviceInfo.Current.Platform == DevicePlatform.WinUI)
        {
            _search.Focus();
        }
    }

    protected override bool OnBackButtonPressed()
    {
        Finish(null);
        return true;
    }

    private View MakeRow()
    {
        var resources = Microsoft.Maui.Controls.Application.Current!.Resources;
        var name = new Label { FontSize = 17, TextColor = (Color)resources["TextMain"], VerticalOptions = LayoutOptions.Center };
        name.SetBinding(Label.TextProperty, static (ChoiceRow r) => r.Title);
        name.SetBinding(Label.FontFamilyProperty, static (ChoiceRow r) => r.Font);
        var sign = new AppIcon { Size = 24 };
        sign.SetBinding(AppIcon.NameProperty, static (ChoiceRow r) => r.Sign);
        sign.SetBinding(RotationProperty, static (ChoiceRow r) => r.Turn);
        var row = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(new GridLength(24))],
            ColumnSpacing = 8,
            MinimumHeightRequest = 52,
            BackgroundColor = Colors.Transparent,
            Children = { name, sign },
        };
        Grid.SetColumn(sign, 1);
        row.SetBinding(Microsoft.Maui.Controls.Layout.PaddingProperty, static (ChoiceRow r) => r.Inset);
        row.SetBinding(SemanticProperties.DescriptionProperty, static (ChoiceRow r) => r.Spoken);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (s, _) => Tapped((ChoiceRow)((BindableObject)s!).BindingContext);
        row.GestureRecognizers.Add(tap);
        return row;
    }

    private void Tapped(ChoiceRow row)
    {
        if (!row.Line.IsGroup)
        {
            Finish(row.Line.Id == Guid.Empty ? _none : _options.First(o => o.Id == row.Line.Id));
            return;
        }

        if (!_turned.Remove(row.Line.Id))
        {
            _turned.Add(row.Line.Id);
        }

        Show();
    }

    private void Search()
    {
        _turned = string.IsNullOrWhiteSpace(_search.Text) ? ChoiceTree.OpenFor(_paths, _chosen) : [];
        Show();
        if (_rows.Count > 0)
        {
            _list.ScrollTo(0, position: ScrollToPosition.Start, animate: false);
        }
    }

    /// <summary>Enter chooses when the search left exactly one.</summary>
    private void TakeOnlyOne()
    {
        if (!string.IsNullOrWhiteSpace(_search.Text) && _rows.Where(r => !r.Line.IsGroup).ToList() is [var one])
        {
            Tapped(one);
        }
    }

    /// <summary>Changes only the lines that differ, so the list stays where it was scrolled to when a group opens.</summary>
    private void Show()
    {
        var lines = ChoiceTree.Show(_paths, _search.Text, _turned).Select(l => new ChoiceRow(l, !l.IsGroup && l.Id == _chosen)).ToList();
        if (_none is not null && string.IsNullOrWhiteSpace(_search.Text))
        {
            lines.Insert(0, new ChoiceRow(new ChoiceLine(Guid.Empty, _noneText, 0), _chosen == Guid.Empty));
        }

        var same = 0;
        while (same < lines.Count && same < _rows.Count && lines[same] == _rows[same])
        {
            same++;
        }

        var after = 0;
        while (after < lines.Count - same && after < _rows.Count - same && lines[^(after + 1)] == _rows[^(after + 1)])
        {
            after++;
        }

        for (var i = _rows.Count - after - 1; i >= same; i--)
        {
            _rows.RemoveAt(i);
        }

        for (var i = same; i < lines.Count - after; i++)
        {
            _rows.Insert(i, lines[i]);
        }
    }

    private async void Finish(Option? chosen)
    {
        if (_result.TrySetResult(chosen))
        {
            _current = null;
            await Navigation.PopModalAsync(animated: false);
        }
    }
}
