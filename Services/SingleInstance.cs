using System.Runtime.InteropServices;

namespace Zonix.Services;

/// <summary>Makes sure Zonix runs once. Starting it again shows the window that is already there.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly EventWaitHandle _showRequest;
    private readonly RegisteredWaitHandle _waiting;

    private SingleInstance(EventWaitHandle showRequest, Action onShowRequested)
    {
        _showRequest = showRequest;
        _waiting = ThreadPool.RegisterWaitForSingleObject(
            showRequest, (_, _) => onShowRequested(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Returns null when Zonix already runs. That one is then asked to show itself.</summary>
    /// <param name="onShowRequested">Called on a background thread.</param>
    public static SingleInstance? TryStart(string name, Action onShowRequested)
    {
        // "Local" means per Windows sign-in, so two accounts can each run their own Zonix.
        var showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}", out var isFirst);
        if (isFirst)
            return new SingleInstance(showRequest, onShowRequested);

        AllowSetForegroundWindow(-1); // Windows only lets the program you just started hand over the front spot.
        showRequest.Set();
        showRequest.Dispose();
        return null;
    }

    public void Dispose()
    {
        _waiting.Unregister(null);
        _showRequest.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
