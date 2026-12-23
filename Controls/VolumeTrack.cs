using System.Windows;
using System.Windows.Media;

namespace Zonix.Controls;

/// <summary>
/// Draws the volume bar with the live sound level inside it. The level is measured after volume,
/// so it can reach the handle but never pass it.
/// </summary>
public sealed class VolumeTrack : FrameworkElement
{
    private const double BarHeight = 6;

    public static readonly DependencyProperty VolumeProperty = Register(nameof(Volume), 0.0);
    public static readonly DependencyProperty LevelProperty = Register(nameof(Level), 0.0);
    public static readonly DependencyProperty InsetProperty = Register(nameof(Inset), 0.0);
    public static readonly DependencyProperty FillProperty = Register<Brush?>(nameof(Fill), null);
    public static readonly DependencyProperty TrackProperty = Register<Brush?>(nameof(Track), null);

    /// <summary>0 to 100.</summary>
    public double Volume { get => (double)GetValue(VolumeProperty); set => SetValue(VolumeProperty, value); }

    /// <summary>0.0 to 1.0.</summary>
    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

    /// <summary>Half the handle's width, so the bar lines up with the handle's center.</summary>
    public double Inset { get => (double)GetValue(InsetProperty); set => SetValue(InsetProperty, value); }

    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    protected override void OnRender(DrawingContext drawing)
    {
        var length = Math.Max(0, ActualWidth - 2 * Inset);
        var volume = Math.Clamp(Volume / 100, 0, 1);

        DrawBar(drawing, Track, length);
        drawing.PushOpacity(0.4);
        DrawBar(drawing, Fill, length * volume);
        drawing.Pop();
        DrawBar(drawing, Fill, length * Math.Clamp(Level, 0, volume));
    }

    private void DrawBar(DrawingContext drawing, Brush? brush, double length)
    {
        if (length > 0)
            drawing.DrawRoundedRectangle(brush, null, new Rect(Inset, (ActualHeight - BarHeight) / 2, length, BarHeight), 3, 3);
    }

    private static DependencyProperty Register<T>(string name, T initial) =>
        DependencyProperty.Register(name, typeof(T), typeof(VolumeTrack),
            new FrameworkPropertyMetadata(initial, FrameworkPropertyMetadataOptions.AffectsRender));
}

/// <summary>A normal slider that also knows the live sound level.</summary>
public sealed class VolumeSlider : System.Windows.Controls.Slider
{
    public static readonly DependencyProperty LevelProperty =
        DependencyProperty.Register(nameof(Level), typeof(double), typeof(VolumeSlider));

    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
}