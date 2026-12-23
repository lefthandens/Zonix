using NAudio.Wave;

namespace Zonix.Audio;

/// <summary>One sound that is playing. Changes volume and stops without clicks.</summary>
/// <param name="gain">Multiplies the volume, for sounds that others hear softer than you do.</param>
/// <param name="ended">Called on the playback thread when it is over.</param>
internal sealed class SoundVoice(string soundId, ISampleProvider source, float volume, Action ended, float gain = 1) : ISampleProvider, IDisposable
{
    private float _current = volume * gain;
    private volatile float _volume = volume;
    private volatile float _gain = gain;
    private volatile bool _isStopping;
    private volatile bool _isOver;

    public string SoundId { get; } = soundId;

    public ISampleProvider Source => source;

    public WaveFormat WaveFormat => source.WaveFormat;

    public float Volume { get => _volume; set => _volume = value; }

    public float Gain { get => _gain; set => _gain = value; }

    public bool IsStopping => _isStopping;

    /// <summary>True when the file will not be read any more, so it can be closed.</summary>
    public bool IsOver => _isOver;

    /// <summary>Why it ended early, or null.</summary>
    public Exception? Problem { get; private set; }

    public void Stop() => _isStopping = true;

    public int Read(float[] buffer, int offset, int count)
    {
        if (_isOver)
            return 0;

        var isLast = _isStopping;
        int read;
        try
        {
            read = source.Read(buffer, offset, count);
        }
        catch (Exception ex)
        {
            // One damaged file must not silence the other sounds.
            Problem = ex;
            read = 0;
        }

        // Go to the new volume little by little. A sudden jump would click.
        var target = isLast ? 0 : _volume * _gain;
        var step = read == 0 ? 0 : (target - _current) / read;
        for (var i = 0; i < read; i++)
            buffer[offset + i] *= _current += step;
        _current = target;

        if (isLast || read < count)
        {
            _isOver = true;
            ended();
        }

        return read;
    }

    public void Dispose() => (source as IDisposable)?.Dispose();
}
