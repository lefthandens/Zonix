using System.Windows;
using Zonix.ViewModels;

namespace Zonix;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private WindowState _stateBeforeMinimize;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        StateChanged += (_, _) => OnStateChanged();
        IsVisibleChanged += (_, _) => UpdateMeters();
    }

    /// <summary>Raised when the window went to the tray.</summary>
    public event Action? HiddenInTray;

    /// <summary>Shows the window in front, wherever it was.</summary>
    public void Open()
    {
        Show(); // First, because a hidden window ignores the next step.
        if (WindowState == WindowState.Minimized)
            WindowState = _stateBeforeMinimize;
        Activate();
    }

    private void OnStateChanged()
    {
        if (WindowState != WindowState.Minimized)
        {
            _stateBeforeMinimize = WindowState;
        }
        else if (_viewModel.Options.MinimizeToTray)
        {
            Hide();
            HiddenInTray?.Invoke();
        }

        UpdateMeters();
    }

    private void UpdateMeters() => _viewModel.SetWindowVisible(IsVisible && WindowState != WindowState.Minimized);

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