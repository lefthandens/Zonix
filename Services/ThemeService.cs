using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Zonix.Services;

/// <summary>Switches the whole app between light and dark by swapping one resource file.</summary>
public sealed class ThemeService : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly Application _application;
    private ResourceDictionary? _colors;
    private bool _isDark;

    public ThemeService(SettingsStore settings, Application application)
    {
        _settings = settings;
        _application = application;
        Apply();
        SystemEvents.UserPreferenceChanged += OnWindowsSettingChanged;
    }

    public AppTheme Theme
    {
        get => _settings.Current.Theme;
        set
        {
            if (value == Theme)
                return;

            _settings.Current.Theme = value;
            _settings.Save();
            Apply();
        }
    }

    /// <summary>Makes the window's own title bar match, now and after every theme change.</summary>
    public void Attach(Window window) => window.SourceInitialized += (_, _) => PaintTitleBar(window);

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnWindowsSettingChanged;

    private void OnWindowsSettingChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        // Windows raises this on another thread.
        if (Theme == AppTheme.Windows)
            _application.Dispatcher.InvokeAsync(Apply);
    }

    private void Apply()
    {
        var isDark = Theme == AppTheme.Dark || (Theme == AppTheme.Windows && WindowsUsesDark());
        if (_colors is not null && isDark == _isDark)
            return;

        var colors = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Zonix;component/Themes/{(isDark ? "Dark" : "Light")}.xaml"),
        };

        // Add the new colors before removing the old ones, so nothing is ever without a color.
        var merged = _application.Resources.MergedDictionaries;
        merged.Add(colors);
        if (_colors is not null)
            merged.Remove(_colors);

        _colors = colors;
        _isDark = isDark;
        foreach (Window window in _application.Windows)
            PaintTitleBar(window);
    }

    private static bool WindowsUsesDark() =>
        Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is 0;

    private void PaintTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0)
            return;

        var dark = _isDark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));

        // Windows 11 only. Windows 10 ignores it and keeps its plain dark or light bar.
        if (_colors?["WindowBrush"] is SolidColorBrush { Color: var c })
        {
            var color = c.R | (c.G << 8) | (c.B << 16);
            DwmSetWindowAttribute(handle, 35, ref color, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}