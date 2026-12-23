using System.Collections.Concurrent;
using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Zonix.Audio;

/// <summary>
/// Owns every Windows audio object on one background thread. Other threads only leave requests
/// for it and read finished results, so a slow audio driver can never freeze the window.
/// </summary>
public sealed class AudioMixerService : IAudioMixerService
{
    private static readonly TimeSpan MeterInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan StateInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FullRefreshInterval = TimeSpan.FromSeconds(3);

    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly ConcurrentDictionary<AppOnDevice, float> _volumeRequests = new();
    private readonly ConcurrentDictionary<AppOnDevice, bool> _muteRequests = new();
    private readonly Dictionary<string, Device> _devices = [];

    private MMDeviceEnumerator? _enumerator;
    private DeviceEvents? _notifications; // Kept here so it stays alive while Windows calls it.
    private MixerSnapshot? _lastSnapshot;
    private volatile IReadOnlyDictionary<AppOnDevice, float> _levels = new Dictionary<AppOnDevice, float>();
    private volatile bool _metersEnabled = true;
    private volatile bool _refreshRequested = true;
    private volatile bool _stopping;

    public AudioMixerService()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Zonix audio" };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public event Action<MixerSnapshot>? SnapshotChanged;

    public IReadOnlyDictionary<AppOnDevice, float> Levels => _levels;

    public bool MetersEnabled
    {
        get => _metersEnabled;
        set => _metersEnabled = value;
    }

    public void Start() => _thread.Start();

    public void SetVolume(AppOnDevice app, float volume)
    {
        // Only the newest value matters, so fast slider drags never build up a queue.
        _volumeRequests[app] = Math.Clamp(volume, 0f, 1f);
        _wake.Set();
    }

    public void SetMute(AppOnDevice app, bool isMuted)
    {
        _muteRequests[app] = isMuted;
        _wake.Set();
    }

    public void Dispose()
    {
        if (_stopping)
            return;

        _stopping = true;
        _wake.Set();
        if (_thread.IsAlive)
            _thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Run()
    {
        var sinceState = Stopwatch.StartNew();
        var sinceRefresh = Stopwatch.StartNew();

        while (!_stopping)
        {
            try
            {
                var changed = ApplyRequests();

                if (_refreshRequested || sinceRefresh.Elapsed >= FullRefreshInterval)
                {
                    _refreshRequested = false;
                    sinceRefresh.Restart();
                    RefreshDevices();
                    changed = true;
                }

                // No enumerator means the last attempt failed. Keep showing that message until a refresh works.
                if (_enumerator is not null && (changed || sinceState.Elapsed >= StateInterval))
                {
                    sinceState.Restart();
                    Publish(BuildSnapshot());
                }

                if (_metersEnabled)
                    ReadLevels();
            }
            catch (Exception ex)
            {
                // For example, the Windows Audio service was restarted. Start clean on the next refresh.
                Trace.TraceError($"Audio engine: {ex}");
                CloseEverything();
                Publish(new MixerSnapshot([], "Zonix can't read Windows audio right now. Trying again every few seconds."));
            }

            _wake.WaitOne(_metersEnabled ? MeterInterval : IdleInterval);
        }

        CloseEverything();
    }

    // ---- Finding devices and sessions ----

    private void RefreshDevices()
    {
        if (_enumerator is null)
        {
            _enumerator = new MMDeviceEnumerator();
            _notifications = new DeviceEvents(RequestRefresh);
            _enumerator.RegisterEndpointNotificationCallback(_notifications);
        }

        string? defaultId = null;
        if (_enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
        {
            using var defaultDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            defaultId = defaultDevice.ID;
        }

        var found = new HashSet<string>();
        var endpoints = _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        for (var i = 0; i < endpoints.Count; i++)
        {
            var endpoint = endpoints[i];
            var keep = false;
            try
            {
                var id = endpoint.ID;
                if (!_devices.TryGetValue(id, out var device))
                {
                    device = new Device(endpoint, RequestRefresh);
                    _devices.Add(id, device);
                    keep = true;
                }

                device.IsDefault = id == defaultId;
                device.RefreshSessions();
                found.Add(id);
            }
            catch (Exception ex)
            {
                // A device can vanish while we look at it. Leave it out; the others still work.
                Trace.TraceWarning($"Skipped an audio device: {ex.Message}");
            }
            finally
            {
                if (!keep)
                    endpoint.Dispose();
            }
        }

        foreach (var id in _devices.Keys.Where(id => !found.Contains(id)).ToList())
        {
            _devices[id].Dispose();
            _devices.Remove(id);
        }
    }

    /// <summary>Called on Windows' own threads, so it only sets a flag and returns.</summary>
    private void RequestRefresh()
    {
        _refreshRequested = true;
        _wake.Set();
    }

    // ---- Reading ----

    private MixerSnapshot BuildSnapshot()
    {
        var zones = new List<ZoneSnapshot>();
        foreach (var device in _devices.Values.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.Id))
        {
            device.UpdateSessionStates();

            var apps = device.Sessions
                .GroupBy(s => s.App.Key)
                .Select(group =>
                {
                    var app = group.First().App;
                    return new AppSnapshot(
                        app.Key, app.Name, app.IconSource, app.IsSystemSounds,
                        group.Max(s => s.Volume), group.All(s => s.IsMuted));
                })
                .OrderBy(a => a.IsSystemSounds)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(a => a.Key)
                .ToList();

            zones.Add(new ZoneSnapshot(device.Id, device.Name, device.HardwareName, device.IsDefault, apps));
        }

        return new MixerSnapshot(zones, null);
    }

    private void Publish(MixerSnapshot snapshot)
    {
        if (snapshot.HasSameContentAs(_lastSnapshot))
            return;

        _lastSnapshot = snapshot;
        SnapshotChanged?.Invoke(snapshot);
    }

    private void ReadLevels()
    {
        var levels = new Dictionary<AppOnDevice, float>();
        foreach (var device in _devices.Values)
        {
            foreach (var session in device.Sessions)
            {
                var key = new AppOnDevice(device.Id, session.App.Key);
                levels[key] = Math.Max(levels.GetValueOrDefault(key), session.ReadLevel());
            }
        }

        _levels = levels;
    }

    // ---- Changing ----

    private bool ApplyRequests()
    {
        var changed = false;
        foreach (var app in _volumeRequests.Keys)
        {
            if (_volumeRequests.TryRemove(app, out var volume))
            {
                changed = true;
                ForEachSession(app, session => session.SetVolume(volume));
            }
        }

        foreach (var app in _muteRequests.Keys)
        {
            if (_muteRequests.TryRemove(app, out var isMuted))
            {
                changed = true;
                ForEachSession(app, session => session.SetMute(isMuted));
            }
        }

        return changed;
    }

    private void ForEachSession(AppOnDevice app, Action<Session> action)
    {
        if (!_devices.TryGetValue(app.DeviceId, out var device))
            return;

        foreach (var session in device.Sessions.Where(s => s.App.Key == app.AppKey))
            action(session);
    }

    private void CloseEverything()
    {
        foreach (var device in _devices.Values)
            device.Dispose();
        _devices.Clear();
        _levels = new Dictionary<AppOnDevice, float>();

        try
        {
            if (_notifications is not null)
                _enumerator?.UnregisterEndpointNotificationCallback(_notifications);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Audio cleanup: {ex.Message}");
        }

        TryDispose(_enumerator);
        _notifications = null;
        _enumerator = null;
    }

    /// <summary>Closing an object whose device is already gone can fail. There is nothing left to clean up then.</summary>
    private static void TryDispose(IDisposable? item)
    {
        try
        {
            item?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Audio cleanup: {ex.Message}");
        }
    }

    /// <summary>Windows calls this when devices come, go, or stop being the default.</summary>
    private sealed class DeviceEvents(Action changed) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => changed();
        public void OnDeviceAdded(string deviceId) => changed();
        public void OnDeviceRemoved(string deviceId) => changed();
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => changed();
        public void OnPropertyValueChanged(string deviceId, PropertyKey key) { }
    }

    // ---- One device ----

    private sealed class Device : IDisposable
    {
        private readonly MMDevice _device;
        private readonly AudioSessionManager _manager;
        private readonly Dictionary<string, Session> _sessions = [];

        public Device(MMDevice device, Action sessionsChanged)
        {
            _device = device;
            Id = device.ID;
            HardwareName = device.DeviceFriendlyName;

            // Windows calls it "Speakers (Realtek(R) Audio)". Show the two parts separately.
            var fullName = device.FriendlyName;
            var suffix = $" ({HardwareName})";
            Name = fullName.EndsWith(suffix, StringComparison.Ordinal) ? fullName[..^suffix.Length] : fullName;

            _manager = device.AudioSessionManager;
            _manager.OnSessionCreated += (_, _) => sessionsChanged();
        }

        public string Id { get; }
        public string Name { get; }
        public string HardwareName { get; }
        public bool IsDefault { get; set; }
        public IReadOnlyCollection<Session> Sessions => _sessions.Values;

        public void RefreshSessions()
        {
            _manager.RefreshSessions();
            var all = _manager.Sessions;
            var found = new HashSet<string>();

            for (var i = 0; i < all.Count; i++)
            {
                AudioSessionControl? control = null;
                try
                {
                    control = all[i];
                    var id = control.GetSessionInstanceIdentifier;
                    if (_sessions.ContainsKey(id))
                    {
                        found.Add(id);
                        continue;
                    }

                    if (control.State == AudioSessionState.AudioSessionStateExpired)
                        continue;

                    var processId = control.GetProcessID;
                    var app = control.IsSystemSoundsSession || processId == 0
                        ? AppIdentity.SystemSounds
                        : AppIdentity.FromProcess(processId);

                    _sessions.Add(id, new Session(control, app));
                    found.Add(id);
                    control = null; // The session owns it now.
                }
                catch (Exception ex)
                {
                    // The app closed while we were reading it.
                    Trace.TraceWarning($"Skipped an audio session: {ex.Message}");
                }
                finally
                {
                    TryDispose(control);
                }
            }

            RemoveWhere(id => !found.Contains(id));
        }

        public void UpdateSessionStates()
        {
            foreach (var session in _sessions.Values)
                session.UpdateState();
            RemoveWhere(id => _sessions[id].IsClosed);
        }

        private void RemoveWhere(Predicate<string> shouldRemove)
        {
            foreach (var id in _sessions.Keys.Where(id => shouldRemove(id)).ToList())
            {
                _sessions[id].Dispose();
                _sessions.Remove(id);
            }
        }

        public void Dispose()
        {
            RemoveWhere(_ => true);
            TryDispose(_device); // Also closes its session manager.
        }
    }

    // ---- One session ----

    private sealed class Session(AudioSessionControl control, AppIdentity app) : IDisposable
    {
        private readonly SimpleAudioVolume _volume = control.SimpleAudioVolume;
        private readonly AudioMeterInformation _meter = control.AudioMeterInformation;
        private bool _isPlaying;

        public AppIdentity App { get; } = app;
        public float Volume { get; private set; }
        public bool IsMuted { get; private set; }
        public bool IsClosed { get; private set; }

        public void UpdateState() => Try(() =>
        {
            var state = control.State;
            _isPlaying = state == AudioSessionState.AudioSessionStateActive;
            IsClosed = state == AudioSessionState.AudioSessionStateExpired;
            Volume = _volume.Volume;
            IsMuted = _volume.Mute;
        });

        public void SetVolume(float volume) => Try(() => _volume.Volume = volume);

        public void SetMute(bool isMuted) => Try(() => _volume.Mute = isMuted);

        /// <summary>Windows measures before volume and mute, so apply them here to show what you really hear.</summary>
        public float ReadLevel()
        {
            var level = 0f;
            if (_isPlaying && !IsMuted && !IsClosed)
                Try(() => level = _meter.MasterPeakValue * Volume);
            return level;
        }

        public void Dispose() => TryDispose(control);

        /// <summary>If Windows says this session no longer exists, mark it closed so it gets removed.</summary>
        private void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"Audio session closed: {ex.Message}");
                IsClosed = true;
            }
        }
    }
}
