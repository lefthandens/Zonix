using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Zonix.Controls;
using Zonix.ViewModels;

namespace Zonix.Views;

public partial class SoundDeckPage : UserControl
{
    /// <summary>Below this width there is no room for the board and the editor side by side.</summary>
    private const double SideBySideWidth = 620;
    private const double EditorWidth = 300;

    public SoundDeckPage()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ArrangeEditor();
    }

    private SoundDeckViewModel? Deck => DataContext as SoundDeckViewModel;

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override async void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        e.Handled = true;
        if (Deck is { } deck && e.Data.GetData(DataFormats.FileDrop) is string[] files)
            await deck.ImportAsync(files);
    }

    private void OnEditorVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => ArrangeEditor();

    /// <summary>In a narrow window, the editor takes the place of the board until you are done.</summary>
    private void ArrangeEditor()
    {
        var isAlone = Deck?.IsEditorOpen == true && ActualWidth < SideBySideWidth;
        Board.Visibility = isAlone ? Visibility.Collapsed : Visibility.Visible;
        Editor.Width = isAlone ? Math.Max(0, ActualWidth) : EditorWidth;
    }

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        Deck?.CloseEditorCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>While you press a new shortcut, the old ones must not react.</summary>
    private void OnFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (Deck is { } deck)
            deck.IsRecording = Keyboard.FocusedElement is HotkeyBox;
    }

    /// <summary>Enter saves the name without leaving the box.</summary>
    private void OnNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox box)
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }
}
