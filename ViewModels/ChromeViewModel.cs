using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zonix.Browser;

namespace Zonix.ViewModels;

/// <summary>The "Chrome tabs" panel: how to install the extension, the pairing code and the connection.</summary>
public sealed partial class ChromeViewModel : ObservableObject
{
    private readonly BrowserLink _link;

    public ChromeViewModel(BrowserLink link, Dispatcher dispatcher)
    {
        _link = link;
        _link.ConnectionChanged += () => dispatcher.InvokeAsync(Refresh);
    }

    public string ExtensionFolder { get; } = Path.Combine(AppContext.BaseDirectory, "chrome-extension");

    public string PairingCode => _link.PairingCode;

    public bool IsConnected => _link.IsConnected;

    public string Status =>
        !_link.IsListening ? "Other programs are using the connection Zonix needs. Restart your PC, then start Zonix first."
        : IsConnected ? "Chrome is connected. Tabs that play sound appear as cards."
        : "Chrome isn't connected yet.";

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string CopyText { get; private set; } = "Copy";

    partial void OnIsOpenChanged(bool value)
    {
        CopyText = "Copy";
        Refresh();
    }

    [RelayCommand]
    private void Open() => IsOpen = true;

    [RelayCommand]
    private void CopyCode()
    {
        try
        {
            Clipboard.SetText(PairingCode);
            CopyText = "Copied";
        }
        catch (ExternalException)
        {
            CopyText = "Try again"; // Another program was using the clipboard.
        }
    }

    [RelayCommand]
    private void ReplaceCode()
    {
        _link.ReplacePairingCode();
        CopyText = "Copy";
        Refresh();
    }

    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{ExtensionFolder}\""))?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Could not open the extension folder: {ex}");
        }
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(PairingCode));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(Status));
    }
}
