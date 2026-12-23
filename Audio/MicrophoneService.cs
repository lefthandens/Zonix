using System.Collections.Concurrent;
using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Zonix.Audio;

/// <summary>
/// Works like <see cref="AudioMixerService"/>, but for microphones and on its own thread,
/// so a slow microphone driver can't hold up the mixer.
/// </summary>
public sealed class MicrophoneService : IMicrophoneService
{
    /// <summary>How often to look for changes made in Windows or other apps, while you are watching.</summary>
    private static readonly TimeSpan WatchInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Otherwise look less often. Push-to-talk must know whether you muted the microphone yourself.</summary>
    private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(3);

    private readonly IAudioDeviceService _finder;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly ConcurrentDictionary<string, float> _volumeRequests = new();
    private readonly ConcurrentDictionary<string, bool> _muteRequests = new();
    private readonly Dictionary<string, Device> _devices = [];

    private Measurement? _measurement;
    private string? _failedId; // Don't try again and again to measure a microphone that refuses.
    private string? _meterError;
    private MicrophoneSnapshot? _lastSnapshot;
    private float _level;
    private volatile string? _measuredId;
    private volatile bool _isWatching;
    private volatile bool _refreshRequested = true;
    private volatile bool _retryMeasuring;
    private volatile bool _stopping;

    public MicrophoneService(IAudioDeviceService finder)
    {
        _finder = finder;
        _finder.Changed += RequestRefresh;
        _thread = new Thread(Run) { IsBackground = true, Name = "Zonix microphone" };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public event Action<MicrophoneSnapshot>? SnapshotChanged;

    public bool IsWatching
    {
        get => _isWatching;
        set
        {
            if (value == _isWatching)
                return;

            _isWatching = value;
            _wake.Set();
        }
    }

    public string? MeasuredId
    {
        get => _measuredId;
        set
        {
            if (value == _measuredId)
                return;

            _measuredId = value;
            _retryMeasuring = true;
            _wake.Set();
        }
    }

    public void Start() => _thread.Start();

    public float TakeLevel() => Interlocked.Exchange(ref _level, 0);

    public void SetVolume(string id, float volume)
    {
        // Only the newest value matters, so fast slider drags never build up a queue.
        _volumeRequests[id] = Math.Clamp(volume, 0f, 1f);
        _wake.Set();
    }

    public void SetMute(string id, bool isMuted)
    {
        _muteRequests[id] = isMuted;
        _wake.Set();
    }

    public void Dispose()
    {
        if (_stopping)
            return;

        _stopping = true;
        _finder.Changed -= RequestRefresh;
        _wake.Set();
        if (_thread.IsAlive)
            _thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Run()
    {
        while (!_stopping)
        {
            var wait = _isWatching ? WatchInterval : IdleInterval;
            try
            {
                if (_refreshRequested)
                {
                    _refreshRequested = false;
                    RefreshDevices();
                }

                ApplyRequests();
                UpdateMeasurement();
                foreach (var device in _devices.Values)
                    device.Read();
                Publish(new MicrophoneSnapshot(
                    _devices.Values
                        .Select(device => device.Latest)
                        .OrderBy(mic => mic.Name, StringComparer.CurrentCultureIgnoreCase)
                        .ThenBy(mic => mic.Id)
                        .ToList(),
                    null, _meterError));
            }
            catch (Exception ex)
            {
                // For example, the Windows Audio service was restarted. Start clean on the next try.
                Trace.TraceError($"Microphones: {ex}");
                CloseEverything();
                _finder.Reset();
                _refreshRequested = true;
                wait = RetryInterval;
                Publish(new MicrophoneSnapshot(
                    [], "Zonix can't read your microphones right now. Trying again every few seconds.", null));
            }

            if (!_stopping)
                _wake.WaitOne(wait);
        }

        // A change made just before closing, such as unmuting, must still arrive.
        ApplyRequests();
        CloseEverything();
    }

    /// <summary>Called on Windows' own threads, so it only sets a flag and returns.</summary>
    private void RequestRefresh()
    {
        _refreshRequested = true;
        _wake.Set();
    }

    private void RefreshDevices()
    {
        var found = new HashSet<string>();
        foreach (var microphone in _finder.Find(DataFlow.Capture))
        {
            var keep = false;
            try
            {
                if (!_devices.TryGetValue(microphone.Id, out var device))
                {
                    device = new Device(microphone);
                    _devices.Add(microphone.Id, device);
                    keep = true;
                }

                device.SetDefault(microphone.IsDefault, microphone.IsCallDefault);
                found.Add(microphone.Id);
            }
            catch (Exception ex)
            {
                // It can vanish while we look at it. Leave it out; the others still work.
                Trace.TraceWarning($"Skipped a microphone: {ex.Message}");
            }
            finally
            {
                if (!keep)
                    TryDispose(microphone.Device);
            }
        }

        foreach (var id in _devices.Keys.Where(id => !found.Contains(id)).ToList())
        {
            if (_measurement?.Id == id)
                StopMeasuring();
            _devices[id].Dispose();
            _devices.Remove(id);
        }

        _retryMeasuring = true;
    }

    private void ApplyRequests()
    {
        foreach (var id in _volumeRequests.Keys)
        {
            if (_volumeRequests.TryRemove(id, out var volume) && _devices.TryGetValue(id, out var device))
                device.SetVolume(volume);
        }

        foreach (var id in _muteRequests.Keys)
        {
            if (_muteRequests.TryRemove(id, out var isMuted) && _devices.TryGetValue(id, out var device))
                device.SetMute(isMuted);
        }
    }

    // ---- Measuring ----

    private void UpdateMeasurement()
    {
        var wanted = _measuredId;
        if (_retryMeasuring)
        {
            _retryMeasuring = false;
            _failedId = null;
        }

        if (_measurement is { HasEnded: true } ended)
        {
            StopMeasuring();
            Fail(ended.Id, ended.Problem);
        }

        if (_measurement is not null && _measurement.Id != wanted)
            StopMeasuring();
        if (wanted is null || wanted != _failedId)
            _meterError = null;
        if (wanted is null || wanted == _failedId || _measurement is not null || !_devices.TryGetValue(wanted, out var device))
            return;

        try
        {
            _measurement = device.Measure(AddLevel);
        }
        catch (Exception ex)
        {
            Fail(wanted, ex);
        }
    }

    private void Fail(string id, Exception? problem)
    {
        Trace.TraceWarning($"Could not measure a microphone: {problem?.ToString() ?? "it stopped by itself"}");
        _failedId = id;
        _meterError = problem is UnauthorizedAccessException
            ? "Windows doesn't let Zonix use the microphone. Allow desktop apps in Windows Settings > Privacy & security > Microphone."
            : "Zonix can't measure this microphone. Another app may be using it alone. Volume and mute still work.";
    }

    private void StopMeasuring()
    {
        TryDispose(_measurement);
        _measurement = null;
        Interlocked.Exchange(ref _level, 0);
    }

    /// <summary>Called about 100 times a second. Keeps the loudest value until the window takes it.</summary>
    private void AddLevel(float peak)
    {
        var current = Volatile.Read(ref _level);
        while (peak > current)
        {
            var before = Interlocked.CompareExchange(ref _level, peak, current);
            if (before == current)
                return;
            current = before;
        }
    }

    private void Publish(MicrophoneSnapshot snapshot)
    {
        if (snapshot.HasSameContentAs(_lastSnapshot))
            return;

        _lastSnapshot = snapshot;
        SnapshotChanged?.Invoke(snapshot);
    }

    private void CloseEverything()
    {
        StopMeasuring();
        foreach (var device in _devices.Values)
            device.Dispose();
        _devices.Clear();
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
            Trace.TraceWarning($"Microphone cleanup: {ex.Message}");
        }
    }

    // ---- One microphone ----

    private sealed class Device : IDisposable
    {
        private readonly MMDevice _device;

        public Device(FoundDevice found)
        {
            _device = found.Device;
            var (name, hardwareName) = DeviceInfo.GetNames(_device);
            Latest = new Microphone(
                found.Id, name, hardwareName, found.IsDefault, found.IsCallDefault, DeviceInfo.IsBluetooth(_device),
                _device.AudioEndpointVolume.MasterVolumeLevelScalar, _device.AudioEndpointVolume.Mute);
        }

        public Microphone Latest { get; private set; }

        public void SetDefault(bool isDefault, bool isCallDefault) =>
            Latest = Latest with { IsDefault = isDefault, IsCallDefault = isCallDefault };

        public void Read() => Try("read", () => Latest = Latest with
        {
            Volume = _device.AudioEndpointVolume.MasterVolumeLevelScalar,
            IsMuted = _device.AudioEndpointVolume.Mute,
        });

        public void SetVolume(float volume) =>
            Try("change the volume of", () => _device.AudioEndpointVolume.MasterVolumeLevelScalar = volume);

        public void SetMute(bool isMuted) => Try("mute", () => _device.AudioEndpointVolume.Mute = isMuted);

        public Measurement Measure(Action<float> onPeak) => new(Latest.Id, _device, onPeak);

        public void Dispose() => TryDispose(_device);

        private void Try(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                // Probably just disconnected. Windows tells us in a moment.
                Trace.TraceWarning($"Could not {what} {Latest.Name}: {ex.Message}");
            }
        }
    }

    /// <summary>Keeps a microphone open to measure how loud it is. Each piece of sound is dropped right after.</summary>
    private sealed class Measurement : IDisposable
    {
        private readonly WasapiCapture _capture;
        private volatile bool _hasEnded;

        public Measurement(string id, MMDevice device, Action<float> onPeak)
        {
            Id = id;
            _capture = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 50);
            try
            {
                // Windows mixes in this format anyway. Asking for it makes sure the samples are what FindPeak expects.
                var format = _capture.WaveFormat;
                _capture.WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels);
                _capture.DataAvailable += (_, e) => onPeak(SoundLevel.FindPeak(e.Buffer.AsSpan(0, e.BytesRecorded)));
                _capture.RecordingStopped += (_, e) =>
                {
                    Problem = e.Exception;
                    _hasEnded = true;
                };
                _capture.StartRecording();
            }
            catch
            {
                TryDispose(_capture);
                throw;
            }
        }

        public string Id { get; }

        public Exception? Problem { get; private set; }

        /// <summary>True when it stopped by itself, for example because the microphone was unplugged.</summary>
        public bool HasEnded => _hasEnded;

        public void Dispose() => _capture.Dispose();
    }
}
