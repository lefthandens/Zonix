using Zonix.Audio;
using Zonix.Hotkeys;

namespace Zonix.Profiles;

/// <summary>What a profile remembers about the microphone. It never changes after it is created, so profiles can share it.</summary>
public sealed record MicSettings
{
    public const int NormalGateLevel = 25;

    /// <summary>The microphone MicZone controls. Null means the Windows default.</summary>
    public RuleDevice? Device { get; init; }

    /// <summary>0 to 100. Null means you never changed it in this profile.</summary>
    public int? Volume { get; init; }

    public TalkMode TalkMode { get; init; }

    /// <summary>One key, such as "V".</summary>
    public string? TalkKey { get; init; }

    public bool SuppressesNoise { get; init; }

    public bool HasGate { get; init; }

    /// <summary>Where the gate opens on the level meter, 0 to 100.</summary>
    public int GateLevel { get; init; } = NormalGateLevel;

    /// <summary>Removes anything impossible, for example after someone edited the file by hand.</summary>
    public MicSettings Repair() => this with
    {
        Device = string.IsNullOrWhiteSpace(Device?.Id) || string.IsNullOrWhiteSpace(Device.Name) ? null : Device,
        Volume = Volume is { } volume ? Math.Clamp(volume, 0, 100) : null,
        TalkMode = Enum.IsDefined(TalkMode) ? TalkMode : TalkMode.Off,
        TalkKey = Hotkey.ParseSingleKey(TalkKey)?.ToString(),
        GateLevel = Math.Clamp(GateLevel, 0, 100),
    };
}
