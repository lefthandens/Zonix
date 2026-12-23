using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Zonix.Audio;

/// <summary>A sound that could not be played.</summary>
/// <param name="SoundId">Null when it is not about one sound.</param>
public sealed record SoundFailure(string? SoundId, string Message);

/// <summary>Plays sound files. All methods return immediately; the real work happens on a background thread.</summary>
public interface ISoundPlayer : IDisposable
{
    /// <summary>Raised on the background thread, with the IDs of all sounds that are playing now.</summary>
    event Action<IReadOnlySet<string>>? PlayingChanged;

    /// <summary>Raised on the background thread.</summary>
    event Action<SoundFailure>? Failed;

    void Start();

    /// <summary>Plays from the beginning. Other sounds go on; the same sound starts again.</summary>
    /// <param name="volume">0.0 to 1.0.</param>
    void Play(string soundId, string path, float volume);

    void Stop(string soundId);

    void StopAll();

    /// <summary>Changes a sound that is playing.</summary>
    void SetVolume(string soundId, float volume);
}

/// <summary>
/// Mixes all playing sounds and sends them to the Windows default output. The output is open only while it is needed.
/// </summary>
public sealed class SoundPlayer : ISoundPlayer
{
    /// <summary>Keep the output open for a moment, so the next sound starts at once.</summary>
    private static readonly TimeSpan CloseAfter = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(500);
    private const int BufferMilliseconds = 60;

    private readonly IAudioDeviceService _finder;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly ConcurrentQueue<Action> _requests = new();
    private readonly List<SoundVoice> _voices = [];
    private readonly MixingSampleProvider _mixer =
        new(WaveFormat.CreateIeeeFloatWaveFormat(SoundFile.SampleRate, 2)) { ReadFully = true };

    private Output? _output;
    private DateTime _lastUsed;
    private IReadOnlySet<string> _playing = new HashSet<string>();
    private volatile bool _devicesChanged;
    private volatile bool _stopping;

    public SoundPlayer(IAudioDeviceService finder)
    {
        _finder = finder;
        _finder.Changed += OnDevicesChanged;
        _thread = new Thread(Run) { IsBackground = true, Name = "Zonix sounds" };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public event Action<IReadOnlySet<string>>? PlayingChanged;

    public event Action<SoundFailure>? Failed;

    public void Start() => _thread.Start();

    public void Play(string soundId, string path, float volume) => Request(() => PlayNow(soundId, path, volume));

    public void Stop(string soundId) => Request(() => StopVoices(soundId));

    public void StopAll() => Request(() => _voices.ForEach(voice => voice.Stop()));

    public void SetVolume(string soundId, float volume) => Request(() =>
    {
        foreach (var voice in _voices.Where(voice => voice.SoundId == soundId))
            voice.Volume = Math.Clamp(volume, 0, 1);
    });

    public void Dispose()
    {
        if (_stopping)
            return;

        _stopping = true;
        _finder.Changed -= OnDevicesChanged;
        _wake.Set();
        if (_thread.IsAlive)
            _thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Request(Action request)
    {
        _requests.Enqueue(request);
        _wake.Set();
    }

    /// <summary>Called on Windows' own threads, so it only sets a flag and returns.</summary>
    private void OnDevicesChanged()
    {
        _devicesChanged = true;
        _wake.Set();
    }

    private void Run()
    {
        while (!_stopping)
        {
            try
            {
                while (_requests.TryDequeue(out var request))
                    request();
                CheckOutput();
                RemoveEnded();
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Sounds: {ex}");
                GiveUp("Zonix can't play sounds right now. Try again in a moment.");
            }

            PublishPlaying();
            if (!_stopping)
                _wake.WaitOne(_output is null ? Timeout.InfiniteTimeSpan : CheckInterval);
        }

        CloseEverything();
    }

    private void PlayNow(string soundId, string path, float volume)
    {
        StopVoices(soundId);

        SoundFile file;
        try
        {
            file = SoundFile.Open(path);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Could not open a sound: {ex}");
            Failed?.Invoke(new SoundFailure(soundId, File.Exists(path) ? "can't be read. The file may be damaged." : "can't play, because its file is missing."));
            return;
        }

        var voice = new SoundVoice(soundId, file, Math.Clamp(volume, 0, 1), () => _wake.Set());
        try
        {
            _output ??= OpenOutput();
        }
        catch (Exception ex)
        {
            voice.Dispose();
            Trace.TraceWarning($"Could not open the output for sounds: {ex}");
            Failed?.Invoke(new SoundFailure(null, ExplainOutput(ex)));
            return;
        }

        _voices.Add(voice);
        _mixer.AddMixerInput(voice);
    }

    private void StopVoices(string soundId)
    {
        foreach (var voice in _voices.Where(voice => voice.SoundId == soundId))
            voice.Stop();
    }

    private void RemoveEnded()
    {
        foreach (var voice in _voices.Where(voice => voice.IsOver).ToList())
        {
            _voices.Remove(voice);
            voice.Dispose();
            if (voice.Problem is not { } problem)
                continue;

            Trace.TraceWarning($"A sound stopped early: {problem}");
            Failed?.Invoke(new SoundFailure(voice.SoundId, "stopped early. The file may be damaged."));
        }
    }

    private void PublishPlaying()
    {
        var playing = _voices.Where(voice => voice is { IsStopping: false, IsOver: false }).Select(voice => voice.SoundId).ToHashSet();
        if (playing.SetEquals(_playing))
            return;

        _playing = playing;
        PlayingChanged?.Invoke(playing);
    }

    // ---- The output ----

    private void CheckOutput()
    {
        var devicesChanged = _devicesChanged;
        _devicesChanged = false;
        if (_output is null)
            return;

        if (_voices.Count > 0)
            _lastUsed = DateTime.UtcNow;
        else if (DateTime.UtcNow - _lastUsed > CloseAfter)
        {
            CloseOutput();
            return;
        }

        // Follow the Windows default. The sounds go on where they were.
        if (!_output.HasEnded && !(devicesChanged && FindDefaultId() != _output.DeviceId))
            return;

        CloseOutput();
        if (_voices.Count == 0)
            return;

        try
        {
            _output = OpenOutput();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Could not switch the output for sounds: {ex}");
            GiveUp(ExplainOutput(ex));
        }
    }

    private static string ExplainOutput(Exception problem) => problem is NoOutputException
        ? "No speakers or headphones found. Connect one to play sounds."
        : "Zonix can't use your speakers right now. Another app may be using them alone.";

    private string? FindDefaultId()
    {
        var devices = _finder.Find(DataFlow.Render);
        foreach (var device in devices)
            device.Device.Dispose();
        return devices.FirstOrDefault(device => device.IsDefault)?.Id;
    }

    private Output OpenOutput()
    {
        var devices = _finder.Find(DataFlow.Render);
        var wanted = devices.FirstOrDefault(device => device.IsDefault);
        foreach (var other in devices.Where(device => device != wanted))
            other.Device.Dispose();

        _lastUsed = DateTime.UtcNow;
        return wanted is null ? throw new NoOutputException() : new Output(wanted, _mixer, () => _wake.Set());
    }

    private void CloseOutput()
    {
        try
        {
            _output?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Sound cleanup: {ex.Message}"); // The device is probably gone already.
        }

        _output = null;
    }

    private void GiveUp(string message)
    {
        CloseEverything();
        Failed?.Invoke(new SoundFailure(null, message));
    }

    private void CloseEverything()
    {
        CloseOutput(); // First, so nothing reads the files any more.
        _mixer.RemoveAllMixerInputs();
        foreach (var voice in _voices)
            voice.Dispose();
        _voices.Clear();
    }

    private sealed class NoOutputException() : Exception("There is no default output device.");

    private sealed class Output : IDisposable
    {
        private readonly MMDevice _device;
        private readonly WasapiOut _player;
        private volatile bool _hasEnded;

        public Output(FoundDevice found, ISampleProvider sound, Action ended)
        {
            DeviceId = found.Id;
            _device = found.Device;
            try
            {
                _player = new WasapiOut(_device, AudioClientShareMode.Shared, useEventSync: true, BufferMilliseconds);
            }
            catch
            {
                _device.Dispose();
                throw;
            }

            try
            {
                _player.PlaybackStopped += (_, e) =>
                {
                    if (e.Exception is not null)
                        Trace.TraceWarning($"The output for sounds stopped: {e.Exception.Message}");
                    _hasEnded = true;
                    ended();
                };
                _player.Init(sound);
                _player.Play();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public string DeviceId { get; }

        /// <summary>True when it stopped by itself, for example because the device was unplugged.</summary>
        public bool HasEnded => _hasEnded;

        public void Dispose()
        {
            try
            {
                _player.Dispose();
            }
            finally
            {
                _device.Dispose();
            }
        }
    }
}
