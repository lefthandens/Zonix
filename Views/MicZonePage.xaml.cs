using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Zonix.Controls;
using Zonix.ViewModels;

namespace Zonix.Views;

public partial class MicZonePage : UserControl
{
    public MicZonePage() => InitializeComponent();

    /// <summary>While you press a new talk key, shortcuts must not react.</summary>
    private void OnFocusChanged(object sender, KeyboardFocusChangedEventArgs e) =>
        SetRecording(Keyboard.FocusedElement is HotkeyBox);

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
            SetRecording(false);
    }

    private void SetRecording(bool isRecording)
    {
        if (DataContext is MicZoneViewModel page)
            page.IsRecording = isRecording;
    }}
