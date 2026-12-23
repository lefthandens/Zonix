using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Zonix.Audio;
using Zonix.Profiles;
using Zonix.Services;

namespace Zonix.ViewModels;

/// <summary>One output device and its app cards.</summary>
public sealed partial class ZoneViewModel(
    ZoneSnapshot snapshot, int colorIndex, ProfileService profiles, AppIconService icons, FocusAfterMove focus)
    : ObservableObject
{
    /// <summary>How many zone colors the themes have: Accent0 to Accent4.</summary>
    public const int ColorCount = 5;

    private const double RestingGlow = 0.08;

    public string DeviceId { get; } = snapshot.DeviceId;
    public int ColorIndex { get; } = colorIndex;
    public ObservableCollection<AppViewModel> Apps { get; } = [];

    /// <summary>"Speakers" becomes "Speaker Zone".</summary>
    public string ZoneName { get; } = snapshot.Name switch
    {
        "Speakers" => "Speaker Zone",
        "Headphones" => "Headphone Zone",
        var name => $"{name} Zone",
    };

    [ObservableProperty]
    public partial string Description { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasNoApps { get; private set; }

    /// <summary>How strongly the zone lights up, following its loudest app.</summary>
    [ObservableProperty]
    public partial double Glow { get; private set; } = RestingGlow;

    public void Update(ZoneSnapshot latest, DeviceChoices devices)
    {
        Description = latest.IsDefault ? $"{latest.HardwareName}, the Windows default" : latest.HardwareName;
        Apps.SyncWith(
            latest.Apps,
            vm => vm.Key,
            app => app.Key,
            app => new AppViewModel(DeviceId, app, profiles, icons, focus),
            (vm, app) => vm.Update(app, devices));
        HasNoApps = Apps.All(app => app.IsSystemSounds);
    }

    public void Tick(IReadOnlyDictionary<AppOnDevice, float> levels)
    {
        var loudest = 0.0;
        foreach (var app in Apps)
        {
            app.Tick(levels);
            loudest = Math.Max(loudest, app.Level);
        }

        // Changes slower than the volume bars, so it feels like light and does not flicker.
        // It stays still when "Animation effects" is off in Windows.
        var target = SystemParameters.ClientAreaAnimation ? RestingGlow + loudest * 0.42 : RestingGlow;
        var next = Glow + (target - Glow) * 0.15;
        Glow = Math.Abs(next - target) < 0.002 ? target : next;
    }
}