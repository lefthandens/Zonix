using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Zonix.Audio;
using Zonix.Services;

namespace Zonix.ViewModels;

/// <summary>One output device and its app cards.</summary>
public sealed partial class ZoneViewModel(ZoneSnapshot snapshot, IAudioMixerService mixer, AppIconService icons)
    : ObservableObject
{
    public string DeviceId { get; } = snapshot.DeviceId;
    public string Name { get; } = snapshot.Name;
    public string HardwareName { get; } = snapshot.HardwareName;
    public ObservableCollection<AppViewModel> Apps { get; } = [];

    [ObservableProperty]
    public partial bool IsDefault { get; private set; }

    [ObservableProperty]
    public partial bool HasNoApps { get; private set; }

    public void Update(ZoneSnapshot latest, IReadOnlyList<DeviceOption> devices)
    {
        IsDefault = latest.IsDefault;
        Apps.SyncWith(
            latest.Apps,
            vm => vm.Key,
            app => app.Key,
            app => new AppViewModel(DeviceId, app, mixer, icons),
            (vm, app) => vm.Update(app, devices));
        HasNoApps = Apps.Count == 0;
    }
}
