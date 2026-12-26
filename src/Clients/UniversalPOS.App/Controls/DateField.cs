using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using UniversalPOS.App.Resources.Styles;

namespace UniversalPOS.App.Controls;

/// <summary>
/// A date box that opens the calendar (Android date dialog, Windows calendar flyout) instead of typing YYYY-MM-DD.
/// Binds to the same text the screen already validates (<see cref="Value"/>, in <see cref="ValueFormat"/>), so view
/// models and their rules stay as they are. When <see cref="IsOptional"/>, an empty value shows "Choose a date" and the
/// date can be cleared again.
/// </summary>
public sealed class DateField : Grid
{
    public static readonly BindableProperty ValueProperty =
        BindableProperty.Create(nameof(Value), typeof(string), typeof(DateField), string.Empty, BindingMode.TwoWay,
            propertyChanged: (b, _, _) => ((DateField)b).ShowValue());

    public static readonly BindableProperty ValueFormatProperty =
        BindableProperty.Create(nameof(ValueFormat), typeof(string), typeof(DateField), "yyyy-MM-dd",
            propertyChanged: (b, _, _) => ((DateField)b).ShowValue());

    public static readonly BindableProperty DisplayFormatProperty =
        BindableProperty.Create(nameof(DisplayFormat), typeof(string), typeof(DateField), "MMM d, yyyy",
            propertyChanged: (b, _, n) => ((DateField)b)._picker.Format = (string)n);

    public static readonly BindableProperty IsOptionalProperty =
        BindableProperty.Create(nameof(IsOptional), typeof(bool), typeof(DateField), false, propertyChanged: (b, _, _) => ((DateField)b).ShowValue());

    public static readonly BindableProperty PlaceholderProperty =
        BindableProperty.Create(nameof(Placeholder), typeof(string), typeof(DateField), "Choose a date",
            propertyChanged: (b, _, n) => ((DateField)b)._choose.Text = (string)n);

    private readonly DatePicker _picker;
    private readonly Button _choose;
    private readonly Label _clear;
    private readonly Label _icon;
    private bool _updating;

    public DateField()
    {
        ColumnSpacing = 4;
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        _icon = new Label
        {
            Text = Symbols.CalendarMonth,
            FontFamily = Symbols.FontFamily,
            FontSize = 22,
            TextColor = (Color)Microsoft.Maui.Controls.Application.Current!.Resources["Primary"],
            VerticalTextAlignment = TextAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            InputTransparent = true,
        };
        _picker = new DatePicker { Format = "MMM d, yyyy", VerticalOptions = LayoutOptions.Center };
        _picker.DateSelected += (_, e) => Store(e.NewDate);
        _choose = new Button
        {
            Text = "Choose a date",
            Style = (Style)Microsoft.Maui.Controls.Application.Current!.Resources["SecondaryButton"],
            HorizontalOptions = LayoutOptions.Start,
        };
        _choose.Clicked += (_, _) =>
        {
            Store(DateTime.Today);
            _picker.Focus();
        };
        _clear = new Label
        {
            Text = Symbols.Close,
            FontFamily = Symbols.FontFamily,
            FontSize = 20,
            TextColor = (Color)Microsoft.Maui.Controls.Application.Current!.Resources["Muted"],
            WidthRequest = 40,
            HeightRequest = 40,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center,
        };
        _clear.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => Value = string.Empty) });
        AutomationProperties.SetName(_clear, "Clear the date");

        this.Add(_icon, 0);
        this.Add(_picker, 1);
        this.Add(_choose, 1);
        this.Add(_clear, 2);
        ShowValue();
    }

    /// <summary>The date as text in <see cref="ValueFormat"/>; empty when no date is chosen.</summary>
    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>Format of <see cref="Value"/>: "yyyy-MM-dd" (default) or "yyyy-MM" for a month.</summary>
    public string ValueFormat
    {
        get => (string)GetValue(ValueFormatProperty);
        set => SetValue(ValueFormatProperty, value);
    }

    /// <summary>How the chosen date reads in the box ("MMM d, yyyy"; "MMMM yyyy" for a month).</summary>
    public string DisplayFormat
    {
        get => (string)GetValue(DisplayFormatProperty);
        set => SetValue(DisplayFormatProperty, value);
    }

    public bool IsOptional
    {
        get => (bool)GetValue(IsOptionalProperty);
        set => SetValue(IsOptionalProperty, value);
    }

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName == nameof(IsEnabled))
        {
            _picker.IsEnabled = _choose.IsEnabled = IsEnabled;
            _clear.IsVisible = IsEnabled && IsOptional && HasDate(out _);
        }
    }

    private bool HasDate(out DateTime date) =>
        DateTime.TryParseExact(Value?.Trim(), ValueFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private void ShowValue()
    {
        if (_picker is null)
        {
            return;
        }

        _updating = true;
        try
        {
            var has = HasDate(out var date);
            if (has)
            {
                _picker.Date = date;
            }

            // A required date with no valid text still shows a calendar (today) so the user can pick one.
            var showPicker = has || !IsOptional;
            _picker.IsVisible = showPicker;
            _choose.IsVisible = !showPicker;
            _icon.IsVisible = showPicker;
            _clear.IsVisible = IsEnabled && IsOptional && has;
        }
        finally
        {
            _updating = false;
        }
    }

    private void Store(DateTime? date)
    {
        if (_updating || date is not { } d)
        {
            return;
        }

        Value = d.ToString(ValueFormat, CultureInfo.InvariantCulture);
    }
}
