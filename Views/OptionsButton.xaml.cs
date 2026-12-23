using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Zonix.Controls;
using Zonix.ViewModels;

namespace Zonix.Views;

public partial class OptionsButton : UserControl
{
    public OptionsButton() => InitializeComponent();

    private OptionsViewModel? Options => DataContext as OptionsViewModel;

    private void OnPanelOpened(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() => StartupBox.Focus(), DispatcherPriority.Input);

    private void OnFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (Options is { } options)
            options.IsRecording = Keyboard.FocusedElement is HotkeyBox;
    }

    private void OnPanelKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Options is not { } options)
            return;

        options.IsOpen = false;
        OpenButton.Focus();
        e.Handled = true;
    }
}
