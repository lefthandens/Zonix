using Microsoft.Win32;

namespace Zonix.Services;

/// <summary>Starts Zonix when you sign in to Windows. Only for your own account, so it needs no administrator.</summary>
public sealed class StartupService(string? programPath, string windowsKey = @"Software\Microsoft\Windows\CurrentVersion")
{
    /// <summary>Start without showing the window.</summary>
    public const string TrayArgument = "--tray";

    private const string Name = "Zonix";

    private readonly string _runKey = $@"{windowsKey}\Run";

    /// <summary>Where Task Manager and Windows Settings keep their own on/off switch for startup apps.</summary>
    private readonly string _approvedKey = $@"{windowsKey}\Explorer\StartupApproved\Run";

    private string Command => $"\"{programPath}\" {TrayArgument}";

    public bool IsEnabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(_runKey);
            using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey);
            var isOffInTaskManager = approved?.GetValue(Name) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
            return string.Equals(run?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase) && !isOffInTaskManager;
        }
        set
        {
            using var run = Registry.CurrentUser.CreateSubKey(_runKey);
            if (value)
            {
                run.SetValue(Name, Command);
                using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey, writable: true);
                approved?.DeleteValue(Name, throwOnMissingValue: false);
            }
            else
            {
                run.DeleteValue(Name, throwOnMissingValue: false);
            }
        }
    }
}
