using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Zonix.ViewModels;

namespace Zonix.Views;

public partial class ChromeButton : UserControl
{
    public ChromeButton() => InitializeComponent();

    private void OnPanelOpened(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() => FolderButton.Focus(), DispatcherPriority.Input);

    private void OnPanelKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not ChromeViewModel chrome)
            return;

        chrome.IsOpen = false;
        OpenButton.Focus();
        e.Handled = true;
    }
}
