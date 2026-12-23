namespace Zonix.Services;

/// <summary>The settings file, settings.json.</summary>
public sealed class SettingsStore(string? folder = null)
    : JsonStore<AppSettings>(folder, "settings.json", settings => settings.Repair());
