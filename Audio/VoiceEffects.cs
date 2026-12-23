using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Zonix.Audio;

/// <summary>What happens to your voice on its way to the virtual microphone.</summary>
/// <param name="GateStart">Where the gate opens on the level meter, 0.0 to 1.0.</param>
public sealed record VoiceEffects(bool SuppressesNoise, bool HasGate, double GateStart);

/// <summary>
/// Silences the microphone while you don't speak. Works on pieces of 10 milliseconds,
/// and fades in and out so you hear no clicks.
/// </summary>
public sealed class NoiseGate
{
    /// <summary>Stay open this many pieces after the last loud one, so quiet word ends and short pauses are kept.</summary>
    private const int HoldPieces = 30;
    private const float OpenPerSample = 1f / (0.005f * VoiceChain.SampleRate);
    private const float ClosePerSample = 1f / (0.1f * VoiceChain.SampleRate);

    private int _hold;
    private float _gain;

    public bool IsOpen => _hold > 0;

    /// <param name="level">How loud the microphone is, as a place on the level meter.</param>
    /// <param name="start">Where the gate opens. Once open, a slightly lower level keeps it open.</param>
    public void Process(Span<float> piece, double level, double start)
    {
        if (level >= (IsOpen ? start - 0.05 : start))
            _hold = HoldPieces;
        else if (_hold > 0)
            _hold--;

        foreach (ref var sample in piece)
        {
            _gain = IsOpen ? Math.Min(1, _gain + OpenPerSample) : Math.Max(0, _gain - ClosePerSample);
            sample *= _gain;
        }
    }
}

/// <summary>Removes steady noise, such as fans, with the RNNoise library.</summary>
public sealed class NoiseSuppressor : IDisposable
{
    /// <summary>RNNoise expects the numbers of 16-bit sound, but as floats.</summary>
    private const float Scale = 32768;

    private readonly float[] _input = new float[VoiceChain.PieceLength];
    private readonly float[] _output = new float[VoiceChain.PieceLength];
    private nint _state;

    /// <summary>Fails when the library can't be loaded.</summary>
    public NoiseSuppressor()
    {
        if (rnnoise_get_frame_size() != VoiceChain.PieceLength)
            throw new NotSupportedException("This version of RNNoise works with another length.");

        _state = rnnoise_create(0);
        if (_state == 0)
            throw new InvalidOperationException("RNNoise did not start.");
    }

    public void Process(Span<float> piece)
    {
        ObjectDisposedException.ThrowIf(_state == 0, this);
        for (var i = 0; i < piece.Length; i++)
            _input[i] = piece[i] * Scale;
        rnnoise_process_frame(_state, _output, _input);
        for (var i = 0; i < piece.Length; i++)
            piece[i] = _output[i] / Scale;
    }

    public void Dispose()
    {
        if (_state != 0)
            rnnoise_destroy(_state);
        _state = 0;
    }

    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    private static extern int rnnoise_get_frame_size();

    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint rnnoise_create(nint model);

    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    private static extern void rnnoise_destroy(nint state);

    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    private static extern float rnnoise_process_frame(nint state, [Out] float[] output, [In] float[] input);
}

/// <summary>Takes recorded sound, cleans it, and keeps it ready for the output. One channel, 48 kHz.</summary>
public sealed class VoiceChain : ISampleProvider, IDisposable
{
    public const int SampleRate = 48000;

    /// <summary>10 milliseconds. RNNoise needs exactly this length.</summary>
    public const int PieceLength = 480;

    /// <summary>Collect this much before playing, so small delays make no gaps.</summary>
    private const int StartLength = PieceLength * 3;

    /// <summary>
    /// The two devices have their own clocks, so one is always slightly faster. When too much is waiting,
    /// skip the oldest part. Otherwise your voice would arrive later and later.
    /// </summary>
    private const int MostLength = PieceLength * 12;

    private readonly Lock _lock = new();
    private readonly Queue<float> _ready = new(MostLength + PieceLength);
    private readonly float[] _piece = new float[PieceLength];
    private readonly NoiseGate _gate = new();
    private NoiseSuppressor? _suppressor;
    private int _pieceFill;
    private bool _isFilling = true;
    private bool _hasSuppressorFailed;
    private volatile VoiceEffects _effects;
    private volatile bool _isGateOpen;

    public VoiceChain(VoiceEffects effects) => _effects = effects;

    /// <summary>Raised on the recording thread, once, when noise suppression can't be used. The voice goes on without it.</summary>
    public event Action<Exception>? SuppressorFailed;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 1);

    public VoiceEffects Effects { get => _effects; set => _effects = value; }

    public bool IsGateOpen => _isGateOpen;

    /// <summary>Adds recorded sound of any length. Always call it from the same thread.</summary>
    public void Add(ReadOnlySpan<float> recorded)
    {
        foreach (var sample in recorded)
        {
            _piece[_pieceFill++] = float.IsFinite(sample) ? Math.Clamp(sample, -1, 1) : 0;
            if (_pieceFill < PieceLength)
                continue;

            _pieceFill = 0;
            ProcessPiece();
            lock (_lock)
            {
                foreach (var ready in _piece)
                    _ready.Enqueue(ready);
                while (_ready.Count > MostLength)
                {
                    for (var i = _ready.Count - StartLength; i > 0; i--)
                        _ready.Dequeue();
                }
            }
        }
    }

    /// <summary>Called by the output. Gives silence while nothing is ready, so the output keeps running.</summary>
    public int Read(float[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            if (_isFilling && _ready.Count >= StartLength)
                _isFilling = false;
            for (var i = 0; i < count; i++)
            {
                if (!_isFilling && _ready.Count == 0)
                    _isFilling = true;
                buffer[offset + i] = _isFilling ? 0 : _ready.Dequeue();
            }
        }

        return count;
    }

    /// <summary>Only after recording has stopped.</summary>
    public void Dispose() => _suppressor?.Dispose();

    private void ProcessPiece()
    {
        var effects = _effects;
        var level = SoundLevel.ToPosition(SoundLevel.FindPeak(MemoryMarshal.AsBytes(_piece.AsSpan())));

        if (!effects.SuppressesNoise)
        {
            _suppressor?.Dispose();
            _suppressor = null;
        }
        else if (!_hasSuppressorFailed)
        {
            try
            {
                _suppressor ??= new NoiseSuppressor();
                _suppressor.Process(_piece);
            }
            catch (Exception ex)
            {
                _hasSuppressorFailed = true;
                SuppressorFailed?.Invoke(ex);
            }
        }

        // The gate listens to the level before noise suppression, because that is what the meter shows.
        _gate.Process(_piece, level, effects.HasGate ? effects.GateStart : double.NegativeInfinity);
        _isGateOpen = _gate.IsOpen;
    }
}
