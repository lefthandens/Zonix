namespace Zonix.Profiles;

/// <summary>A named set of choices, such as Gaming or Work.</summary>
public sealed class Profile
{
    public string Name { get; set; } = "";

    /// <summary>The shortcut that switches to this profile, for example "Ctrl+Alt+1".</summary>
    public string? Hotkey { get; set; }

    /// <summary>What to do with each app, by app key.</summary>
    public Dictionary<string, AppRule> Rules { get; set; } = [];

    /// <summary>The ID of the SoundDeck collection this profile shows, or empty for all sounds. Null when it never showed one.</summary>
    public string? SoundCollection { get; set; }

    /// <summary>Missing only in files from older versions, until they are repaired.</summary>
    public MicSettings Mic { get; set; } = null!;
}

/// <summary>What Zonix remembers about one app. Anything left empty is something you never changed.</summary>
public sealed record AppRule
{
    public string AppName { get; init; } = "";

    public RuleDevice? Device { get; init; }

    /// <summary>0 to 100.</summary>
    public int? Volume { get; init; }

    public bool? IsMuted { get; init; }
}

/// <param name="Id">Null means System Default.</param>
/// <param name="Name">Used to recognize the device if Windows gives it a new ID, for example after a driver update.</param>
public sealed record RuleDevice(string? Id, string Name);
