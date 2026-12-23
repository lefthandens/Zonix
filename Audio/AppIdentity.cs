using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Zonix.Audio;

/// <summary>Who an audio session belongs to.</summary>
public sealed partial record AppIdentity(string Key, string Name, string? IconSource, bool IsSystemSounds)
{
    public static readonly AppIdentity SystemSounds = new("system-sounds", "System Sounds", null, true);

    /// <summary>
    /// Finds the app behind a process ID. It only asks Windows for basic facts (path and package name).
    /// It never opens another process's memory, so anti-cheat software has nothing to object to.
    /// </summary>
    public static AppIdentity FromProcess(uint processId)
    {
        // Many apps show web content through a shared helper program. Use the app that started it.
        for (var depth = 0; depth < 5; depth++)
        {
            using var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (process.IsInvalid)
                break;

            var path = GetPath(process);
            if (path is null)
                break;

            if (IsWebViewHelper(path)
                && GetParentId(process) is { } parentId
                && IsOlderProcess(parentId, process))
            {
                processId = parentId;
                continue;
            }

            return GetPackagedApp(process) ?? FromPath(path);
        }

        return new AppIdentity($"process-{processId}", $"Unknown app ({processId})", null, false);
    }

    private static bool IsWebViewHelper(string path) =>
        Path.GetFileName(path).Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase);

    private static AppIdentity FromPath(string path)
    {
        string? name = null;
        try
        {
            name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Some games protect their files. The file name below is good enough.
        }

        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileNameWithoutExtension(path);

        return new AppIdentity(GetKey(path), name, path, false);
    }

    /// <summary>
    /// Apps like Discord live in a folder named after their version, such as "app-1.0.9032".
    /// Leaving the version out means an update doesn't make Zonix forget the app.
    /// </summary>
    internal static string GetKey(string path) => VersionFolder().Replace(path.ToLowerInvariant(), @"\app-*\");

    [GeneratedRegex(@"\\app-\d[\d.]*\\")]
    private static partial Regex VersionFolder();

    private static AppIdentity? GetPackagedApp(SafeProcessHandle process)
    {
        var length = 512u;
        var buffer = new StringBuilder((int)length);
        if (GetApplicationUserModelId(process, ref length, buffer) != 0)
            return null;

        var appId = buffer.ToString();
        var shellPath = $@"shell:AppsFolder\{appId}";
        return ShellItems.GetDisplayName(shellPath) is { Length: > 0 } name
            ? new AppIdentity(appId.ToLowerInvariant(), name, shellPath, false)
            : null;
    }

    private static string? GetPath(SafeProcessHandle process)
    {
        var length = 32768u;
        var buffer = new StringBuilder((int)length);
        return QueryFullProcessImageName(process, 0, buffer, ref length) ? buffer.ToString() : null;
    }

    private static uint? GetParentId(SafeProcessHandle process)
    {
        var status = NtQueryInformationProcess(
            process, 0, out var info, Marshal.SizeOf<ProcessBasicInformation>(), out _);
        return status == 0 && info.ParentProcessId != 0 ? (uint)info.ParentProcessId : null;
    }

    /// <summary>Windows reuses process IDs, so a "parent" that started later is a different program.</summary>
    private static bool IsOlderProcess(uint candidateId, SafeProcessHandle child)
    {
        using var candidate = OpenProcess(ProcessQueryLimitedInformation, false, candidateId);
        return !candidate.IsInvalid
            && GetProcessTimes(candidate, out var candidateStart, out _, out _, out _)
            && GetProcessTimes(child, out var childStart, out _, out _, out _)
            && candidateStart <= childStart;
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public nint ExitStatus;
        public nint PebBaseAddress;
        public nint AffinityMask;
        public nint BasePriority;
        public nint UniqueProcessId;
        public nint ParentProcessId;
    }

    private sealed class SafeProcessHandle() : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(
        SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(
        SafeProcessHandle process, ref uint length, StringBuilder appId);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(
        SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        SafeProcessHandle process, int infoClass, out ProcessBasicInformation info, int size, out int written);
}
