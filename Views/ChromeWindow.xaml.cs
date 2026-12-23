using System.Windows;
using System.Windows.Input;
using Zonix.ViewModels;

namespace Zonix.Views;

/// <summary>The setup steps. It stays on top, so you can read them while you work in Chrome.</summary>
public partial class ChromeWindow : Window
{
    public ChromeWindow(ChromeViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        MaxHeight = SystemParameters.WorkArea.Height; // On a small screen, the steps scroll.
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);

        // Bottom right, away from the Chrome buttons you need, which are at the top.
        var screen = SystemParameters.WorkArea;
        Left = screen.Right - ActualWidth - 16;
        Top = Math.Max(screen.Top, screen.Bottom - ActualHeight - 16);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
            Close();
    }
}
