using System.Windows;
using System.Windows.Controls;
using Zonix.ViewModels;

namespace Zonix.Views;

public partial class ZoneColumn : UserControl
{
    public ZoneColumn() => InitializeComponent();

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        var canDrop = GetDroppable(e) is not null;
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
    }

    /// <summary>The dragged app, or null when dropping it here would change nothing.</summary>
    private CardViewModel? GetDroppable(DragEventArgs e) =>
        e.Data.GetData(typeof(CardViewModel)) is CardViewModel app
        && DataContext is ZoneViewModel zone
        && app.ZoneDeviceId != zone.DeviceId
            ? app
            : null;

    private void ShowOutline(bool show) =>
        DropOutline.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
}