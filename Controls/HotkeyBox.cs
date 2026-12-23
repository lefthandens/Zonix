using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Zonix.Hotkeys;

namespace Zonix.Controls;

/// <summary>Click it and press a key combination. Delete clears it.</summary>
public sealed class HotkeyBox : TextBox
{
    public static readonly DependencyProperty HotkeyProperty = DependencyProperty.Register(
        nameof(Hotkey), typeof(Hotkey), typeof(HotkeyBox),
        new FrameworkPropertyMetadata(null, (d, _) => ((HotkeyBox)d).ShowText()));

    public static readonly DependencyProperty PressedCommandProperty = DependencyProperty.Register(
        nameof(PressedCommand), typeof(ICommand), typeof(HotkeyBox));

    public HotkeyBox()
    {
        SetResourceReference(StyleProperty, typeof(TextBox));
        IsReadOnly = true;
        IsUndoEnabled = false;
        ContextMenu = null;
        ShowText();
    }

    /// <summary>The current combination, or null.</summary>
    public Hotkey? Hotkey
    {
        get => (Hotkey?)GetValue(HotkeyProperty);
        set => SetValue(HotkeyProperty, value);
    }

    /// <summary>Gets the pressed combination, or null to clear it.</summary>
    public ICommand? PressedCommand
    {
        get => (ICommand?)GetValue(PressedCommandProperty);
        set => SetValue(PressedCommandProperty, value);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        ShowText();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        ShowText();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key; // Combinations with Alt arrive in a different place.
        var modifiers = Keyboard.Modifiers;

        // Moving on and closing must keep working.
        if (key is Key.Escape || (key is Key.Tab && (modifiers & ~ModifierKeys.Shift) == 0))
        {
            base.OnPreviewKeyDown(e);
            return;
        }

        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.ImeProcessed or Key.DeadCharProcessed)
            return; // The rest of the combination is still coming.

        PressedCommand?.Execute(key is Key.Delete or Key.Back && modifiers == ModifierKeys.None ? null : new Hotkey(modifiers, key));
    }

    private void ShowText() => Text = Hotkey?.ToString() ?? (IsKeyboardFocused ? "Press the keys" : "None");
}
