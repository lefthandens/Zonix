using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NVorbis;

namespace Zonix.Audio;

/// <summary>
/// An opened sound file. Whatever the file contains, it reads as 48 kHz stereo, so all sounds can be mixed.
/// </summary>
public sealed class SoundFile : ISampleProvider, IDisposable
{
    public const int SampleRate = 48000;

    private readonly IDisposable _reader;
    private readonly LoopingSamples _loop;
    private readonly ISampleProvider _samples;

    private SoundFile(IDisposable reader, ISampleProvider samples, Action rewind, TimeSpan duration)
    {
        _reader = reader;
        _loop = new LoopingSamples(samples, rewind);
        Duration = duration;
        ISampleProvider stereo = samples.WaveFormat.Channels == 2 ? _loop : new StereoSamples(_loop);
        _samples = stereo.WaveFormat.SampleRate == SampleRate ? stereo : new WdlResamplingSampleProvider(stereo, SampleRate);
    }

    /// <summary>The kinds of files that can be imported.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".mp3", ".wav", ".flac", ".ogg"];

    public static bool IsSupported(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public TimeSpan Duration { get; }

    /// <summary>Goes back to the start at the end of the file. Can be changed while it plays.</summary>
    public bool IsLooping { get => _loop.IsLooping; set => _loop.IsLooping = value; }

    public WaveFormat WaveFormat => _samples.WaveFormat;

    /// <summary>Windows reads MP3, WAV and FLAC. It can't always read OGG, so NVorbis does that.</summary>
    public static SoundFile Open(string path)
    {
        if (Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase))
        {
            var vorbis = new VorbisReader(path);
            return new SoundFile(vorbis, new VorbisSamples(vorbis), () => vorbis.SamplePosition = 0, vorbis.TotalTime);
        }

        var reader = new MediaFoundationReader(path, new() { RequestFloatOutput = true });
        try
        {
            return new SoundFile(reader, reader.ToSampleProvider(), () => reader.Position = 0, reader.TotalTime);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    /// <summary>Always fills the whole buffer until the end of the file. Less means the sound is over.</summary>
    public int Read(float[] buffer, int offset, int count)
    {
        var total = 0;
        while (total < count)
        {
            var read = _samples.Read(buffer, offset + total, count - total);
            if (read == 0)
                break;
            total += read;
        }

        return total;
    }

    public void Dispose() => _reader.Dispose();

    /// <summary>Joins the end to the start before anything else happens, so there is no gap.</summary>
    internal sealed class LoopingSamples(ISampleProvider source, Action rewind) : ISampleProvider
    {
        private volatile bool _isLooping;
        private bool _hasSound;

        public WaveFormat WaveFormat => source.WaveFormat;

        public bool IsLooping { get => _isLooping; set => _isLooping = value; }

        public int Read(float[] buffer, int offset, int count)
        {
            var read = source.Read(buffer, offset, count);
            if (read == 0 && _isLooping && _hasSound)
            {
                _hasSound = false; // An empty file must not go round forever.
                rewind();
                read = source.Read(buffer, offset, count);
            }

            _hasSound |= read > 0;
            return read;
        }
    }

    private sealed class VorbisSamples(VorbisReader reader) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(reader.SampleRate, reader.Channels);

        public int Read(float[] buffer, int offset, int count) => reader.ReadSamples(buffer, offset, count);
    }

    /// <summary>Plays mono on both sides, and folds surround sound into two.</summary>
    internal sealed class StereoSamples(ISampleProvider source) : ISampleProvider
    {
        private readonly int _channels = source.WaveFormat.Channels;
        private float[] _input = [];

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            var wanted = count / 2 * _channels;
            if (_input.Length < wanted)
                _input = new float[wanted];

            // Whole frames only, or left and right would swap.
            var read = 0;
            while (read < wanted)
            {
                var part = source.Read(_input, read, wanted - read);
                if (part == 0)
                    break;
                read += part;
            }

            var frames = read / _channels;
            for (var frame = 0; frame < frames; frame++)
            {
                var start = frame * _channels;
                var left = _input[start];
                var right = _channels == 1 ? left : _input[start + 1];
                if (_channels > 2)
                {
                    // The usual order is left, right, center, bass, back left, back right.
                    var center = _input[start + 2] * 0.7f;
                    left = (left + center + (_channels > 4 ? _input[start + 4] * 0.7f : 0)) / 2;
                    right = (right + center + (_channels > 5 ? _input[start + 5] * 0.7f : 0)) / 2;
                }

                buffer[offset + frame * 2] = left;
                buffer[offset + frame * 2 + 1] = right;
            }

            return frames * 2;
        }
    }
}
