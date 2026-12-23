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

/// <summary>How to play a sound.</summary>
/// <param name="Volume">0.0 to 1.0.</param>
/// <param name="DeviceId">Null means the Windows default, also when that changes while the sound plays.</param>
/// <param name="IsLooping">Start again at the end, until you stop it.</param>
public sealed record PlayOptions(float Volume, string? DeviceId, bool IsLooping);

/// <summary>Plays sound files. All methods return immediately; the real work happens on a background thread.</summary>
public interface ISoundPlayer : IDisposable
{
    /// <summary>Raised on the background thread, with the IDs of all sounds that are playing now.</summary>
    event Action<IReadOnlySet<string>>? PlayingChanged;

    /// <summary>Raised on the background thread.</summary>
    event Action<SoundFailure>? Failed;

    void Start();

    /// <summary>Plays from the beginning. Other sounds go on; the same sound starts again.</summary>
    void Play(string soundId, string path, PlayOptions options);

    void Stop(string soundId);

    void StopAll();

    /// <summary>Changes a sound that is playing.</summary>
    void SetVolume(string soundId, float volume);

    /// <summary>Changes a sound that is playing. Without looping, it plays to its end and stops.</summary>
    void SetLooping(string soundId, bool isLooping);

    /// <summary>Also plays every next sound on this device, for people in voice chat.</summary>
    /// <param name="deviceId">A virtual device, or null for nobody.</param>
    /// <param name="volume">0.0 to 1.0, on top of the volume of each sound.</param>
    void SetVoiceChat(string? deviceId, float volume);
}

/// <summary>
/// Mixes the playing sounds of each output device and sends them there. An output is open only while it is needed.
/// </summary>
public sealed class SoundPlayer : ISoundPlayer
{
    /// <summary>Keep an output open for a moment, so the next sound starts at once.</summary>
    private static readonly TimeSpan CloseAfter = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(500);
    private const int BufferMilliseconds = 60;

    private readonly IAudioDeviceService _finder;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly ConcurrentQueue<Action> _requests = new();
    private readonly List<Channel> _channels = [];

    private IReadOnlySet<string> _playing = new HashSet<string>();
    private string? _voiceChatId;
    private float _voiceChatVolume = 1;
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

    public void Play(string soundId, string path, PlayOptions options) => Request(() => PlayNow(soundId, path, options));

    public void Stop(string soundId) => Request(() => ForEachVoice(soundId, voice => voice.Stop()));

    public void StopAll() => Request(() => ForEachVoice(null, voice => voice.Stop()));

    public void SetVolume(string soundId, float volume) =>
        Request(() => ForEachVoice(soundId, voice => voice.Volume = Math.Clamp(volume, 0, 1)));

    public void SetLooping(string soundId, bool isLooping) => Request(() => ForEachVoice(soundId, voice =>
    {
        if (voice.Source is SoundFile file)
            file.IsLooping = isLooping;
    }));

    public void SetVoiceChat(string? deviceId, float volume) => Request(() =>
    {
        _voiceChatVolume = Math.Clamp(volume, 0, 1);
        foreach (var channel in _channels.Where(channel => channel.IsVoiceChat))
        {
            foreach (var voice in channel.Voices)
            {
                voice.Gain = _voiceChatVolume;
                if (channel.DeviceId != deviceId)
                    voice.Stop();
            }
        }

        _voiceChatId = deviceId;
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
                CheckOutputs();
                RemoveEnded();
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Sounds: {ex}");
                CloseEverything();
                Failed?.Invoke(new SoundFailure(null, "Zonix can't play sounds right now. Try again in a moment."));
            }

            PublishPlaying();
            if (!_stopping)
                _wake.WaitOne(_channels.Count == 0 ? Timeout.InfiniteTimeSpan : CheckInterval);
        }

        CloseEverything();
    }

    private void PlayNow(string soundId, string path, PlayOptions options)
    {
        ForEachVoice(soundId, voice => voice.Stop());

        string? playedOn;
        try
        {
            playedOn = AddVoice(soundId, path, options, options.DeviceId, isVoiceChat: false);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Could not play a sound: {ex}");
            Failed?.Invoke(ex is UnreadableSoundException
                ? new SoundFailure(soundId, File.Exists(path) ? "can't be read. The file may be damaged." : "can't play, because its file is missing.")
                : new SoundFailure(null, ExplainOutput(ex)));
            return;
        }

        // When you already hear it on the virtual device, others do too. Twice would only be louder.
        if (_voiceChatId is null || _voiceChatId == playedOn)
            return;

        try
        {
            AddVoice(soundId, path, options, _voiceChatId, isVoiceChat: true);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Could not send a sound to voice chat: {ex}");
            Failed?.Invoke(new SoundFailure(null, "Friends can't hear your sounds right now. The virtual device is missing, or another app uses it alone."));
        }
    }

    /// <summary>Returns the ID of the device it plays on.</summary>
    private string? AddVoice(string soundId, string path, PlayOptions options, string? deviceId, bool isVoiceChat)
    {
        SoundFile file;
        try
        {
            file = SoundFile.Open(path);
        }
        catch (Exception ex)
        {
            throw new UnreadableSoundException(ex);
        }

        file.IsLooping = options.IsLooping;
        var voice = new SoundVoice(
            soundId, file, Math.Clamp(options.Volume, 0, 1), () => _wake.Set(), isVoiceChat ? _voiceChatVolume : 1);
        try
        {
            var channel = FindChannel(deviceId, isVoiceChat);
            channel.Add(voice);
            return channel.Output?.DeviceId;
        }
        catch
        {
            voice.Dispose();
            throw;
        }
    }
    private Channel FindChannel(string? deviceId, bool isVoiceChat)
    {
        if (_channels.Find(channel => channel.DeviceId == deviceId && channel.IsVoiceChat == isVoiceChat) is { } open)
            return open;

        var added = new Channel(deviceId, isVoiceChat);
        try
        {
            added.Output = OpenOutput(added);
        }
        catch (NoOutputException) when (deviceId is not null && !isVoiceChat)
        {
            return FindChannel(null, false); // It was disconnected a moment ago.
        }

        _channels.Add(added);
        return added;
    }

    /// <param name="soundId">Null means all sounds.</param>
    private void ForEachVoice(string? soundId, Action<SoundVoice> action)
    {
        foreach (var voice in _channels.SelectMany(channel => channel.Voices).Where(voice => soundId is null || voice.SoundId == soundId))
            action(voice);
    }

    private void RemoveEnded()
    {
        foreach (var channel in _channels)
        {
            foreach (var voice in channel.Voices.Where(voice => voice.IsOver).ToList())
            {
                channel.Voices.Remove(voice);
                voice.Dispose();
                if (voice.Problem is not { } problem)
                    continue;

                Trace.TraceWarning($"A sound stopped early: {problem}");
                Failed?.Invoke(new SoundFailure(voice.SoundId, "stopped early. The file may be damaged."));
            }
        }
    }

    private void PublishPlaying()
    {
        var playing = _channels.SelectMany(channel => channel.Voices)
            .Where(voice => voice is { IsStopping: false, IsOver: false })
            .Select(voice => voice.SoundId)
            .ToHashSet();
        if (playing.SetEquals(_playing))
            return;

        _playing = playing;
        PlayingChanged?.Invoke(playing);
    }

    private void CloseEverything()
    {
        foreach (var channel in _channels)
            channel.Dispose();
        _channels.Clear();
    }

    // ---- Outputs ----

    private void CheckOutputs()
    {
        var devicesChanged = _devicesChanged;
        _devicesChanged = false;

        foreach (var channel in _channels.ToList())
        {
            if (channel.Voices.Count > 0)
                channel.LastUsed = DateTime.UtcNow;
            else if (DateTime.UtcNow - channel.LastUsed > CloseAfter)
            {
                Remove(channel);
                continue;
            }

            // Sounds on the Windows default follow it to another device, and go on where they were.
            var hasMoved = devicesChanged && channel.DeviceId is null && FindDefaultId() != channel.Output?.DeviceId;
            if (channel.Output is { HasEnded: false } && !hasMoved)
                continue;

            channel.CloseOutput();
            try
            {
                channel.Output = OpenOutput(channel);
            }
            catch (Exception ex)
            {
                // A sound you gave its own device, such as a headset, stops there. It must not suddenly come from your speakers.
                Trace.TraceWarning($"Could not open an output for sounds again: {ex}");
                var wasPlaying = channel.Voices.Count > 0;
                Remove(channel);
                if (wasPlaying)
                {
                    Failed?.Invoke(new SoundFailure(null, channel.DeviceId is not null && ex is NoOutputException
                        ? "A device was disconnected, so the sounds on it stopped."
                        : ExplainOutput(ex)));
                }
            }
        }
    }

    private void Remove(Channel channel)
    {
        channel.Dispose();
        _channels.Remove(channel);
    }

    private static string ExplainOutput(Exception problem) => problem is NoOutputException
        ? "No speakers or headphones found. Connect one to play sounds."
        : "Zonix can't use this output right now. Another app may be using it alone.";

    private string? FindDefaultId()
    {
        var devices = _finder.Find(DataFlow.Render);
        foreach (var device in devices)
            device.Device.Dispose();
        return devices.FirstOrDefault(device => device.IsDefault)?.Id;
    }

    private Output OpenOutput(Channel channel)
    {
        var devices = _finder.Find(DataFlow.Render);
        var wanted = devices.FirstOrDefault(device => channel.DeviceId is null ? device.IsDefault : device.Id == channel.DeviceId);
        foreach (var other in devices.Where(device => device != wanted))
            other.Device.Dispose();

        return wanted is null ? throw new NoOutputException() : new Output(wanted, channel.Mixer, () => _wake.Set());
    }

    private sealed class UnreadableSoundException(Exception problem) : Exception("The sound can't be read.", problem);

    private sealed class NoOutputException() : Exception("The output device is not connected.");

    /// <summary>The sounds that play on one device, or on the Windows default for a null ID.</summary>
    private sealed class Channel(string? deviceId, bool isVoiceChat) : IDisposable
    {
        public string? DeviceId { get; } = deviceId;

        /// <summary>True for the copy that others hear.</summary>
        public bool IsVoiceChat { get; } = isVoiceChat;

        public MixingSampleProvider Mixer { get; } =
            new(WaveFormat.CreateIeeeFloatWaveFormat(SoundFile.SampleRate, 2)) { ReadFully = true };

        public List<SoundVoice> Voices { get; } = [];

        public Output? Output { get; set; }

        public DateTime LastUsed { get; set; } = DateTime.UtcNow;

        public void Add(SoundVoice voice)
        {
            Voices.Add(voice);
            Mixer.AddMixerInput(voice);
        }

        public void CloseOutput()
        {
            try
            {
                Output?.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"Sound cleanup: {ex.Message}"); // The device is probably gone already.
            }

            Output = null;
        }

        public void Dispose()
        {
            CloseOutput(); // First, so nothing reads the files any more.
            Mixer.RemoveAllMixerInputs();
            foreach (var voice in Voices)
                voice.Dispose();
        }
    }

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
                        Trace.TraceWarning($"An output for sounds stopped: {e.Exception.Message}");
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
