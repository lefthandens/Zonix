using System.IO;

namespace Zonix.Services;

/// <summary>Where Zonix keeps its files.</summary>
public static class AppFolders
{
    /// <summary>Set this variable to a folder to keep test files away from your real ones.</summary>
    public static string? TestFolder { get; } =
        Environment.GetEnvironmentVariable("ZONIX_SETTINGS_FOLDER") is { } folder && !string.IsNullOrWhiteSpace(folder)
            ? Path.GetFullPath(folder)
            : null;

    public static string Settings { get; } =
        TestFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Zonix");

    /// <summary>Zonix's own copies of imported sounds and their pictures.</summary>
    public static string Sounds { get; } = Path.Combine(Settings, "Sounds");

    public static string Logs { get; } = Path.Combine(
        TestFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zonix"), "logs");
}
