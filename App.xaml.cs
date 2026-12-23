using System.Windows;
using Zonix.Audio;
using Zonix.Services;
using Zonix.ViewModels;

namespace Zonix;

public partial class App : Application
{
    private AudioMixerService? _mixer;
    private ThemeService? _themes;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settings = new SettingsStore();
        _themes = new ThemeService(settings, this);
        _mixer = new AudioMixerService(new AppRoutingService());

        var window = new MainWindow(new MainViewModel(_mixer, new AppIconService(), _themes, settings, Dispatcher));
        _themes.Attach(window);
        window.Show();
        _mixer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _themes?.Dispose();
        _mixer?.Dispose();
        base.OnExit(e);
    }
}
