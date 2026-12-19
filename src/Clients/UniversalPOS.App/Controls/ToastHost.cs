using Microsoft.Maui.Controls.Shapes;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.Services.Ui;

namespace UniversalPOS.App.Controls;

/// <summary>
/// Where toasts appear on a screen: top-right on wide screens, across the top on phones. The app frame
/// (<see cref="ChromeLayout"/>) has one; screens without the frame (sign-in, lock) add their own.
/// Input passes through except on the toasts themselves. <see cref="Notifier"/> picks the host of the screen on show.
/// </summary>
public sealed class ToastHost : Grid
{
    private const int MaxToasts = 3;

    private static readonly List<WeakReference<ToastHost>> Hosts = [];

    private readonly VerticalStackLayout _stack;

    public ToastHost()
    {
        InputTransparent = false;
        CascadeInputTransparent = false;
        VerticalOptions = LayoutOptions.Start;
        HorizontalOptions = LayoutOptions.Fill;
        ZIndex = 100;
        _stack = new VerticalStackLayout
        {
            Spacing = 8,
            Padding = new Thickness(12, 12, 12, 0),
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            MaximumWidthRequest = 420,
        };
        Add(_stack);
        // An empty host must not catch taps meant for the screen under it.
        InputTransparent = true;
        SizeChanged += (_, _) => _stack.HorizontalOptions = Width < 600 ? LayoutOptions.Fill : LayoutOptions.End;
        Loaded += (_, _) => Register(this);
        Unloaded += (_, _) => Unregister(this);
    }

    /// <summary>The host on the screen the user sees now (top modal first, then the current Shell page).</summary>
    internal static ToastHost? Active()
    {
        var shell = Shell.Current;
        Page? page = shell?.Navigation.ModalStack.LastOrDefault() ?? shell?.CurrentPage;
        lock (Hosts)
        {
            Hosts.RemoveAll(w => !w.TryGetTarget(out _));
            ToastHost? fallback = null;
            for (var i = Hosts.Count - 1; i >= 0; i--)
            {
                if (!Hosts[i].TryGetTarget(out var host) || !host.IsLoaded)
                {
                    continue;
                }

                if (page is not null && ReferenceEquals(host.OwnerPage(), page))
                {
                    return host;
                }

                fallback ??= host;
            }

            return page is null ? fallback : null;
        }
    }

    /// <summary>True when a toast with this text is already on screen (it is then kept, not repeated).</summary>
    internal bool Refresh(string text)
    {
        foreach (var child in _stack.Children)
        {
            if (child is Toast toast && toast.Text == text)
            {
                toast.Restart();
                return true;
            }
        }

        return false;
    }

    internal async Task ShowAsync(NoticeKind kind, string? title, string message)
    {
        while (_stack.Children.Count >= MaxToasts && _stack.Children[0] is Toast oldest)
        {
            _stack.Remove(oldest);
        }

        var toast = new Toast(kind, title, message, Close);
        _stack.Add(toast);
        InputTransparent = false;
        await Motion.EnterAsync(toast, Motion.ToastMs);
        toast.Restart();
    }

    private async void Close(Toast toast)
    {
        try
        {
            await Motion.LeaveAsync(toast, Motion.ToastMs);
        }
        finally
        {
            _stack.Remove(toast);
            InputTransparent = _stack.Children.Count == 0;
        }
    }

    private Page? OwnerPage()
    {
        Element? element = Parent;
        while (element is not null and not Page)
        {
            element = element.Parent;
        }

        return element as Page;
    }

    private static void Register(ToastHost host)
    {
        lock (Hosts)
        {
            Hosts.RemoveAll(w => !w.TryGetTarget(out var h) || ReferenceEquals(h, host));
            Hosts.Add(new WeakReference<ToastHost>(host));
        }
    }

    private static void Unregister(ToastHost host)
    {
        lock (Hosts)
        {
            Hosts.RemoveAll(w => !w.TryGetTarget(out var h) || ReferenceEquals(h, host));
        }
    }

    /// <summary>One toast: coloured stripe and icon by kind, text, close button. Closes itself after a while.</summary>
    private sealed class Toast : Border
    {
        private readonly Action<Toast> _close;
        private readonly TimeSpan _visibleFor;
        private IDispatcherTimer? _timer;

        public Toast(NoticeKind kind, string? title, string message, Action<Toast> close)
        {
            _close = close;
            Text = (title ?? string.Empty) + "\n" + message;
            var (glyph, strong, soft) = kind switch
            {
                NoticeKind.Success => (Icons.CheckCircle, "SuccessText", "SuccessSoft"),
                NoticeKind.Warning => (Icons.Warning, "WarningText", "WarningSoft"),
                NoticeKind.Error => (Icons.Error, "Danger", "DangerSoft"),
                _ => (Icons.Info, "InfoText", "InfoSoft"),
            };

            // Errors and warnings stay longer: they usually need reading.
            _visibleFor = kind is NoticeKind.Error or NoticeKind.Warning ? TimeSpan.FromSeconds(7) : TimeSpan.FromSeconds(4);

            var icon = new Label
            {
                Text = glyph,
                FontFamily = Icons.FontFamily,
                FontSize = 22,
                TextColor = Res(strong),
                VerticalTextAlignment = TextAlignment.Start,
            };
            var texts = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            if (!string.IsNullOrWhiteSpace(title))
            {
                texts.Add(new Label { Text = title, FontFamily = "InterSemiBold", FontSize = 15, TextColor = Res("Heading") });
            }

            texts.Add(new Label { Text = message, FontSize = 14, TextColor = Res("TextMain"), LineBreakMode = LineBreakMode.WordWrap });

            var closeButton = new Label
            {
                Text = Icons.Close,
                FontFamily = Icons.FontFamily,
                FontSize = 18,
                TextColor = Res("Muted"),
                WidthRequest = 32,
                HeightRequest = 32,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center,
                VerticalOptions = LayoutOptions.Start,
            };
            closeButton.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => Dismiss()) });
            AutomationProperties.SetName(closeButton, "Close message");

            var grid = new Grid
            {
                ColumnSpacing = 10,
                ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            };
            grid.Add(icon, 0);
            grid.Add(texts, 1);
            grid.Add(closeButton, 2);

            BackgroundColor = Res(soft);
            Stroke = Res(strong);
            StrokeThickness = 1;
            StrokeShape = new RoundRectangle { CornerRadius = 8 };
            Padding = new Thickness(12, 10, 6, 10);
            Shadow = new Shadow { Brush = new SolidColorBrush(Color.FromArgb("#330B1F3A")), Offset = new Point(0, 4), Radius = 12, Opacity = 0.4f };
            Content = grid;
            SemanticProperties.SetDescription(this, string.IsNullOrWhiteSpace(title) ? message : $"{title}. {message}");
        }

        public string Text { get; }

        public void Restart()
        {
            _timer ??= CreateTimer();
            _timer.Stop();
            _timer.Start();
        }

        private IDispatcherTimer CreateTimer()
        {
            var timer = Dispatcher.CreateTimer();
            timer.Interval = _visibleFor;
            timer.IsRepeating = false;
            timer.Tick += (_, _) => Dismiss();
            return timer;
        }

        private void Dismiss()
        {
            _timer?.Stop();
            _close(this);
        }

        private static Color Res(string key) => (Color)Microsoft.Maui.Controls.Application.Current!.Resources[key];
    }
}
