using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Zonix.Controls;
using Zonix.ViewModels;

namespace Zonix.Views;

public partial class AppCard : UserControl
{
    private Point? _pressedAt;
    private DragGhost? _ghost;

    public AppCard()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private CardViewModel? App => DataContext as CardViewModel;

    /// <summary>A new card settles into place, so you can see where a moved app landed.</summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (App?.TakeFocusRequest() == true)
            DeviceList.Focus();

        if (!SystemParameters.ClientAreaAnimation) // "Animation effects" is off in Windows.
            return;

        var duration = TimeSpan.FromMilliseconds(180);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { FillBehavior = FillBehavior.Stop });
        Scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease });
        Scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease });
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        _pressedAt = App?.CanMove == true && IsPlainCardArea(e.OriginalSource) ? e.GetPosition(this) : null;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed)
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
        _ghost?.FollowPointer();
    }

    private void Drag(Vector grabbedAt)
    {
        _ghost = DragGhost.Show(this, grabbedAt);
        Opacity = 0.35;
        try
        {
            DragDrop.DoDragDrop(this, new DataObject(typeof(CardViewModel), App!), DragDropEffects.Move);
        }
        finally
        {
            Opacity = 1;
            _ghost?.Remove();
            _ghost = null;
        }
    }

    /// <summary>Dragging must not start from the slider, the mute button or the device list.</summary>
    private bool IsPlainCardArea(object source)
    {
        for (var item = source as DependencyObject; item is not null; item = GetParent(item))
        {
            if (item == this)
                return true;
            if (item is RangeBase or ButtonBase or ComboBox)
                return false;
        }

        return false; // Something in the open device list, which is its own small window.
    }

    private static DependencyObject? GetParent(DependencyObject item) =>
        item is Visual ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item);
}