namespace Zonix.Audio;

/// <summary>One app on one output device. All its audio sessions are combined.</summary>
/// <param name="Key">Stable identity: the packaged-app ID, or the full path of the program file.</param>
/// <param name="IconSource">What to load the icon from: a program path or a shell path. Null for system sounds.</param>
/// <param name="Volume">0.0 to 1.0.</param>
/// <param name="RoutedDeviceId">The device chosen for this app, or null for System Default.</param>
/// <param name="IgnoresRoute">True when the app keeps playing on a different device than the chosen one.</param>
public sealed record AppSnapshot(
    string Key,
    string Name,
    string? IconSource,
    bool IsSystemSounds,
    float Volume,
    bool IsMuted,
    string? RoutedDeviceId,
    bool IgnoresRoute);

/// <summary>One active output device and the apps that have a sound session on it.</summary>
/// <param name="IsCallDefault">The device Windows uses for calls.</param>
/// <param name="IsMuted">True when the whole device is muted, in Zonix or in Windows.</param>
public sealed record ZoneSnapshot(
    string DeviceId,
    string Name,
    string HardwareName,
    bool IsDefault,
    IReadOnlyList<AppSnapshot> Apps,
    bool IsMuted = false,
    bool IsCallDefault = false)
{
    /// <summary>The name Windows shows, such as "Speakers (Realtek(R) Audio)".</summary>
    public string FullName => $"{Name} ({HardwareName})";
}

/// <summary>Everything the mixer knows at one moment. It never changes after it is created.</summary>
/// <param name="Error">A message for the user when Windows audio could not be read; otherwise null.</param>
public sealed record MixerSnapshot(IReadOnlyList<ZoneSnapshot> Zones, string? Error)
{
    public bool HasSameContentAs(MixerSnapshot? other) =>
        other is not null
        && Error == other.Error
        && Zones.Count == other.Zones.Count
        && Zones.Zip(other.Zones).All(pair =>
            pair.First with { Apps = pair.Second.Apps } == pair.Second
            && pair.First.Apps.SequenceEqual(pair.Second.Apps));
}

/// <summary>An app that could not be moved.</summary>
/// <param name="DeviceId">Where it should have gone. Null means System Default.</param>
/// <param name="Message">An explanation for the user.</param>
public sealed record RoutingFailure(string AppKey, string? DeviceId, string Message);

/// <summary>Identifies one app on one device.</summary>
public readonly record struct AppOnDevice(string DeviceId, string AppKey);
