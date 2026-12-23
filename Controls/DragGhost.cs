using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Zonix.Controls;

/// <summary>A picture of the card that follows the pointer while you drag it.</summary>
public sealed class DragGhost : Adorner
{
    private readonly ImageSource _picture;
    private readonly Size _size;
    private readonly Vector _grabOffset;
    private Point _pointer;

    private DragGhost(UIElement surface, FrameworkElement card, Vector grabOffset) : base(surface)
    {
        IsHitTestVisible = false;
        _grabOffset = grabOffset;
        _size = card.RenderSize;
        _picture = TakePicture(card);
        FollowPointer();
    }

    public static DragGhost? Show(FrameworkElement card, Vector grabOffset)
    {
        if (Window.GetWindow(card)?.Content is not UIElement surface || AdornerLayer.GetAdornerLayer(surface) is not { } layer)
            return null;

        var ghost = new DragGhost(surface, card, grabOffset);
        layer.Add(ghost);
        return ghost;
    }

    /// <summary>During a drag, WPF stops reporting normal mouse moves, so ask Windows where the pointer is.</summary>
    public void FollowPointer()
    {
        if (!GetCursorPos(out var point) || PresentationSource.FromVisual(AdornedElement) is null)
            return;

        _pointer = AdornedElement.PointFromScreen(new Point(point.X, point.Y));
        InvalidateVisual();
    }

    public void Remove() => (Parent as AdornerLayer ?? AdornerLayer.GetAdornerLayer(AdornedElement))?.Remove(this);

    protected override void OnRender(DrawingContext drawing)
    {
        drawing.PushOpacity(0.95);
        drawing.DrawImage(_picture, new Rect(_pointer - _grabOffset, _size));
    }

    private static ImageSource TakePicture(FrameworkElement card)
    {
        var dpi = VisualTreeHelper.GetDpi(card);
        var picture = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(card.ActualWidth * dpi.DpiScaleX)),
            Math.Max(1, (int)Math.Ceiling(card.ActualHeight * dpi.DpiScaleY)),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);

        // Draw through a brush, so the card's position inside its column does not matter.
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
            drawing.DrawRectangle(new VisualBrush(card)
            {
                // Copy exactly the card's own area, without stretching it.
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(card.RenderSize),
            }, null, new Rect(card.RenderSize));
        picture.Render(visual);
        picture.Freeze();
        return picture;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out ScreenPoint point);
}