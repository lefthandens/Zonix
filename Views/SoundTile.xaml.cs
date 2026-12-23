using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Zonix.Controls;
using Zonix.ViewModels;

namespace Zonix.Views;

/// <summary>One sound button. Drag it onto another one to change the order.</summary>
public partial class SoundTile : UserControl
{
    /// <summary>Farther than usual, so a fast click on a button never turns into a drag.</summary>
    private const double DragDistance = 12;

    private Point? _pressedAt;
    private DragGhost? _ghost;

    public SoundTile() => InitializeComponent();

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        _pressedAt = IsOnSlider(e.OriginalSource) ? null : e.GetPosition(this);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed
            || (e.GetPosition(this) - start).Length < DragDistance)
            return;

        _pressedAt = null;
        Mouse.Capture(null); // Otherwise the button would also count this as a click.
        Drag((Vector)start);
    }

    protected override void OnGiveFeedback(GiveFeedbackEventArgs e)
    {
        base.OnGiveFeedback(e);
        _ghost?.FollowPointer();
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        if (GetDragged(e) is not { } dragged)
            return; // Files are for the page.

        e.Effects = dragged == DataContext ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        if (GetDragged(e) is not { } dragged || DataContext is not SoundTileViewModel target)
            return;

        e.Handled = true;
        target.TakePlaceOf(dragged);
    }

    private static SoundTileViewModel? GetDragged(DragEventArgs e) =>
        e.Data.GetData(typeof(SoundTileViewModel)) as SoundTileViewModel;

    private void Drag(Vector grabbedAt)
    {
        if (DataContext is not SoundTileViewModel tile)
            return;

        _ghost = DragGhost.Show(this, grabbedAt);
        Opacity = 0.35;
        try
        {
            DragDrop.DoDragDrop(this, new DataObject(typeof(SoundTileViewModel), tile), DragDropEffects.Move);
        }
        finally
        {
            Opacity = 1;
            _ghost?.Remove();
            _ghost = null;
        }
    }

    private bool IsOnSlider(object source)
    {
        for (var item = source as DependencyObject; item is Visual && item != this; item = VisualTreeHelper.GetParent(item))
        {
            if (item is RangeBase)
                return true;
        }

        return false;
    }
}
