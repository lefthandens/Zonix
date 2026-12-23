using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Zonix.ViewModels;

namespace Zonix.Views;

public partial class ProfileBar : UserControl
{
    public ProfileBar() => InitializeComponent();

    private ProfilesViewModel? Profiles => DataContext as ProfilesViewModel;

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (Profiles is { } profiles)
            profiles.IsEditorOpen = true;
    }

    /// <summary>Puts the cursor in the name, selected, so you can type a new one right away.</summary>
    private void OnEditorOpened(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        }, DispatcherPriority.Input);

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Profiles is not { } profiles)
            return;

        profiles.IsEditorOpen = false;
        EditButton.Focus();
        e.Handled = true;
    }
}
