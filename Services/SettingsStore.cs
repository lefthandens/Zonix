using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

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
}

/// <summary>Loads and saves settings as JSON in %AppData%\Zonix.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;

    public SettingsStore(string? folder = null)
    {
        folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Zonix");
        _path = Path.Combine(folder, "settings.json");
        Current = Load();
    }

    public AppSettings Current { get; }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

            // Write a new file first, then swap it in. A crash halfway can't damage the old settings.
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(Current, Options));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError($"Settings were not saved: {ex.Message}");
        }
    }

    private AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path))
                return new AppSettings();

            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Options) ?? new AppSettings();
            settings.ZoneColors ??= [];
            return settings;
        }
        catch (JsonException ex)
        {
            // Keep the damaged file for a look later, and start with defaults.
            Trace.TraceError($"Settings file is damaged: {ex.Message}");
            TryKeepDamagedFile();
            return new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError($"Settings were not read: {ex.Message}");
            return new AppSettings();
        }
    }

    private void TryKeepDamagedFile()
    {
        try
        {
            File.Move(_path, _path + ".damaged", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not set the damaged file aside: {ex.Message}");
        }
    }
}