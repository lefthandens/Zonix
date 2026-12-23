using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Zonix.Audio;

namespace Zonix.Services;

/// <summary>Loads app icons in the background and remembers them.</summary>
public sealed class AppIconService
{
    private const int IconSize = 64; // Shown at 32, so it stays sharp on high-DPI screens.

    private readonly ConcurrentDictionary<string, Task<ImageSource?>> _icons = new();

    /// <summary>Returns null when the app has no readable icon.</summary>
    public Task<ImageSource?> GetIconAsync(string iconSource) =>
        _icons.GetOrAdd(iconSource, source => LoadWithRetryAsync(source));

    /// <summary>Windows sometimes needs a moment to prepare an icon, so one failure is not final.</summary>
    private static async Task<ImageSource?> LoadWithRetryAsync(string source)
    {
        for (var attempt = 1; ; attempt++)
        {
            var icon = await Task.Run(() => Load(source)).ConfigureAwait(false);
            if (icon is not null || attempt == 5)
                return icon;

            await Task.Delay(TimeSpan.FromSeconds(attempt)).ConfigureAwait(false);
        }
    }

    private static ImageSource? Load(string source)
    {
        try
        {
            if (ShellItems.GetIcon(source, IconSize) is not { } pixels)
                return null;

            var image = BitmapSource.Create(
                pixels.Width, pixels.Height, 96, 96, PixelFormats.Pbgra32, null, pixels.Data, pixels.Width * 4);
            image.Freeze(); // Lets the window use an image made on another thread.
            return image;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"No icon for {source}: {ex.Message}");
            return null;
        }
    }
}
