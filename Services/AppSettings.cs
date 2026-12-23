using Zonix.Hotkeys;
using Zonix.Profiles;

namespace Zonix.Services;

public enum AppTheme
{
    Windows,
    Light,
    Dark,
}

/// <summary>Everything Zonix remembers between runs.</summary>
public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.Windows;

    public bool MinimizeToTray { get; set; } = true;

    /// <summary>The message about the tray is shown once.</summary>
    public bool TrayHintShown { get; set; }

    /// <summary>For example "Ctrl+Alt+M". Each profile has its own shortcut too.</summary>
    public string? MuteHotkey { get; set; }

    /// <summary>Stops all SoundDeck sounds. May be a single F key, such as "F10".</summary>
    public string? StopSoundsHotkey { get; set; }

    /// <summary>Which accent color each device has, so a zone keeps its color.</summary>
    public Dictionary<string, int> ZoneColors { get; set; } = [];

    /// <summary>The microphone MicZone controls. Null means the Windows default.</summary>
    public RuleDevice? Microphone { get; set; }

    /// <summary>The Chrome extension must know this code before Zonix listens to it.</summary>
    public string BrowserPairingCode { get; set; } = "";

    public string ActiveProfile { get; set; } = "";

    public List<Profile> Profiles { get; set; } = [];

    /// <summary>
    /// Repairs anything missing or impossible, for example after someone edited the file by hand.
    /// Afterwards there is always at least one profile, names are unique, and one profile is active.
    /// </summary>
    public AppSettings Repair()
    {
        ZoneColors ??= [];
        if (string.IsNullOrWhiteSpace(Microphone?.Id) || string.IsNullOrWhiteSpace(Microphone.Name))
            Microphone = null;
        Profiles = (Profiles ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p?.Name))
            .DistinctBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (Profiles.Count == 0)
            Profiles = [new() { Name = "Everyday" }, new() { Name = "Gaming" }, new() { Name = "Work" }, new() { Name = "Music" }];

        foreach (var profile in Profiles)
        {
            profile.Rules = (profile.Rules ?? [])
                .Where(rule => rule.Value is not null)
                .ToDictionary(rule => rule.Key, rule => rule.Value with
                {
                    AppName = string.IsNullOrWhiteSpace(rule.Value.AppName) ? rule.Key : rule.Value.AppName,
                    Volume = rule.Value.Volume is { } volume ? Math.Clamp(volume, 0, 100) : null,
                });
        }

        // Every shortcut must be usable, and used only once.
        var used = new HashSet<Hotkey>();
        string? RepairHotkey(string? text, bool allowsSimple = false) =>
            Hotkey.Parse(text, allowsSimple) is { } hotkey && used.Add(hotkey) ? hotkey.ToString() : null;
        MuteHotkey = RepairHotkey(MuteHotkey);
        StopSoundsHotkey = RepairHotkey(StopSoundsHotkey, allowsSimple: true);
        foreach (var profile in Profiles)
            profile.Hotkey = RepairHotkey(profile.Hotkey);

        if (Profiles.All(p => p.Name != ActiveProfile))
            ActiveProfile = Profiles[0].Name;
        return this;
    }
}
