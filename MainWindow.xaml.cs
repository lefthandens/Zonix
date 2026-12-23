using System.Windows;
using Zonix.ViewModels;

namespace Zonix;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        StateChanged += (_, _) => viewModel.SetWindowVisible(WindowState != WindowState.Minimized);
    }

    /// <summary>In a narrow window, dragging a card to the edge scrolls to the zones you can't see.</summary>
    private void OnDragNearEdge(object sender, DragEventArgs e)
    {
        const double edge = 40;
        const double step = 12;
        var x = e.GetPosition(ZoneScroller).X;
        if (x < edge)
            ZoneScroller.ScrollToHorizontalOffset(ZoneScroller.HorizontalOffset - step);
        else if (x > ZoneScroller.ActualWidth - edge)
            ZoneScroller.ScrollToHorizontalOffset(ZoneScroller.HorizontalOffset + step);
    }
}