using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Zonix.Audio;

/// <summary>From which microphone to which output.</summary>
public sealed record VoiceRoute(string MicrophoneId, string OutputId);

/// <param name="Problem">Why your voice isn't sent, or null.</param>
/// <param name="NoiseProblem">Why noise suppression doesn't work, or null. Your voice is still sent.</param>
public sealed record VoiceStatus(bool IsRunning, string? Problem, string? NoiseProblem);

/// <summary>Sends your voice to a virtual microphone. All members return immediately.</summary>
public interface IVoiceService : IDisposable
{
    /// <summary>Raised on a background thread.</summary>
    event Action<VoiceStatus>? StatusChanged;

    void Start();

    /// <summary>Null stops sending and closes the microphone.</summary>
    VoiceRoute? Route { get; set; }

    VoiceEffects Effects { get; set; }

    /// <summary>False while the noise gate keeps you silent.</summary>
    bool IsGateOpen { get; }
}

/// <summary>Recognizes the devices of programs such as VB-CABLE, which pass sound from an output to a microphone.</summary>
public static class VirtualDevice
{
    private static readonly string[] Names = ["VB-Audio", "VoiceMeeter", "Virtual Cable", "Virtual Audio Cable"];

    /// <param name="fullName">Such as "CABLE Input (VB-Audio Virtual Cable)".</param>
    public static bool IsVirtual(string fullName) =>
        Names.Any(name => fullName.Contains(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Records the microphone, cleans the sound and plays it on the virtual device. Nothing is saved.</summary>
public sealed class VoiceService : IVoiceService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(3);
    private const int RecordMilliseconds = 30;
    private const int PlayMilliseconds = 30;

    private readonly IAudioDeviceService _finder;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private Session? _session;
    private VoiceStatus _status = new(false, null, null);
    private volatile VoiceRoute? _route;
    private volatile VoiceEffects _effects = new(false, false, 0);
    private volatile VoiceChain? _chain;
    private volatile bool _stopping;

    public VoiceService(IAudioDeviceService finder)
    {
        _finder = finder;
        _thread = new Thread(Run) { IsBackground = true, Name = "Zonix voice" };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public event Action<VoiceStatus>? StatusChanged;

    public VoiceRoute? Route
    {
        get => _route;
        set
        {
            if (value == _route)
                return;

            _route = value;
            _wake.Set();
        }
    }

    public VoiceEffects Effects
    {
        get => _effects;
        set
        {
            _effects = value;
            _wake.Set();
        }
    }

    public bool IsGateOpen => _chain?.IsGateOpen ?? false;

    public void Start() => _thread.Start();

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
        while (!_stopping)
        {
            var wait = Timeout.InfiniteTimeSpan;
            try
            {
                var route = _route;
                if (_session is { HasEnded: true } ended)
                    throw ended.Problem ?? new InvalidOperationException("A device stopped by itself.");
                if (_session is not null && _session.Route != route)
                    CloseSession();
                if (_session is null && route is not null)
                    OpenSession(route);

                if (_session is not null)
                {
                    _session.Chain.Effects = _effects;
                    wait = CheckInterval;
                }

                Publish(new VoiceStatus(_session is not null, null, _effects.SuppressesNoise ? _session?.NoiseProblem : null));
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"Virtual microphone: {ex}");
                CloseSession();
                wait = RetryInterval;
                Publish(new VoiceStatus(false, Explain(ex), null));
            }

            if (!_stopping)
                _wake.WaitOne(wait);
        }

        CloseSession();
    }

    private void OpenSession(VoiceRoute route)
    {
        var microphone = Take(DataFlow.Capture, route.MicrophoneId);
        MMDevice output;
        try
        {
            output = Take(DataFlow.Render, route.OutputId);
        }
        catch
        {
            microphone.Dispose();
            throw;
        }

        _session = new Session(route, microphone, output, _effects, () => _wake.Set());
        _chain = _session.Chain;
    }

    private MMDevice Take(DataFlow flow, string id)
    {
        var devices = _finder.Find(flow);
        foreach (var other in devices.Where(device => device.Id != id))
            other.Device.Dispose();
        return devices.FirstOrDefault(device => device.Id == id)?.Device ?? throw new DeviceMissingException();
    }

    private void CloseSession()
    {
        _chain = null;
        _session?.Dispose();
        _session = null;
    }

    private void Publish(VoiceStatus status)
    {
        if (status == _status)
            return;

        _status = status;
        StatusChanged?.Invoke(status);
    }

    private static string Explain(Exception problem) => problem switch
    {
        DeviceMissingException => "A device was disconnected. Zonix tries again every few seconds.",
        UnauthorizedAccessException =>
            "Windows doesn't let Zonix use the microphone. Allow desktop apps in Windows Settings > Privacy & security > Microphone.",
        _ => "Zonix can't use the microphone or the virtual device right now. Another app may be using it alone. Trying again every few seconds.",
    };

    private sealed class DeviceMissingException() : Exception("The device is not connected.");

    /// <summary>One open microphone and one open output.</summary>
    private sealed class Session : IDisposable
    {
        private readonly MMDevice _microphone;
        private readonly MMDevice _output;
        private readonly WasapiCapture? _capture;
        private readonly WasapiOut? _player;
        private volatile bool _hasEnded;
        private volatile string? _noiseProblem;

        /// <summary>Takes over both devices, also when it fails.</summary>
        public Session(VoiceRoute route, MMDevice microphone, MMDevice output, VoiceEffects effects, Action changed)
        {
            Route = route;
            _microphone = microphone;
            _output = output;
            Chain = new VoiceChain(effects);
            Chain.SuppressorFailed += ex =>
            {
                Trace.TraceWarning($"Noise suppression: {ex}");
                _noiseProblem = ex is DllNotFoundException
                    ? "Noise suppression can't start. Install the Microsoft Visual C++ Redistributable (x64), then restart Zonix. Your voice is still sent."
                    : "Noise suppression doesn't work right now. Your voice is still sent.";
                changed();
            };

            void OnStopped(object? sender, StoppedEventArgs e)
            {
                Problem ??= e.Exception;
                _hasEnded = true;
                changed();
            }

            try
            {
                // Windows converts the microphone to this format.
                _capture = new WasapiCapture(microphone, useEventSync: true, RecordMilliseconds) { WaveFormat = Chain.WaveFormat };
                _capture.DataAvailable += (_, e) => Chain.Add(MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded)));
                _capture.RecordingStopped += OnStopped;
                _player = new WasapiOut(output, AudioClientShareMode.Shared, useEventSync: true, PlayMilliseconds);
                _player.PlaybackStopped += OnStopped;
                _player.Init(new MonoToStereoSampleProvider(Chain));
                _capture.StartRecording();
                _player.Play();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public VoiceRoute Route { get; }

        public VoiceChain Chain { get; }

        public Exception? Problem { get; private set; }

        public string? NoiseProblem => _noiseProblem;

        public bool HasEnded => _hasEnded;

        public void Dispose()
        {
            // Recording first: it uses the chain, and disposing waits until it has stopped.
            foreach (var item in new IDisposable?[] { _capture, _player, Chain, _microphone, _output })
            {
                try
                {
                    item?.Dispose();
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"Virtual microphone cleanup: {ex.Message}"); // The device is probably gone already.
                }
            }
        }
    }
}
