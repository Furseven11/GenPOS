namespace UniversalPOS.App.Controls;

/// <summary>
/// A block of one colour with one edge that bulges out in the middle (the sign-in and lock screens): the lower edge, or
/// the right edge when <see cref="Sideways"/>. The ends of that edge are at <see cref="EdgeSize"/>, its middle at the full size.
/// Decoration only: it takes no touches and screen readers skip it.
/// </summary>
public sealed class CurvedBand : GraphicsView, IDrawable
{
    public static readonly BindableProperty ColorProperty =
        BindableProperty.Create(nameof(Color), typeof(Color), typeof(CurvedBand), Colors.Transparent, propertyChanged: (b, _, _) => ((CurvedBand)b).Invalidate());

    public static readonly BindableProperty EdgeSizeProperty =
        BindableProperty.Create(nameof(EdgeSize), typeof(double), typeof(CurvedBand), 0d, propertyChanged: (b, _, _) => ((CurvedBand)b).Invalidate());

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

    public double EdgeSize
    {
        get => (double)GetValue(EdgeSizeProperty);
        set => SetValue(EdgeSizeProperty, value);
    }

    /// <summary>True: the right edge is the curved one.</summary>
    public bool Sideways { get; init; }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var (width, height, edge) = (dirtyRect.Width, dirtyRect.Height, (float)EdgeSize);
        var path = new PathF();
        path.MoveTo(0, 0);

        // A quadratic curve reaches halfway to its control point, so these touch the full size in the middle.
        if (Sideways)
        {
            path.LineTo(edge, 0);
            path.QuadTo((2 * width) - edge, height / 2, edge, height);
            path.LineTo(0, height);
        }
        else
        {
            path.LineTo(width, 0);
            path.LineTo(width, edge);
            path.QuadTo(width / 2, (2 * height) - edge, 0, edge);
        }

        path.Close();
        canvas.Antialias = true;
        canvas.FillColor = Color;
        canvas.FillPath(path);
    }
}
