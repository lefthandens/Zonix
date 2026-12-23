using System.Windows;
using System.Windows.Media;

namespace Zonix.Controls;

/// <summary>The color of the zone something is in. Set once on the zone; everything inside inherits it.</summary>
public static class Accent
{
    public static readonly DependencyProperty BrushProperty =
        DependencyProperty.RegisterAttached("Brush", typeof(Brush), typeof(Accent),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static Brush? GetBrush(DependencyObject target) => (Brush?)target.GetValue(BrushProperty);

    public static void SetBrush(DependencyObject target, Brush? value) => target.SetValue(BrushProperty, value);
}