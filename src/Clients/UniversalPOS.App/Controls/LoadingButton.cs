using System.Windows.Input;

namespace UniversalPOS.App.Controls;

/// <summary>
/// A button that shows a spinner and stays disabled while its own work runs, so a form cannot be sent twice.
/// Use <see cref="IsLoading"/> for the work of this button (usually the page's IsBusy).
/// </summary>
public sealed class LoadingButton : Grid
{
    public static readonly BindableProperty TextProperty =
        BindableProperty.Create(nameof(Text), typeof(string), typeof(LoadingButton), string.Empty, propertyChanged: (b, _, _) => ((LoadingButton)b).Update());

    public static readonly BindableProperty LoadingTextProperty =
        BindableProperty.Create(nameof(LoadingText), typeof(string), typeof(LoadingButton), null, propertyChanged: (b, _, _) => ((LoadingButton)b).Update());

    public static readonly BindableProperty CommandProperty =
        BindableProperty.Create(nameof(Command), typeof(ICommand), typeof(LoadingButton), null, propertyChanged: (b, _, n) => ((LoadingButton)b)._button.Command = n as ICommand);

    public static readonly BindableProperty IsLoadingProperty =
        BindableProperty.Create(nameof(IsLoading), typeof(bool), typeof(LoadingButton), false, propertyChanged: (b, _, _) => ((LoadingButton)b).Update());

    public static readonly BindableProperty ButtonStyleProperty =
        BindableProperty.Create(nameof(ButtonStyle), typeof(Style), typeof(LoadingButton), null, propertyChanged: (b, _, n) =>
        {
            if (n is Style style)
            {
                ((LoadingButton)b)._button.Style = style;
            }
        });

    public static readonly BindableProperty SpinnerColorProperty =
        BindableProperty.Create(nameof(SpinnerColor), typeof(Color), typeof(LoadingButton), Colors.White, propertyChanged: (b, _, n) => ((LoadingButton)b)._spinner.Color = (Color)n);

    private readonly Button _button;
    private readonly ActivityIndicator _spinner;

    public LoadingButton()
    {
        _button = new Button();
        _spinner = new ActivityIndicator
        {
            Color = Colors.White,
            WidthRequest = 22,
            HeightRequest = 22,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(16, 0, 0, 0),
            InputTransparent = true,
            IsVisible = false,
        };
        Add(_button);
        Add(_spinner);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Text while loading, e.g. "Signing in…". Defaults to <see cref="Text"/>.</summary>
    public string? LoadingText
    {
        get => (string?)GetValue(LoadingTextProperty);
        set => SetValue(LoadingTextProperty, value);
    }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public bool IsLoading
    {
        get => (bool)GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    public Style? ButtonStyle
    {
        get => (Style?)GetValue(ButtonStyleProperty);
        set => SetValue(ButtonStyleProperty, value);
    }

    /// <summary>White by default; set it when <see cref="ButtonStyle"/> makes the button light.</summary>
    public Color SpinnerColor
    {
        get => (Color)GetValue(SpinnerColorProperty);
        set => SetValue(SpinnerColorProperty, value);
    }

    private void Update()
    {
        var loading = IsLoading;
        _button.Text = loading && !string.IsNullOrEmpty(LoadingText) ? LoadingText : Text;
        _button.IsEnabled = !loading;
        _spinner.IsVisible = loading;
        _spinner.IsRunning = loading;
        SemanticProperties.SetDescription(_button, loading ? $"{_button.Text}, please wait" : _button.Text);
    }
}
