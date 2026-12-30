using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.Controls;

/// <summary>
/// The bar of the loading screen. It fills up when the work can say how far it is (<see cref="Done"/>), and otherwise a piece of it moves from
/// left to right: a made-up percentage would only mislead.
/// </summary>
public sealed class LoadingBar : Grid
{
    public static readonly BindableProperty DoneProperty =
        BindableProperty.Create(nameof(Done), typeof(double?), typeof(LoadingBar), null, propertyChanged: (b, _, _) => ((LoadingBar)b).Show());

    private const double BarWidth = 240;
    private const double PieceWidth = 80;

    private readonly BoxView _fill = new() { Color = Colors.White, CornerRadius = 3, HeightRequest = 6, WidthRequest = PieceWidth, HorizontalOptions = LayoutOptions.Start };
    private bool _moving;

    public LoadingBar()
    {
        WidthRequest = BarWidth;
        HeightRequest = 6;
        IsClippedToBounds = true;
        HorizontalOptions = LayoutOptions.Center;
        Add(new BoxView { Color = Colors.White.WithAlpha(0.25f), CornerRadius = 3 });
        Add(_fill);
        Loaded += (_, _) => Show();
        Unloaded += (_, _) => Stop();
    }

    /// <summary>0 to 1, or null when not known.</summary>
    public double? Done
    {
        get => (double?)GetValue(DoneProperty);
        set => SetValue(DoneProperty, value);
    }

    private void Show()
    {
        if (Done is { } done)
        {
            Stop();
            _fill.TranslationX = 0;
            _fill.WidthRequest = Math.Clamp(done, 0.04, 1) * BarWidth; // a little at the start, so it is seen to be a bar
        }
        else if (!Motion.Enabled)
        {
            _fill.WidthRequest = BarWidth;
        }
        else if (!_moving && IsLoaded)
        {
            _moving = true;
            _fill.WidthRequest = PieceWidth;
            new Animation(x => _fill.TranslationX = x, -PieceWidth, BarWidth)
                .Commit(this, "moving", length: 1300, easing: Easing.CubicInOut, repeat: () => _moving);
        }
    }

    private void Stop()
    {
        _moving = false;
        this.AbortAnimation("moving");
    }
}
