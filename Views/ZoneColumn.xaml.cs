using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Zonix.Controls;
using Zonix.ViewModels;

namespace Zonix.Views;

public partial class ZoneColumn : UserControl
{
    private Point? _pressedAt;
    private DragGhost? _ghost;

    public ZoneColumn() => InitializeComponent();

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        _pressedAt = Header.IsMouseOver ? e.GetPosition(this) : null;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (e.LeftButton != MouseButtonState.Pressed)
            _pressedAt = null;
        if (_pressedAt is not { } start)
            return;

        var moved = e.GetPosition(this) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _pressedAt = null;
        Drag((Vector)start);
    }

    protected override void OnGiveFeedback(GiveFeedbackEventArgs e)
    {
        base.OnGiveFeedback(e);
        _ghost?.FollowPointer(); // Also raised for a card inside this zone. That one has its own picture.
    }

    private void Drag(Vector grabbedAt)
    {
        if (DataContext is not ZoneViewModel zone)
            return;

        _ghost = DragGhost.Show(this, grabbedAt);
        Opacity = 0.35;
        try
        {
            DragDrop.DoDragDrop(this, new DataObject(typeof(ZoneViewModel), zone), DragDropEffects.Move);
        }
        finally
        {
            Opacity = 1;
            _ghost?.Remove();
            _ghost = null;
        }
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        var canDrop = GetDroppable(e) is not null || GetDroppableZone(e) is not null;
        e.Effects = canDrop ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        ShowOutline(canDrop);
    }

    protected override void OnDragLeave(DragEventArgs e)
    {
        base.OnDragLeave(e);

        // This is also raised when moving between items inside the zone.
        if (!new Rect(RenderSize).Contains(e.GetPosition(this)))
            ShowOutline(false);
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        ShowOutline(false);
        e.Handled = true;
        if (GetDroppable(e) is { } app && DataContext is ZoneViewModel zone)
            app.MoveTo(zone.DeviceId);
        else if (GetDroppableZone(e) is { } dragged && DataContext is ZoneViewModel target)
            target.MakeRoomFor(dragged);
    }

    /// <summary>The dragged app, or null when dropping it here would change nothing.</summary>
    private CardViewModel? GetDroppable(DragEventArgs e) =>
        e.Data.GetData(typeof(CardViewModel)) is CardViewModel app
        && DataContext is ZoneViewModel zone
        && app.ZoneDeviceId != zone.DeviceId
            ? app
            : null;

    /// <summary>The dragged zone, or null when it is this one.</summary>
    private ZoneViewModel? GetDroppableZone(DragEventArgs e) =>
        e.Data.GetData(typeof(ZoneViewModel)) is ZoneViewModel zone && zone != DataContext ? zone : null;

    private void ShowOutline(bool show) =>
        DropOutline.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
}