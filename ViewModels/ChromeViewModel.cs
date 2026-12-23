using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zonix.Browser;
using Zonix.Services;

namespace Zonix.ViewModels;

/// <summary>Helps to add the extension to Chrome and connect it.</summary>
public sealed partial class ChromeViewModel : ObservableObject
{
    private const string CopyFolderLabel = "Copy the folder";
    private const string CopyLabel = "Copy";

    private readonly BrowserLink _link;
    private readonly ChromeBrowser _chrome = new();

    public ChromeViewModel(BrowserLink link, Dispatcher dispatcher)
    {
        _link = link;
        _link.ConnectionChanged += () => dispatcher.InvokeAsync(Refresh);
    }

    /// <summary>Raised when you ask for the setup steps.</summary>
    public event Action? OpenRequested;

    public string ExtensionFolder { get; } = Path.Combine(AppContext.BaseDirectory, "chrome-extension");

    public string ExtensionsPage => ChromeBrowser.ExtensionsPage;

    public string PairingCode => _link.PairingCode;

    public bool IsConnected => _link.IsConnected;

    public string Status =>
        !_link.IsListening ? "Other programs are using the connection Zonix needs. Restart your PC, then start Zonix first."
        : IsConnected ? "Chrome is connected. Tabs that play sound appear as cards."
        : "Chrome isn't connected yet. Follow these steps once.";

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    [ObservableProperty]
    public partial string CopyAddressText { get; private set; } = CopyLabel;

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

    /// <summary>The address is also copied, so you can paste it yourself if the tab stays empty.</summary>
    [RelayCommand]
    private async Task OpenChromeAsync()
    {
        ResetTexts();
        var isCopied = Copy(ChromeBrowser.ExtensionsPage);
        if ((Problem = _chrome.Open("chrome://newtab/")) is not null)
            return;

        if (!await ChromeBrowser.GoToExtensionsPageAsync())
        {
            Problem = isCopied
                ? "In Chrome, open a new tab, press Ctrl+V and then Enter."
                : $"In Chrome, open a new tab and type {ChromeBrowser.ExtensionsPage}";
        }
    }

    [RelayCommand]
    private void CopyAddress()
    {
        ResetTexts();
        if (Copy(ExtensionsPage))
            CopyAddressText = "Copied";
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
    private void Connect() => Problem = _chrome.Open($"chrome-extension://{BrowserLink.ExtensionId}/setup.html#code={PairingCode}");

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
        CopyAddressText = CopyLabel;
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
