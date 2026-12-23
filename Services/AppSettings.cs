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

    /// <summary>Which accent color each device has, so a zone keeps its color.</summary>
    public Dictionary<string, int> ZoneColors { get; set; } = [];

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

        if (Profiles.All(p => p.Name != ActiveProfile))
            ActiveProfile = Profiles[0].Name;
        return this;
    }
}
