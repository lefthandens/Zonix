using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Zonix.Services;

/// <summary>
/// Writes warnings and errors to zonix.log. When it gets big it becomes zonix.old.log and a new one starts,
/// so the logs never fill your disk.
/// </summary>
public sealed class LogFile(string folder, long maxBytes = 1_000_000) : TraceListener
{
    /// <summary>The same problem can return every few seconds. Write it once in this time.</summary>
    private static readonly TimeSpan RepeatAfter = TimeSpan.FromMinutes(10);

    private readonly string _path = Path.Combine(folder, "zonix.log");
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DateTime> _recent = [];

    public override bool IsThreadSafe => true;

    public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id, string? message)
    {
        if (type <= TraceEventType.Warning)
            Append(type.ToString(), message ?? "");
    }

    public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id, string? format, params object?[]? args) =>
        TraceEvent(cache, source, type, id, args is { Length: > 0 } ? string.Format(CultureInfo.InvariantCulture, format ?? "", args) : format);

    // Text from other parts of .NET that has no level. It is not about Zonix.
    public override void Write(string? message) { }

    public override void WriteLine(string? message) { }

    public void Append(string level, string message)
    {
        lock (_lock)
        {
            var now = DateTime.Now;
            if (_recent.TryGetValue(message, out var last) && now - last < RepeatAfter)
                return;

            if (_recent.Count > 500)
                _recent.Clear();
            _recent[message] = now;

            try
            {
                Directory.CreateDirectory(folder);
                if (File.Exists(_path) && new FileInfo(_path).Length > maxBytes)
                    File.Move(_path, Path.Combine(folder, "zonix.old.log"), overwrite: true);
                File.AppendAllText(_path, $"{now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} {level}: {message}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Without a log, Zonix still works.
            }
        }
    }
}
