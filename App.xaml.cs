using System.Windows;
using Zonix.Audio;
using Zonix.Services;
using Zonix.ViewModels;

namespace Zonix;

public partial class App : Application
{
    private AudioMixerService? _mixer;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mixer = new AudioMixerService(new AppRoutingService());
        var viewModel = new MainViewModel(_mixer, new AppIconService(), Dispatcher);
        new MainWindow(viewModel).Show();
        _mixer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mixer?.Dispose();
        base.OnExit(e);
    }
}
