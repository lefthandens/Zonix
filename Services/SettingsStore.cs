using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zonix.Services;

/// <summary>Loads and saves settings as JSON in %AppData%\Zonix.</summary>
public sealed class SettingsStore : IDisposable
{
    /// <summary>Set this to a folder to keep test settings away from your real ones.</summary>
    private const string FolderVariable = "ZONIX_SETTINGS_FOLDER";

    /// <summary>Dragging a slider changes settings many times a second. Write only after it goes quiet.</summary>
    private static readonly TimeSpan WriteDelay = TimeSpan.FromMilliseconds(500);

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly Timer _timer;
    private readonly Lock _lock = new();
    private string? _pending;
    private bool _canWrite = true;

    public SettingsStore(string? folder = null)
    {
        folder ??= Environment.GetEnvironmentVariable(FolderVariable);
        if (string.IsNullOrWhiteSpace(folder))
            folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Zonix");

        _path = Path.Combine(folder, "settings.json");
        _timer = new Timer(_ => WritePending());
        Current = Load().Repair();
    }

    public AppSettings Current { get; }

    /// <summary>Saves shortly. Call <see cref="Dispose"/> when closing, so the last change is not lost.</summary>
    public void Save()
    {
        lock (_lock)
            _pending = JsonSerializer.Serialize(Current, Options);
        _timer.Change(WriteDelay, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        _timer.Dispose();
        WritePending();
    }

    private void WritePending()
    {
        lock (_lock)
        {
            if (_pending is null || !_canWrite)
                return;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

                // Write a new file first, then swap it in. A crash halfway can't damage the old settings.
                var temporary = _path + ".tmp";
                File.WriteAllText(temporary, _pending);
                File.Move(temporary, _path, overwrite: true);
                _pending = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep the change; the next save tries again.
                Trace.TraceError($"Settings were not saved: {ex.Message}");
            }
        }
    }

    private AppSettings Load()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return File.Exists(_path)
                    ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Options) ?? new AppSettings()
                    : new AppSettings();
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
                // Another program, such as a backup, may be holding the file for a moment.
                if (attempt < 4)
                {
                    Thread.Sleep(100);
                    continue;
                }

                // The settings are probably fine but can't be read. Never replace them with defaults.
                Trace.TraceError($"Settings were not read and will not be saved this time: {ex.Message}");
                _canWrite = false;
                return new AppSettings();
            }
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
