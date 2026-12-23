using System.Windows;
using System.Windows.Controls;

namespace Zonix.Controls;

/// <summary>Shares the window's width equally between the zones. Below a minimum width, the window scrolls sideways.</summary>
public sealed class ZoneColumnsPanel : Panel
{
    private const double MinColumn = 280;
    private const double MaxColumn = 520;
    private const double Gap = 16;

    public static readonly DependencyProperty ViewportWidthProperty =
        DependencyProperty.Register(nameof(ViewportWidth), typeof(double), typeof(ZoneColumnsPanel),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>The visible width of the scroll area around this panel.</summary>
    public double ViewportWidth { get => (double)GetValue(ViewportWidthProperty); set => SetValue(ViewportWidthProperty, value); }

    private double ColumnWidth => InternalChildren.Count == 0
        ? 0
        : Math.Clamp((ViewportWidth - Gap * (InternalChildren.Count - 1)) / InternalChildren.Count, MinColumn, MaxColumn);

    protected override Size MeasureOverride(Size available)
    {
        var column = ColumnWidth;
        var height = 0.0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(column, available.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        var count = InternalChildren.Count;
        return new Size(
            count == 0 ? 0 : count * column + (count - 1) * Gap,
            double.IsInfinity(available.Height) ? height : available.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var column = ColumnWidth;
        var x = 0.0;
        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(new Rect(x, 0, column, final.Height));
            x += column + Gap;
        }

        return final;
    }
}