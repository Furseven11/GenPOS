namespace UniversalPOS.App.Controls;

/// <summary>
/// A block of one colour whose lower edge bulges down in the middle (the phone sign-in screen: the light top of the
/// screen and the darker top of the card). The sides end at <see cref="EdgeHeight"/>, the middle at the full height.
/// Decoration only: it takes no touches and screen readers skip it.
/// </summary>
public sealed class CurvedBand : GraphicsView, IDrawable
{
    public static readonly BindableProperty ColorProperty =
        BindableProperty.Create(nameof(Color), typeof(Color), typeof(CurvedBand), Colors.Transparent, propertyChanged: (b, _, _) => ((CurvedBand)b).Invalidate());

    public static readonly BindableProperty EdgeHeightProperty =
        BindableProperty.Create(nameof(EdgeHeight), typeof(double), typeof(CurvedBand), 0d, propertyChanged: (b, _, _) => ((CurvedBand)b).Invalidate());

    public CurvedBand()
    {
        InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(this, false);
        Drawable = this;
    }

    public Color Color
    {
        get => (Color)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    public double EdgeHeight
    {
        get => (double)GetValue(EdgeHeightProperty);
        set => SetValue(EdgeHeightProperty, value);
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var edge = (float)EdgeHeight;
        var path = new PathF();
        path.MoveTo(0, 0);
        path.LineTo(dirtyRect.Width, 0);
        path.LineTo(dirtyRect.Width, edge);

        // A quadratic curve reaches halfway to its control point, so this one touches the full height in the middle.
        path.QuadTo(dirtyRect.Width / 2, (2 * dirtyRect.Height) - edge, 0, edge);
        path.Close();
        canvas.Antialias = true;
        canvas.FillColor = Color;
        canvas.FillPath(path);
    }
}
