using System.Windows;
using Zonix.Audio;
using Zonix.Browser;
using Zonix.Services;
using Zonix.ViewModels;

namespace Zonix;

public partial class App : Application
{
    private AudioMixerService? _mixer;
    private ThemeService? _themes;
    private SettingsStore? _settings;
    private BrowserLink? _browser;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _settings = new SettingsStore();
        _themes = new ThemeService(_settings, this);
        _mixer = new AudioMixerService(new AppRoutingService());
        _browser = new BrowserLink(_settings);

        var window = new MainWindow(new MainViewModel(_mixer, _browser, new AppIconService(), _themes, _settings, Dispatcher));
        _themes.Attach(window);
        window.Show();
        _mixer.Start();
        _browser.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _browser?.Dispose();
        _themes?.Dispose();
        _mixer?.Dispose();
        _settings?.Dispose(); // Writes the last change.
        base.OnExit(e);
    }
}
