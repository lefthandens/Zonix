using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Zonix.Audio;
using Zonix.Services;

namespace Zonix.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IAudioMixerService _mixer;
    private readonly AppIconService _icons;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _meterTimer;

    public MainViewModel(IAudioMixerService mixer, AppIconService icons, Dispatcher dispatcher)
    {
        _mixer = mixer;
        _icons = icons;
        _dispatcher = dispatcher;
        _mixer.SnapshotChanged += snapshot => _dispatcher.InvokeAsync(() => Apply(snapshot));

        _meterTimer = new DispatcherTimer(DispatcherPriority.Render, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(33),
        };
        _meterTimer.Tick += (_, _) => UpdateMeters();
        _meterTimer.Start();
    }

    public ObservableCollection<ZoneViewModel> Zones { get; } = [];

    /// <summary>Shown in place of the zones: loading, no devices, or a problem. Null when all is well.</summary>
    [ObservableProperty]
    public partial string? StatusMessage { get; private set; } = "Looking for your audio devices…";

    /// <summary>Stops the level meters while the window is minimized.</summary>
    public void SetWindowVisible(bool isVisible)
    {
        _mixer.MetersEnabled = isVisible;
        _meterTimer.IsEnabled = isVisible;
    }

    private void Apply(MixerSnapshot snapshot)
    {
        Zones.SyncWith(
            snapshot.Zones,
            vm => vm.DeviceId,
            zone => zone.DeviceId,
            zone => new ZoneViewModel(zone, _mixer, _icons),
            (vm, zone) => vm.Update(zone));

        StatusMessage = snapshot.Error
            ?? (Zones.Count == 0 ? "No speakers or headphones found. Connect one and it will appear here." : null);
    }

    private void UpdateMeters()
    {
        var levels = _mixer.Levels;
        foreach (var zone in Zones)
        {
            foreach (var app in zone.Apps)
                app.Tick(levels);
        }
    }
}
