using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Microsoft.Win32;

namespace Zonix.Services;

/// <summary>Opens pages in Google Chrome.</summary>
/// <param name="profileFolder">Only for tests: a separate Chrome profile.</param>
public sealed class ChromeBrowser(string? profileFolder = null)
{
    public const string ExtensionsPage = "chrome://extensions/";

    private static readonly TimeSpan WaitForTab = TimeSpan.FromSeconds(20);

    /// <summary>Opens a new tab. Returns what went wrong, or null.</summary>
    public string? Open(string address)
    {
        if (FindProgram() is not { } program)
            return "Google Chrome was not found on this PC. Install it first, then try again.";

        try
        {
            var start = new ProcessStartInfo(program);
            if (profileFolder is not null)
                start.ArgumentList.Add($"--user-data-dir={profileFolder}");
            start.ArgumentList.Add(address);
            Process.Start(start)?.Dispose();
            return null;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Could not open Chrome: {ex}");
            return "Chrome did not open. Open it yourself, then try again.";
        }
    }

    /// <summary>
    /// Goes to the extensions page in the new, empty tab that is in front. Chrome shows an empty tab when a program
    /// asks for this page, so this fills in the address and presses Enter, like you would.
    /// Returns false when no empty tab came to the front. Then nothing was typed.
    /// </summary>
    /// <param name="testProcessId">Only for tests: look at the windows of this Chrome alone.</param>
    public static Task<bool> GoToExtensionsPageAsync(int? testProcessId = null) => Task.Run(async () =>
    {
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < WaitForTab)
        {
            await Task.Delay(200).ConfigureAwait(false);
            try
            {
                if (FindEmptyAddressBar() is not { } bar)
                {
                    // Chrome had time to open its tab, but stayed behind or minimized.
                    if (waited.Elapsed > TimeSpan.FromSeconds(1))
                        BringChromeToFront(testProcessId);
                    continue;
                }

                bar.SetValue(ExtensionsPage);
                await Task.Delay(100).ConfigureAwait(false);

                // Look again right before Enter, in case you switched to another window.
                if (GetFocusedAddressBar() is not { } current || current.Current.Value != ExtensionsPage)
                    return false;

                System.Windows.Forms.SendKeys.SendWait("{ENTER}");
                return true;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or TimeoutException)
            {
                // The window changed while we looked at it. Try again.
            }
        }

        return false;
    });

    /// <summary>Only while Zonix itself is in front. If you went to another window, leave you alone.</summary>
    private static void BringChromeToFront(int? testProcessId)
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var front);
        if (front != Environment.ProcessId)
            return;

        // From front to back, so the window you used last comes first. That is where Chrome puts the new tab.
        nint found = 0;
        EnumWindows((window, _) =>
        {
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            if (!IsWindowVisible(window) || GetWindowTextLength(window) == 0 || name.ToString() != "Chrome_WidgetWin_1")
                return true;

            // Other programs are built with parts of Chrome and use the same window name.
            GetWindowThreadProcessId(window, out var owner);
            using var process = Process.GetProcessById((int)owner);
            if (!process.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase) || (testProcessId ?? process.Id) != process.Id)
                return true;

            found = window;
            return false;
        }, 0);

        if (found == 0)
            return;
        if (IsIconic(found))
            ShowWindow(found, 9); // Restore.
        SetForegroundWindow(found);
    }

    private static ValuePattern? FindEmptyAddressBar() =>
        GetFocusedAddressBar() is { } bar && bar.Current.Value.Length == 0 ? bar : null;

    /// <summary>Chrome's address bar when it has the keyboard, otherwise null.</summary>
    private static ValuePattern? GetFocusedAddressBar()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var processId);
        using (var process = Process.GetProcessById((int)processId))
        {
            if (!process.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase))
                return null;
        }

        var focused = AutomationElement.FocusedElement;
        if (focused.Current.ProcessId != processId || focused.Current.ControlType != ControlType.Edit)
            return null;

        // A text box inside a web page is not the address bar.
        for (var parent = focused; parent is not null; parent = TreeWalker.ControlViewWalker.GetParent(parent))
        {
            if (parent.Current.ControlType == ControlType.Document)
                return null;
        }

        return focused.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ? (ValuePattern)pattern : null;
    }

    private static string? FindProgram()
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe";
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var entry = root.OpenSubKey(key);
            if (entry?.GetValue(null) is string path && File.Exists(path))
                return path;
        }

        return null;
    }

    private delegate bool WindowCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, nint parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int size);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}
