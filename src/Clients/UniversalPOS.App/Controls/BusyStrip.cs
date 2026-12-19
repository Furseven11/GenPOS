using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.Controls;

/// <summary>
/// A thin moving line under the top bar while the screen is loading or saving, and a "taking longer than usual" note
/// after a few seconds. It has no percentage on purpose: these jobs cannot say how far along they are (real progress
/// bars are used where a job reports it, such as backups). Quick jobs (under 300 ms) never show it, so scanning does
/// not make it flicker. The screen itself stays usable; nothing is blocked by this strip.
/// </summary>
public sealed class BusyStrip : VerticalStackLayout
{
    public static readonly BindableProperty IsBusyProperty =
        BindableProperty.Create(nameof(IsBusy), typeof(bool), typeof(BusyStrip), false, propertyChanged: (b, _, _) => ((BusyStrip)b).OnBusyChanged());

    public static readonly BindableProperty IsSlowProperty =
        BindableProperty.Create(nameof(IsSlow), typeof(bool), typeof(BusyStrip), false, propertyChanged: (b, _, n) => ((BusyStrip)b)._slow.IsVisible = (bool)n);

    private static readonly TimeSpan ShowAfter = TimeSpan.FromMilliseconds(300);

    private readonly Grid _track;
    private readonly BoxView _bar;
    private readonly Label _slow;
    private IDispatcherTimer? _delay;
    private bool _animating;

    public BusyStrip()
    {
        Spacing = 0;
        var resources = Microsoft.Maui.Controls.Application.Current!.Resources;
        _bar = new BoxView { Color = (Color)resources["Primary"], HeightRequest = 3, WidthRequest = 160, HorizontalOptions = LayoutOptions.Start };
        _track = new Grid { HeightRequest = 3, IsClippedToBounds = true, IsVisible = false, BackgroundColor = (Color)resources["PrimarySoft"] };
        _track.Add(_bar);
        _slow = new Label
        {
            Text = "Still working… this is taking longer than usual. Please wait.",
            FontSize = 13,
            TextColor = (Color)resources["InfoText"],
            BackgroundColor = (Color)resources["InfoSoft"],
            Padding = new Thickness(16, 6),
            IsVisible = false,
        };
        Add(_track);
        Add(_slow);
        Unloaded += (_, _) => Stop();
    }

    public bool IsBusy
    {
        get => (bool)GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    public bool IsSlow
    {
        get => (bool)GetValue(IsSlowProperty);
        set => SetValue(IsSlowProperty, value);
    }

    private void OnBusyChanged()
    {
        if (!IsBusy)
        {
            Stop();
            return;
        }

        if (Dispatcher is null)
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
            if (IsBusy)
            {
                Start();
            }
        };
        return timer;
    }

    private void Start()
    {
        _track.IsVisible = true;
        if (!Motion.Enabled)
        {
            _bar.WidthRequest = -1;
            _bar.HorizontalOptions = LayoutOptions.Fill;
            return;
        }

        if (_animating)
        {
            return;
        }

        _animating = true;
        var animation = new Animation(v => _bar.TranslationX = v, -160, Math.Max(Width, 400) + 160);
        animation.Commit(this, "busy", length: 1100, easing: Easing.CubicInOut, repeat: () => _animating);
    }

    private void Stop()
    {
        _delay?.Stop();
        _animating = false;
        this.AbortAnimation("busy");
        _track.IsVisible = false;
        _slow.IsVisible = false;
    }
}
