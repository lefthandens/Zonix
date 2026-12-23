using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Zonix.Browser;

namespace Zonix.ViewModels;

/// <summary>Helps to add the extension to Chrome and connect it.</summary>
public sealed partial class ChromeViewModel : ObservableObject
{
    private const string CopyFolderLabel = "Copy the folder";
    private const string CopyLabel = "Copy";

    private readonly BrowserLink _link;

    public ChromeViewModel(BrowserLink link, Dispatcher dispatcher)
    {
        _link = link;
        _link.ConnectionChanged += () => dispatcher.InvokeAsync(Refresh);
    }

    /// <summary>Raised when you ask for the setup steps.</summary>
    public event Action? OpenRequested;

    public string ExtensionFolder { get; } = Path.Combine(AppContext.BaseDirectory, "chrome-extension");

    public string PairingCode => _link.PairingCode;

    public bool IsConnected => _link.IsConnected;

    public string Status =>
        !_link.IsListening ? "Other programs are using the connection Zonix needs. Restart your PC, then start Zonix first."
        : IsConnected ? "Chrome is connected. Tabs that play sound appear as cards."
        : "Chrome isn't connected yet. Follow these steps once.";

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    [ObservableProperty]
    public partial string CopyFolderText { get; private set; } = CopyFolderLabel;

    [ObservableProperty]
    public partial string CopyCodeText { get; private set; } = CopyLabel;

    [RelayCommand]
    private void Open()
    {
        ResetTexts();
        Problem = null;
        Refresh();
        OpenRequested?.Invoke();
    }

    /// <summary>Chrome doesn't let other programs open its extensions page. So copy the address and open an empty tab.</summary>
    [RelayCommand]
    private void OpenChrome()
    {
        ResetTexts();
        if (Copy("chrome://extensions"))
            StartChrome("chrome://newtab");
    }

    [RelayCommand]
    private void CopyFolder()
    {
        ResetTexts();
        if (Copy(ExtensionFolder))
            CopyFolderText = "Copied";
    }

    /// <summary>The code is behind the #, which Chrome never sends to any website.</summary>
    [RelayCommand]
    private void Connect() => StartChrome($"chrome-extension://{BrowserLink.ExtensionId}/setup.html#code={PairingCode}");

    [RelayCommand]
    private void CopyCode()
    {
        ResetTexts();
        if (Copy(PairingCode))
            CopyCodeText = "Copied";
    }

    [RelayCommand]
    private void ReplaceCode()
    {
        _link.ReplacePairingCode();
        ResetTexts();
        Refresh();
    }

    private void StartChrome(string address)
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe";
        var program = (Registry.CurrentUser.OpenSubKey(key) ?? Registry.LocalMachine.OpenSubKey(key))?.GetValue(null) as string;
        if (program is null || !File.Exists(program))
        {
            Problem = "Google Chrome was not found on this PC. Install it first, then try again.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(program, address))?.Dispose();
            Problem = null;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Could not open Chrome: {ex}");
            Problem = "Chrome did not open. Open it yourself, then try again.";
        }
    }

    private bool Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
            Problem = null;
            return true;
        }
        catch (ExternalException)
        {
            Problem = "Another program was using the clipboard. Click the button again.";
            return false;
        }
    }

    /// <summary>Only the newest thing is still on the clipboard.</summary>
    private void ResetTexts()
    {
        CopyFolderText = CopyFolderLabel;
        CopyCodeText = CopyLabel;
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(PairingCode));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(Status));
    }
}
