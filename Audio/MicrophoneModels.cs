using System.Runtime.InteropServices;

namespace Zonix.Audio;

/// <summary>One connected microphone, as Windows has it now.</summary>
/// <param name="IsCallDefault">The microphone Windows uses for calls.</param>
/// <param name="Volume">0.0 to 1.0.</param>
public sealed record Microphone(
    string Id,
    string Name,
    string HardwareName,
    bool IsDefault,
    bool IsCallDefault,
    bool IsBluetooth,
    float Volume,
    bool IsMuted)
{
    /// <summary>The name Windows shows, such as "Microphone Array (Realtek(R) Audio)".</summary>
    public string FullName => $"{Name} ({HardwareName})";
}

/// <summary>All microphones at one moment. It never changes after it is created.</summary>
/// <param name="Error">A message for the user when Windows audio could not be read; otherwise null.</param>
/// <param name="MeterError">A message for the user when only the level could not be measured; otherwise null.</param>
public sealed record MicrophoneSnapshot(IReadOnlyList<Microphone> Microphones, string? Error, string? MeterError)
{
    public bool HasSameContentAs(MicrophoneSnapshot? other) =>
        other is not null
        && Error == other.Error
        && MeterError == other.MeterError
        && Microphones.SequenceEqual(other.Microphones);
}

public enum LevelState
{
    Silent,
    Low,
    Normal,
    High,
}

/// <summary>Turns raw sound into what a level meter shows.</summary>
public static class SoundLevel
{
    /// <summary>The left end of the meter, in decibels. The right end is 0, the loudest a microphone can record.</summary>
    private const double Quietest = -60;

    private const double LowFrom = -50;
    private const double NormalFrom = -30;
    private const double HighFrom = -6;

    /// <summary>Where the colors change on the meter, 0.0 to 1.0.</summary>
    public static double NormalStart { get; } = ToPosition(NormalFrom);

    public static double HighStart { get; } = ToPosition(HighFrom);

    /// <summary>The loudest moment in a piece of recorded sound, 0.0 to 1.0.</summary>
    /// <param name="recorded">32-bit float samples.</param>
    public static float FindPeak(ReadOnlySpan<byte> recorded)
    {
        var peak = 0f;
        foreach (var sample in MemoryMarshal.Cast<byte, float>(recorded))
            peak = Math.Max(peak, float.IsFinite(sample) ? Math.Abs(sample) : 0);
        return Math.Min(peak, 1);
    }

    /// <summary>Where a peak belongs on the meter, 0.0 to 1.0. Uses decibels, because that is how ears work.</summary>
    public static double ToPosition(float peak) => ToPosition(ToDecibels(peak));

    public static LevelState Judge(float peak) => ToDecibels(peak) switch
    {
        >= HighFrom => LevelState.High,
        >= NormalFrom => LevelState.Normal,
        >= LowFrom => LevelState.Low,
        _ => LevelState.Silent,
    };

    private static double ToPosition(double decibels) => Math.Clamp(1 - decibels / Quietest, 0, 1);

    private static double ToDecibels(float peak) => peak <= 0 ? double.NegativeInfinity : 20 * Math.Log10(peak);
}
