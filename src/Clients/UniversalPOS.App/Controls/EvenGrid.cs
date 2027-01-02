using Microsoft.Maui.Layouts;

namespace UniversalPOS.App.Controls;

/// <summary>
/// Cards, tiles or buttons in columns of the same width that reach both edges, as many as fit. Use it in place of a wrapping
/// FlexLayout with a negative margin, which leaves the right side short and cuts off long words on phones.
/// </summary>
public sealed class EvenGrid : Layout
{
    public static readonly BindableProperty MinColumnWidthProperty =
        BindableProperty.Create(nameof(MinColumnWidth), typeof(double), typeof(EvenGrid), 150d, propertyChanged: Redo);

    public static readonly BindableProperty MaxColumnsProperty =
        BindableProperty.Create(nameof(MaxColumns), typeof(int), typeof(EvenGrid), 6, propertyChanged: Redo);

    public static readonly BindableProperty GapProperty =
        BindableProperty.Create(nameof(Gap), typeof(double), typeof(EvenGrid), 8d, propertyChanged: Redo);

    public static readonly BindableProperty FillLastRowProperty =
        BindableProperty.Create(nameof(FillLastRow), typeof(bool), typeof(EvenGrid), true, propertyChanged: Redo);

    public static readonly BindableProperty LeadAloneProperty =
        BindableProperty.Create(nameof(LeadAlone), typeof(bool), typeof(EvenGrid), false, propertyChanged: Redo);

    /// <summary>A column is never narrower than this while there is more than one.</summary>
    public double MinColumnWidth
    {
        get => (double)GetValue(MinColumnWidthProperty);
        set => SetValue(MinColumnWidthProperty, value);
    }

    public int MaxColumns
    {
        get => (int)GetValue(MaxColumnsProperty);
        set => SetValue(MaxColumnsProperty, value);
    }

    /// <summary>The space between columns and between rows.</summary>
    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    /// <summary>A last row with fewer items shares the whole width; otherwise its items keep the width of the others.</summary>
    public bool FillLastRow
    {
        get => (bool)GetValue(FillLastRowProperty);
        set => SetValue(FillLastRowProperty, value);
    }

    /// <summary>The main action first: when all of them don't fit in one row, it has the first row to itself.</summary>
    public bool LeadAlone
    {
        get => (bool)GetValue(LeadAloneProperty);
        set => SetValue(LeadAloneProperty, value);
    }

    protected override ILayoutManager CreateLayoutManager() => new Manager(this);

    private static void Redo(BindableObject bindable, object oldValue, object newValue) => ((EvenGrid)bindable).InvalidateMeasure();

    private sealed class Manager(EvenGrid grid) : ILayoutManager
    {
        public Size Measure(double widthConstraint, double heightConstraint)
        {
            var padding = grid.Padding;
            var views = Shown();
            var width = double.IsInfinity(widthConstraint)
                ? Math.Min(views.Count, grid.MaxColumns) * (grid.MinColumnWidth + grid.Gap) - grid.Gap
                : widthConstraint - padding.HorizontalThickness;
            width = Math.Max(0, width);
            var rows = Split(views, width).Select(r => r.Views.Max(v => v.Measure(r.Width, double.PositiveInfinity).Height)).ToList();
            var height = rows.Sum() + Math.Max(0, rows.Count - 1) * grid.Gap;
            return new Size(width + padding.HorizontalThickness, height + padding.VerticalThickness);
        }

        public Size ArrangeChildren(Rect bounds)
        {
            var padding = grid.Padding;
            var views = Shown();
            var top = bounds.Y + padding.Top;
            var left = bounds.X + padding.Left;
            var width = Math.Max(0, bounds.Width - padding.HorizontalThickness);
            foreach (var row in Split(views, width))
            {
                var height = row.Views.Max(v => v.DesiredSize.Height);
                for (var i = 0; i < row.Views.Count; i++)
                {
                    row.Views[i].Arrange(new Rect(left + i * (row.Width + grid.Gap), top, row.Width, height));
                }

                top += height + grid.Gap;
            }

            return bounds.Size;
        }

        private List<IView> Shown() => [.. grid.Children.Where(v => v.Visibility != Visibility.Collapsed)];

        private IEnumerable<(List<IView> Views, double Width)> Split(List<IView> views, double width)
        {
            var columns = Math.Clamp((int)((width + grid.Gap) / (grid.MinColumnWidth + grid.Gap)), 1, Math.Max(1, grid.MaxColumns));
            if (views.Count > columns && grid.LeadAlone)
            {
                yield return ([views[0]], width);
                views = views[1..];
            }

            if (views.Count > columns)
            {
                // Even rows: four cards where three fit become two and two, not three and one.
                var rows = (views.Count + columns - 1) / columns;
                columns = (views.Count + rows - 1) / rows;
            }

            foreach (var row in views.Chunk(columns))
            {
                var share = grid.FillLastRow ? row.Length : columns;
                yield return ([.. row], (width - (share - 1) * grid.Gap) / share);
            }
        }
    }
}
