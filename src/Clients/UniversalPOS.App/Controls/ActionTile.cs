using System.Windows.Input;

namespace UniversalPOS.App.Controls;

/// <summary>A small picture with one or two words under it that does one thing, such as "Count" above the stock list.</summary>
public sealed class ActionTile : VerticalStackLayout
{
    public static readonly BindableProperty CommandProperty = BindableProperty.Create(nameof(Command), typeof(ICommand), typeof(ActionTile));

    private readonly AppIcon _icon = new() { Look = IconLook.Tile, Size = 40, HorizontalOptions = LayoutOptions.Center };
    private readonly Label _text = new()
    {
        FontFamily = "InterSemiBold",
        FontSize = 12,
        HorizontalTextAlignment = TextAlignment.Center,
        LineBreakMode = LineBreakMode.TailTruncation,
        MaxLines = 1,
    };

    public ActionTile()
    {
        Spacing = 4;
        Padding = new Thickness(0, 6);
        BackgroundColor = Colors.Transparent;
        Children.Add(_icon);
        Children.Add(_text);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (Command?.CanExecute(null) == true)
            {
                Command.Execute(null);
            }
        };
        GestureRecognizers.Add(tap);
    }

    public string Icon
    {
        get => _icon.Name ?? string.Empty;
        set => _icon.Name = value;
    }

    public string Text
    {
        get => _text.Text;
        set => _text.Text = value;
    }

    /// <summary>The whole action in words, for the screen reader.</summary>
    public string Says
    {
        get => SemanticProperties.GetDescription(this);
        set => SemanticProperties.SetDescription(this, value);
    }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }
}
