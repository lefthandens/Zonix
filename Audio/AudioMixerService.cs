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

    /// <summary>Moving takes a moment. Only after this long do we say an app is ignoring its device.</summary>
    private static readonly TimeSpan MoveGracePeriod = TimeSpan.FromSeconds(4);

    private readonly IAppRoutingService _routing;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly ConcurrentDictionary<AppOnDevice, float> _volumeRequests = new();
    private readonly ConcurrentDictionary<AppOnDevice, bool> _muteRequests = new();
    private readonly ConcurrentQueue<(AppOnDevice App, string? DeviceId)> _moveRequests = new();
    private readonly ConcurrentQueue<bool> _muteAllRequests = new();
    private readonly HashSet<string> _mutedByZonix = [];
    private readonly Dictionary<string, Device> _devices = [];
    private readonly Dictionary<string, CarriedVolume> _carriedVolumes = [];

    private MMDeviceEnumerator? _enumerator;
    private DeviceEvents? _notifications; // Kept here so it stays alive while Windows calls it.
    private string? _defaultDeviceId;
    private MixerSnapshot? _lastSnapshot;
    private volatile IReadOnlyDictionary<AppOnDevice, float> _levels = new Dictionary<AppOnDevice, float>();
    private volatile bool _metersEnabled = true;
    private volatile bool _refreshRequested = true;
    private volatile bool _stopping;

    public AudioMixerService(IAppRoutingService routing)
    {
        _routing = routing;
        _thread = new Thread(Run) { IsBackground = true, Name = "Zonix audio" };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public event Action<MixerSnapshot>? SnapshotChanged;

    public event Action<RoutingFailure>? RoutingFailed;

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

    public void MoveApp(AppOnDevice app, string? deviceId)
    {
        _moveRequests.Enqueue((app, deviceId));
        _wake.Set();
    }

    public void SetAllMuted(bool isMuted)
    {
        _muteAllRequests.Enqueue(isMuted);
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

        _defaultDeviceId = defaultId;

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

        ReadRoutes();
        ApplyCarriedVolumes();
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
        foreach (var device in _devices.Values)
            device.UpdateSessionStates();
        foreach (var app in AllSessions.GroupBy(s => s.App.Key))
            PlaceInZones(app.ToList());

        var zones = new List<ZoneSnapshot>();
        foreach (var device in _devices.Values.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.Id))
        {
            var apps = AllSessions
                .Where(s => s.ZoneId == device.Id)
                .GroupBy(s => s.App.Key)
                .Select(group =>
                {
                    // After a move, a silent leftover from the old device can remain. Prefer the real thing.
                    var app = group.First();
                    var current = group.Where(s => s.IsPlaying).ToList();
                    if (current.Count == 0)
                        current = group.Where(s => s.DeviceId == device.Id).ToList();
                    if (current.Count == 0)
                        current = group.ToList();

                    return new AppSnapshot(
                        app.App.Key, app.App.Name, app.App.IconSource, app.App.IsSystemSounds,
                        current.Max(s => s.Volume), current.All(s => s.IsMuted),
                        app.RoutedDeviceId,
                        group.Any(s => s.MisplacedSince is { } since && DateTime.UtcNow - since > MoveGracePeriod));
                })
                .OrderBy(a => a.IsSystemSounds)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(a => a.Key)
                .ToList();

            zones.Add(new ZoneSnapshot(device.Id, device.Name, device.HardwareName, device.IsDefault, apps, device.IsMuted));
        }

        return new MixerSnapshot(zones, null);
    }

    /// <summary>
    /// A playing app is shown where it really plays, which can be more than one zone. A silent app is shown
    /// once, where it will play next, because Windows only moves it when it makes sound again.
    /// Silent leftovers on other devices join that card instead of getting their own.
    /// </summary>
    private void PlaceInZones(List<Session> app)
    {
        // Every device has its own system sounds, and they can't be moved.
        if (app[0].App.IsSystemSounds)
            return;

        var target = app[0].RoutedDeviceId is { } routed && _devices.ContainsKey(routed)
            ? routed
            : app.Any(s => s.FollowsDefault) ? _defaultDeviceId : null;

        var home = app.Find(s => s.IsPlaying)?.DeviceId
            ?? target
            ?? app.Find(s => s.DeviceId == _defaultDeviceId)?.DeviceId
            ?? app[0].DeviceId;

        foreach (var session in app)
        {
            session.ZoneId = session.IsPlaying ? session.DeviceId : home;
            session.MisplacedSince = session.IsPlaying && target is not null && target != session.DeviceId
                ? session.MisplacedSince ?? DateTime.UtcNow
                : null;
        }
    }

    private IEnumerable<Session> AllSessions => _devices.Values.SelectMany(d => d.Sessions);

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
        foreach (var session in AllSessions)
        {
            var key = new AppOnDevice(session.ZoneId, session.App.Key);
            levels[key] = Math.Max(levels.GetValueOrDefault(key), session.ReadLevel());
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
                _carriedVolumes.Remove(app.AppKey);
                ForEachSession(app, session => session.SetVolume(volume));
            }
        }

        foreach (var app in _muteRequests.Keys)
        {
            if (_muteRequests.TryRemove(app, out var isMuted))
            {
                changed = true;
                _carriedVolumes.Remove(app.AppKey);
                ForEachSession(app, session => session.SetMute(isMuted));
            }
        }

        while (_muteAllRequests.TryDequeue(out var muteAll))
        {
            changed = true;
            MuteAll(muteAll);
        }

        while (_moveRequests.TryDequeue(out var move))
        {
            changed = true;
            Move(move.App, move.DeviceId);
        }

        return changed;
    }

    private void ForEachSession(AppOnDevice app, Action<Session> action)
    {
        foreach (var session in AllSessions.Where(s => s.ZoneId == app.DeviceId && s.App.Key == app.AppKey))
            action(session);
    }

    private void MuteAll(bool isMuted)
    {
        if (isMuted)
        {
            foreach (var device in _devices.Values.Where(d => !d.IsMuted))
            {
                device.SetMute(true);
                _mutedByZonix.Add(device.Id);
            }

            return;
        }

        // If Zonix muted none of them, for example because it was restarted, unmute all.
        var ours = _devices.Values.Where(d => _mutedByZonix.Contains(d.Id)).ToList();
        foreach (var device in ours.Count > 0 ? ours : _devices.Values.ToList())
            device.SetMute(false);
        _mutedByZonix.Clear();
    }

    // ---- Moving apps ----

    /// <summary>A moved app gets a new Windows volume. This keeps the one you had, so a move is never suddenly loud.</summary>
    private sealed record CarriedVolume(float Volume, bool IsMuted, HashSet<Session> AlreadyApplied, DateTime Expires);

    private void Move(AppOnDevice app, string? deviceId)
    {
        // Windows saves the choice per app, so it applies to all of the app's sessions, on every device.
        var sessions = AllSessions.Where(s => s.App.Key == app.AppKey && !s.App.IsSystemSounds).ToList();
        if (sessions.Count == 0)
            return;

        var source = sessions.Where(s => s.ZoneId == app.DeviceId).DefaultIfEmpty(sessions[0])
            .OrderByDescending(s => s.IsPlaying).First();
        var carried = new CarriedVolume(source.Volume, source.IsMuted, [], DateTime.UtcNow.AddMinutes(10));

        string? problem = null;
        var moved = 0;
        foreach (var processId in sessions.Select(s => s.ProcessId).Distinct())
        {
            try
            {
                _routing.SetDevice(processId, deviceId);
                moved++;
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Could not move {source.App.Name} ({processId}): {ex}");
                problem = ex is AppRoutingException ? ex.Message : "Something unexpected went wrong.";
            }
        }

        if (moved > 0)
        {
            foreach (var session in sessions)
                session.FollowsDefault = deviceId is null;
            _carriedVolumes[app.AppKey] = carried;
        }

        ReadRoutes();
        ApplyCarriedVolumes();
        _refreshRequested = true;

        if (problem is not null)
        {
            RoutingFailed?.Invoke(new RoutingFailure(app.AppKey, deviceId,
                $"Couldn't move {source.App.Name}. {problem} You can try it in the Windows volume mixer instead."));
        }
    }

    /// <summary>Asks Windows which device is chosen for each app, so changes made in Windows Settings show up too.</summary>
    private void ReadRoutes()
    {
        foreach (var app in AllSessions.Where(s => !s.App.IsSystemSounds).GroupBy(s => s.App.Key))
        {
            string? routed = null;
            try
            {
                routed = _routing.GetDevice(app.First().ProcessId);
            }
            catch (Exception ex)
            {
                // Moving will show a message if it is tried. Until then the app simply shows System Default.
                Trace.TraceWarning($"Could not read the device of {app.First().App.Name}: {ex.Message}");
            }

            foreach (var session in app)
                session.RoutedDeviceId = routed;
        }
    }

    private void ApplyCarriedVolumes()
    {
        foreach (var (appKey, carried) in _carriedVolumes.ToList())
        {
            if (DateTime.UtcNow > carried.Expires)
            {
                _carriedVolumes.Remove(appKey);
                continue;
            }

            foreach (var session in AllSessions.Where(s => s.App.Key == appKey && carried.AlreadyApplied.Add(s)).ToList())
            {
                session.SetVolume(carried.Volume);
                session.SetMute(carried.IsMuted);
            }
        }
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
        public bool IsMuted { get; private set; }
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

                    _sessions.Add(id, new Session(control, app, processId, Id));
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

        public void SetMute(bool isMuted)
        {
            try
            {
                _device.AudioEndpointVolume.Mute = isMuted;
                IsMuted = isMuted;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"Could not mute {Name}: {ex.Message}");
            }
        }

        public void UpdateSessionStates()
        {
            try
            {
                IsMuted = _device.AudioEndpointVolume.Mute;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"Could not read the mute state of {Name}: {ex.Message}"); // Probably just disconnected.
            }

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

    private sealed class Session(AudioSessionControl control, AppIdentity app, uint processId, string deviceId) : IDisposable
    {
        private readonly SimpleAudioVolume _volume = control.SimpleAudioVolume;
        private readonly AudioMeterInformation _meter = control.AudioMeterInformation;

        public AppIdentity App { get; } = app;
        public uint ProcessId { get; } = processId;

        /// <summary>The device Windows has this session on.</summary>
        public string DeviceId { get; } = deviceId;

        /// <summary>The zone the app card is shown in. Usually the same as <see cref="DeviceId"/>.</summary>
        public string ZoneId { get; set; } = deviceId;

        public string? RoutedDeviceId { get; set; }
        public bool FollowsDefault { get; set; }
        public DateTime? MisplacedSince { get; set; }
        public bool IsPlaying { get; private set; }
        public float Volume { get; private set; }
        public bool IsMuted { get; private set; }
        public bool IsClosed { get; private set; }

        public void UpdateState() => Try(() =>
        {
            var state = control.State;
            IsPlaying = state == AudioSessionState.AudioSessionStateActive;
            IsClosed = state == AudioSessionState.AudioSessionStateExpired;
            Volume = _volume.Volume;
            IsMuted = _volume.Mute;
        });

        public void SetVolume(float volume) => Try(() =>
        {
            _volume.Volume = volume;
            Volume = volume; // A move right after this must carry the new volume, not the old one.
        });

        public void SetMute(bool isMuted) => Try(() =>
        {
            _volume.Mute = isMuted;
            IsMuted = isMuted;
        });

        /// <summary>Windows measures before volume and mute, so apply them here to show what you really hear.</summary>
        public float ReadLevel()
        {
            var level = 0f;
            if (IsPlaying && !IsMuted && !IsClosed)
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
