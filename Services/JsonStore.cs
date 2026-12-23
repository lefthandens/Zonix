using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zonix.Services;

/// <summary>Loads and saves one JSON file in %AppData%\Zonix.</summary>
public abstract class JsonStore<T> : IDisposable where T : class, new()
{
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

    protected JsonStore(string? folder, string fileName, Func<T, T> repair)
    {
        _path = Path.Combine(folder ?? AppFolders.Settings, fileName);
        _timer = new Timer(_ => WritePending());
        Current = repair(Load());
    }

    public T Current { get; }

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
                Trace.TraceError($"{Path.GetFileName(_path)} was not saved: {ex.Message}");
            }
        }
    }

    private T Load()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return File.Exists(_path)
                    ? JsonSerializer.Deserialize<T>(File.ReadAllText(_path), Options) ?? new T()
                    : new T();
            }
            catch (JsonException ex)
            {
                // Keep the damaged file for a look later, and start with defaults.
                Trace.TraceError($"{Path.GetFileName(_path)} is damaged: {ex.Message}");
                TryKeepDamagedFile();
                return new T();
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
                Trace.TraceError($"{Path.GetFileName(_path)} was not read and will not be saved this time: {ex.Message}");
                _canWrite = false;
                return new T();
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
