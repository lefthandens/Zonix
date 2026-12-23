namespace Zonix.Audio;

/// <summary>
/// Reads and controls the Windows microphones. Volume and mute belong to Windows, so they count for every app
/// that uses the microphone. All methods return immediately; the real work happens on a background thread.
/// </summary>
public interface IMicrophoneService : IDisposable
{
    /// <summary>Raised on the background thread when microphones, volumes or mutes change.</summary>
    event Action<MicrophoneSnapshot>? SnapshotChanged;

    void Start();

    /// <summary>
    /// Turn on while the microphones are on screen. Otherwise Zonix only reacts to devices that come and go.
    /// </summary>
    bool IsWatching { get; set; }

    /// <summary>
    /// The microphone to measure, or null for none. Measuring opens the microphone, so Windows shows that it is
    /// in use. The sound is only measured: never kept, saved or sent.
    /// </summary>
    string? MeasuredId { get; set; }

    /// <summary>The loudest moment since the last call, 0.0 to 1.0. Safe to call from any thread.</summary>
    float TakeLevel();

    void SetVolume(string id, float volume);

    void SetMute(string id, bool isMuted);
}
