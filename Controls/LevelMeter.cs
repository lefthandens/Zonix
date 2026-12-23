using System.Windows;
using System.Windows.Media;
using Zonix.Audio;

namespace Zonix.Controls;

/// <summary>Shows how loud the microphone is: a low, a good and a too loud part, each with its own color.</summary>
public sealed class LevelMeter : FrameworkElement
{
    private const double Gap = 3;

    public static readonly DependencyProperty LevelProperty = Register(nameof(Level), 0.0);
    public static readonly DependencyProperty TrackProperty = Register<Brush?>(nameof(Track), null);
    public static readonly DependencyProperty LowProperty = Register<Brush?>(nameof(Low), null);
    public static readonly DependencyProperty NormalProperty = Register<Brush?>(nameof(Normal), null);
    public static readonly DependencyProperty HighProperty = Register<Brush?>(nameof(High), null);

    /// <summary>0.0 to 1.0.</summary>
    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    public Brush? Low { get => (Brush?)GetValue(LowProperty); set => SetValue(LowProperty, value); }

    public Brush? Normal { get => (Brush?)GetValue(NormalProperty); set => SetValue(NormalProperty, value); }

    public Brush? High { get => (Brush?)GetValue(HighProperty); set => SetValue(HighProperty, value); }

    protected override void OnRender(DrawingContext drawing)
    {
        DrawPart(drawing, Low, 0, SoundLevel.NormalStart);
        DrawPart(drawing, Normal, SoundLevel.NormalStart, SoundLevel.HighStart);
        DrawPart(drawing, High, SoundLevel.HighStart, 1);
    }

    private void DrawPart(DrawingContext drawing, Brush? brush, double from, double to)
    {
        var left = from * ActualWidth;
        var width = (to - from) * ActualWidth - (to < 1 ? Gap : 0);
        if (width <= 0)
            return;

        drawing.DrawRoundedRectangle(Track, null, new Rect(left, 0, width, ActualHeight), 3, 3);
        var filled = Math.Clamp((Level - from) / (to - from), 0, 1) * width;
        if (filled > 0)
            drawing.DrawRoundedRectangle(brush, null, new Rect(left, 0, filled, ActualHeight), 3, 3);
    }

    private static DependencyProperty Register<T>(string name, T initial) =>
        DependencyProperty.Register(name, typeof(T), typeof(LevelMeter),
            new FrameworkPropertyMetadata(initial, FrameworkPropertyMetadataOptions.AffectsRender));
}
