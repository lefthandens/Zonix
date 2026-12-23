using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Zonix.Audio;
using Zonix.Browser;
using Zonix.Profiles;
using Zonix.Services;

namespace Zonix.ViewModels;

/// <summary>One output device and its app cards.</summary>
public sealed partial class ZoneViewModel(
    ZoneSnapshot snapshot, int colorIndex, ProfileService profiles, AppIconService icons, FocusAfterMove focus,
    Action<ZoneViewModel, ZoneViewModel> move)
    : ObservableObject
{
    /// <summary>How many zone colors the themes have: Accent0 to Accent4.</summary>
    public const int ColorCount = 5;

    private const double RestingGlow = 0.08;

    private bool _isMuted;

    public string DeviceId { get; } = snapshot.DeviceId;
    public int ColorIndex { get; } = colorIndex;
    public ObservableCollection<CardViewModel> Cards { get; } = [];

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

    public void Update(ZoneSnapshot latest, IEnumerable<TabSnapshot> tabs, DeviceChoices devices)
    {
        _isMuted = latest.IsMuted;
        Description = latest.HardwareName + (latest.IsDefault ? ", the Windows default" : "") + (_isMuted ? ", muted" : "");

        // Apps first, then tabs, then system sounds.
        List<Source> sources =
        [
            .. latest.Apps.Where(app => !app.IsSystemSounds).Select(app => new Source(app.Key, app, null)),
            .. tabs.Select(tab => new Source(tab.Key, null, tab)),
            .. latest.Apps.Where(app => app.IsSystemSounds).Select(app => new Source(app.Key, app, null)),
        ];
        Cards.SyncWith(
            sources,
            card => card.Key,
            source => source.Key,
            source => source.Tab is { } tab
                ? new TabViewModel(DeviceId, tab, profiles, focus)
                : new AppViewModel(DeviceId, source.App!, profiles, icons, focus),
            (card, source) =>
            {
                if (card is TabViewModel tabCard)
                    tabCard.Update(source.Tab!, devices);
                else
                    ((AppViewModel)card).Update(source.App!, devices);
            });
        HasNoApps = Cards.All(card => !card.CanMove);
    }

    /// <summary>Puts a dragged zone here. This one moves over.</summary>
    public void MakeRoomFor(ZoneViewModel dragged) => move(dragged, this);

    /// <summary>Either an app or a tab.</summary>
    private sealed record Source(string Key, AppSnapshot? App, TabSnapshot? Tab);

    public void Tick(IReadOnlyDictionary<AppOnDevice, float> appLevels, IReadOnlyDictionary<string, float> tabLevels)
    {
        var loudest = 0.0;
        foreach (var card in Cards)
        {
            // Windows still measures sound on a muted device, but you hear nothing.
            card.Tick(_isMuted ? 0 : card is TabViewModel
                ? tabLevels.GetValueOrDefault(card.Key)
                : appLevels.GetValueOrDefault(new AppOnDevice(DeviceId, card.Key)));
            loudest = Math.Max(loudest, card.Level);
        }

        // Changes slower than the volume bars, so it feels like light and does not flicker.
        // It stays still when "Animation effects" is off in Windows.
        var target = SystemParameters.ClientAreaAnimation ? RestingGlow + loudest * 0.42 : RestingGlow;
        var next = Glow + (target - Glow) * 0.15;
        Glow = Math.Abs(next - target) < 0.002 ? target : next;
    }
}