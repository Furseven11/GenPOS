using Microsoft.Maui.Controls.Shapes;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.Controls;

/// <summary>
/// Grey placeholder rows shown where a list will appear, while it loads for the first time. It shows only when
/// <see cref="IsLoading"/> is true, the list is still empty (<see cref="ItemCount"/> is 0, e.g. bound to Rows.Count) and
/// the load has taken longer than 300 ms, so quick loads and refreshes of a filled list never flicker.
/// The rows pulse softly unless the device's animations are off.
/// </summary>
public sealed class SkeletonList : VerticalStackLayout
{
    public static readonly BindableProperty IsLoadingProperty =
        BindableProperty.Create(nameof(IsLoading), typeof(bool), typeof(SkeletonList), false, propertyChanged: (b, _, _) => ((SkeletonList)b).Update());

    public static readonly BindableProperty ItemCountProperty =
        BindableProperty.Create(nameof(ItemCount), typeof(int), typeof(SkeletonList), 0, propertyChanged: (b, _, _) => ((SkeletonList)b).Update());

    public static readonly BindableProperty RowsProperty =
        BindableProperty.Create(nameof(Rows), typeof(int), typeof(SkeletonList), 6, propertyChanged: (b, _, _) => ((SkeletonList)b).Build());

    private static readonly TimeSpan ShowAfter = TimeSpan.FromMilliseconds(300);

    private IDispatcherTimer? _delay;
    private bool _pulsing;

    public SkeletonList()
    {
        Spacing = 8;
        IsVisible = false;
        InputTransparent = true;
        SemanticProperties.SetDescription(this, "Loading");
        Build();
        Unloaded += (_, _) => Hide();
    }

    public bool IsLoading
    {
        get => (bool)GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    public int ItemCount
    {
        get => (int)GetValue(ItemCountProperty);
        set => SetValue(ItemCountProperty, value);
    }

    /// <summary>How many placeholder rows (default 6).</summary>
    public int Rows
    {
        get => (int)GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    private void Build()
    {
        Clear();
        var soft = (Color)Microsoft.Maui.Controls.Application.Current!.Resources["SoftBackground"];
        for (var i = 0; i < Math.Clamp(Rows, 1, 20); i++)
        {
            var title = new BoxView { HeightRequest = 14, CornerRadius = 4, Color = soft, HorizontalOptions = LayoutOptions.Start,
                                      WidthRequest = 140 + (i * 37 % 120) };
            var detail = new BoxView { HeightRequest = 10, CornerRadius = 4, Color = soft, HorizontalOptions = LayoutOptions.Start,
                                       WidthRequest = 90 + (i * 53 % 90) };
            Add(new Border
            {
                Padding = new Thickness(14, 12),
                StrokeShape = new RoundRectangle { CornerRadius = 8 },
                Content = new VerticalStackLayout { Spacing = 8, Children = { title, detail } },
            });
        }
    }

    private void Update()
    {
        if (!IsLoading || ItemCount > 0)
        {
            Hide();
            return;
        }

        if (IsVisible || Dispatcher is null)
        {
            return;
        }

        _delay ??= CreateDelay();
        _delay.Stop();
        _delay.Start();
    }

    private IDispatcherTimer CreateDelay()
    {
        var timer = Dispatcher.CreateTimer();
        timer.Interval = ShowAfter;
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (IsLoading && ItemCount == 0)
            {
                Show();
            }
        };
        return timer;
    }

    private void Show()
    {
        IsVisible = true;
        if (!Motion.Enabled || _pulsing)
        {
            return;
        }

        _pulsing = true;
        var pulse = new Animation
        {
            { 0, 0.5, new Animation(v => Opacity = v, 1, 0.55) },
            { 0.5, 1, new Animation(v => Opacity = v, 0.55, 1) },
        };
        pulse.Commit(this, "pulse", length: 1200, easing: Easing.SinInOut, finished: (_, _) => Opacity = 1, repeat: () => _pulsing);
    }

    private void Hide()
    {
        _delay?.Stop();
        _pulsing = false;
        this.AbortAnimation("pulse");
        Opacity = 1;
        IsVisible = false;
    }
}
