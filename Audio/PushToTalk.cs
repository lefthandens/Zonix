using System.Diagnostics;
using System.Runtime.InteropServices;
using Zonix.Services;

namespace Zonix.Audio;

public enum TalkMode
{
    Off,

    /// <summary>The microphone is on while you hold the key.</summary>
    Hold,

    /// <summary>Each press turns the microphone on or off.</summary>
    Toggle,
}

/// <summary>
/// Keeps a microphone muted in Windows until you press the talk key. It only looks at that one key,
/// and the key keeps working in your game. Whatever Zonix muted is remembered in the settings,
/// so the microphone gets its own state back, even after a crash or after it was unplugged.
/// </summary>
public sealed class PushToTalk : IDisposable
{
    private static readonly TimeSpan LookInterval = TimeSpan.FromMilliseconds(10);

    /// <summary>People let go of the key a little early. This keeps the end of the last word.</summary>
    private static readonly TimeSpan ReleaseDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>Another app may change the mute, so say it again now and then.</summary>
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromSeconds(1);

    private readonly IMicrophoneService _microphones;
    private readonly SettingsStore _settings;
    private readonly Func<int, bool> _isDown;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);

    /// <summary>Everything below. A late "mute" must never follow the "unmute" that gives a microphone back.</summary>
    private readonly Lock _lock = new();
    private string? _id;
    private TalkMode _mode;
    private int _key;
    private bool _isTalking;
    private bool _wasDown;
    private DateTime _lastDown;
    private DateTime _lastSent;
    private volatile bool _stopping;

    public PushToTalk(IMicrophoneService microphones, SettingsStore settings, Func<int, bool>? isDown = null)
    {
        _microphones = microphones;
        _settings = settings;
        _isDown = isDown ?? (key => GetAsyncKeyState(key) < 0);
        _thread = new Thread(Run) { IsBackground = true, Name = "Zonix push-to-talk" };
    }

    /// <summary>Raised on the background thread when the microphone opens or closes.</summary>
    public event Action<bool>? TalkingChanged;

    public void Start() => _thread.Start();

    /// <summary>Call from the window's thread when a microphone or a choice changes.</summary>
    /// <param name="connected">All microphones, to give back those that Zonix muted earlier.</param>
    /// <param name="microphone">The one to control, or null.</param>
    /// <param name="key">The Windows number of the key, or 0 when none is chosen.</param>
    public void Update(IReadOnlyList<Microphone> connected, Microphone? microphone, TalkMode mode, int key)
    {
        var muted = _settings.Current.MutedByZonix;
        var id = mode == TalkMode.Off || key == 0 ? null : microphone?.Id;
        var wasTalking = false;
        var hasChanged = false;
        lock (_lock)
        {
            if (id != _id || mode != _mode || key != _key)
            {
                wasTalking = _isTalking;
                (_id, _mode, _key) = (id, mode, key);
                _isTalking = false;
                _wasDown = true; // If the key is down right now, wait for the next press.
                _lastDown = _lastSent = default;
            }

            if (id is not null && muted.TryAdd(id, microphone!.IsMuted))
                hasChanged = true;

            foreach (var other in connected.Where(mic => mic.Id != id))
                hasChanged |= GiveBack(other.Id);
        }

        if (hasChanged)
            _settings.Save();
        if (wasTalking)
            TalkingChanged?.Invoke(false);
        _wake.Set();
    }

    public void Dispose()
    {
        if (_stopping)
            return;

        _stopping = true;
        _wake.Set();
        if (_thread.IsAlive)
            _thread.Join(TimeSpan.FromSeconds(1));

        lock (_lock)
        {
            var id = _id;
            _id = null;
            if (id is not null && GiveBack(id))
                _settings.Save();
        }
    }

    /// <summary>Looks at the key once.</summary>
    internal void Look(DateTime now)
    {
        bool isTalking;
        lock (_lock)
        {
            if (_id is null)
                return;

            var isDown = _isDown(_key);
            if (isDown)
                _lastDown = now;
            isTalking = _mode == TalkMode.Hold
                ? isDown || (_isTalking && now - _lastDown < ReleaseDelay)
                : _isTalking ^ (isDown && !_wasDown);
            _wasDown = isDown;

            var hasChanged = isTalking != _isTalking;
            if (hasChanged || now - _lastSent >= RepeatInterval)
            {
                _isTalking = isTalking;
                _lastSent = now;
                _microphones.SetMute(_id, !isTalking);
            }

            if (!hasChanged)
                return;
        }

        TalkingChanged?.Invoke(isTalking);
    }

    private bool GiveBack(string id)
    {
        if (!_settings.Current.MutedByZonix.Remove(id, out var wasMuted))
            return false;

        _microphones.SetMute(id, wasMuted);
        return true;
    }

    private void Run()
    {
        while (!_stopping)
        {
            try
            {
                Look(DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Push-to-talk: {ex}");
            }

            bool isNeeded;
            lock (_lock)
                isNeeded = _id is not null;
            _wake.WaitOne(isNeeded ? LookInterval : Timeout.InfiniteTimeSpan);
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
