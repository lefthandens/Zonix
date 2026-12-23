namespace Zonix.Audio;

/// <summary>
/// Reads and controls Windows app volumes. All methods return immediately;
/// the real work happens on a background thread.
/// </summary>
public interface IAudioMixerService : IDisposable
{
    /// <summary>Raised on the background audio thread when devices, apps, volumes or mutes change.</summary>
    event Action<MixerSnapshot>? SnapshotChanged;

    /// <summary>Raised on the background audio thread when an app could not be moved.</summary>
    event Action<RoutingFailure>? RoutingFailed;

    /// <summary>Latest sound level (0.0 to 1.0) of each app. Safe to read from any thread.</summary>
    IReadOnlyDictionary<AppOnDevice, float> Levels { get; }

    /// <summary>Turn off while the window is hidden, to save CPU.</summary>
    bool MetersEnabled { get; set; }

    void Start();

    void SetVolume(AppOnDevice app, float volume);

    void SetMute(AppOnDevice app, bool isMuted);

    /// <summary>Mutes every device. Unmuting leaves devices alone that were already muted before.</summary>
    void SetAllMuted(bool isMuted);

    /// <summary>Moves an app to another device. Null means System Default.</summary>
    void MoveApp(AppOnDevice app, string? deviceId);
}
