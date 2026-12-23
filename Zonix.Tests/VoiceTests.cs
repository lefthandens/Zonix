using Zonix.Audio;
using Zonix.ViewModels;

namespace Zonix.Tests;

public sealed class VoiceTests
{
    private static readonly VoiceEffects None = new(false, false, 0);

    /// <summary>A tone. A loudness of 0.1 is at two thirds of the level meter.</summary>
    private static float[] MakeTone(float loudness, int pieces) =>
        Enumerable.Range(0, pieces * VoiceChain.PieceLength)
            .Select(i => loudness * MathF.Sin(2 * MathF.PI * 440 * i / VoiceChain.SampleRate))
            .ToArray();

    private static float[] MakeNoise(float loudness, int pieces)
    {
        var random = new Random(1);
        return Enumerable.Range(0, pieces * VoiceChain.PieceLength).Select(_ => (random.NextSingle() * 2 - 1) * loudness).ToArray();
    }

    /// <summary>Sends sound through in uneven parts, like Windows does, and reads just as much back each time.</summary>
    private static float[] Send(VoiceChain chain, float[] sound)
    {
        var heard = new float[sound.Length];
        for (var start = 0; start < sound.Length; start += 700)
        {
            var length = Math.Min(700, sound.Length - start);
            chain.Add(sound.AsSpan(start, length));
            chain.Read(heard, start, length);
        }

        return heard;
    }

    private static double GetLoudness(IEnumerable<float> sound) => Math.Sqrt(sound.Average(sample => (double)sample * sample));

    [Fact]
    public void Without_effects_the_voice_stays_the_same()
    {
        using var chain = new VoiceChain(None);
        var tone = MakeTone(0.1f, 100);
        var heard = Send(chain, tone);
        var delay = Array.FindIndex(heard, sample => sample != 0) - Array.FindIndex(tone, sample => sample != 0);
        Assert.InRange(delay, 1, VoiceChain.SampleRate / 20); // Below 50 milliseconds.
        for (var i = 4800; i < tone.Length - delay; i++)
            Assert.Equal(tone[i], heard[i + delay], 0.0001f);
    }

    [Fact]
    public void Very_quiet_sound_is_kept_without_a_gate()
    {
        using var chain = new VoiceChain(None);
        Assert.True(GetLoudness(Send(chain, MakeTone(0.0005f, 100))[9600..]) > 0.0003); // Below the end of the level meter.
    }

    [Fact]
    public void The_delay_does_not_grow_when_the_output_is_slower()
    {
        using var chain = new VoiceChain(None);
        chain.Add(MakeTone(0.1f, 500)); // Five seconds that nobody read.
        var buffer = new float[48000];
        chain.Read(buffer, 0, buffer.Length);
        Assert.InRange(Array.FindLastIndex(buffer, sample => sample != 0), 1, VoiceChain.PieceLength * 12);
    }

    [Fact]
    public void An_empty_buffer_gives_silence()
    {
        using var chain = new VoiceChain(None);
        var buffer = Enumerable.Repeat(1f, 960).ToArray();
        Assert.Equal(960, chain.Read(buffer, 0, 960));
        Assert.All(buffer, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void The_gate_lets_speech_through_and_silences_the_room()
    {
        using var chain = new VoiceChain(new VoiceEffects(false, true, 0.5)); // Opens at -30 dB.
        Assert.All(Send(chain, MakeTone(0.01f, 100)), sample => Assert.Equal(0, sample));
        Assert.False(chain.IsGateOpen);

        Assert.InRange(GetLoudness(Send(chain, MakeTone(0.1f, 100))[9600..]), 0.069, 0.072);
        Assert.True(chain.IsGateOpen);

        // It closes after the hold time and a short fade, not at once.
        var after = Send(chain, MakeTone(0.01f, 100));
        Assert.True(GetLoudness(after[4800..9600]) > 0.006);
        Assert.All(after[28800..], sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void Noise_suppression_removes_steady_noise()
    {
        var noise = MakeNoise(0.05f, 500);
        using var chain = new VoiceChain(new VoiceEffects(true, false, 0));
        Exception? problem = null;
        chain.SuppressorFailed += ex => problem = ex;
        var heard = Send(chain, noise);
        Assert.Null(problem);
        Assert.InRange(GetLoudness(heard[96000..]), 0, GetLoudness(noise[96000..]) / 4); // At least 12 dB less.
    }

    [Fact]
    public void A_virtual_cable_is_hidden_until_sound_goes_there()
    {
        var cable = new ZoneSnapshot("c", "CABLE Input", "VB-Audio Virtual Cable", false, []);
        Assert.False(MainViewModel.IsUseful(cable, hasTabs: false));
        Assert.False(MainViewModel.IsUseful(cable with { Apps = [MakeApp(isSystemSounds: true)] }, hasTabs: false));

        Assert.True(MainViewModel.IsUseful(cable with { IsDefault = true }, hasTabs: false));
        Assert.True(MainViewModel.IsUseful(cable with { Apps = [MakeApp(isSystemSounds: false)] }, hasTabs: false));
        Assert.True(MainViewModel.IsUseful(cable, hasTabs: true));
        Assert.True(MainViewModel.IsUseful(new ZoneSnapshot("s", "Speakers", "Realtek", false, []), hasTabs: false));
    }

    private static AppSnapshot MakeApp(bool isSystemSounds) => new("a", "a", null, isSystemSounds, 1f, false, null, false);

    [Theory]
    [InlineData("CABLE Input (VB-Audio Virtual Cable)", true)]
    [InlineData("Voicemeeter Input (VB-Audio Voicemeeter VAIO)", true)]
    [InlineData("Line 1 (Virtual Audio Cable)", true)]
    [InlineData("Speakers (Realtek(R) Audio)", false)]
    [InlineData("Headphones (UGREEN)", false)]
    public void Virtual_devices_are_recognized(string name, bool isVirtual) =>
        Assert.Equal(isVirtual, VirtualDevice.IsVirtual(name));
}
