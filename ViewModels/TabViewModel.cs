using System.IO;
using System.Windows.Media.Imaging;
using Zonix.Browser;
using Zonix.Profiles;

namespace Zonix.ViewModels;

/// <summary>The card of one browser tab.</summary>
public sealed class TabViewModel : CardViewModel
{
    private readonly ProfileService _profiles;
    private TabSnapshot _tab;
    private string? _iconText;

    public TabViewModel(string zoneDeviceId, TabSnapshot tab, ProfileService profiles, FocusAfterMove focus)
        : base(tab.Key, GetName(tab), zoneDeviceId, GetState(tab, zoneDeviceId), focus)
    {
        _tab = tab;
        _profiles = profiles;
    }

    /// <summary>A change travels to the browser and back, which takes longer than asking Windows.</summary>
    protected override TimeSpan UserChangeHold => TimeSpan.FromMilliseconds(1200);

    public void Update(TabSnapshot tab, DeviceChoices devices)
    {
        _tab = tab;
        Name = GetName(tab);
        if (tab.Icon != _iconText)
        {
            _iconText = tab.Icon;
            Icon = ReadIcon(tab.Icon);
        }

        Show(GetState(tab, ZoneDeviceId), devices, _profiles.GetAwaitedDevice(ProfileService.GetSiteKey(tab.Site)));
    }

    protected override void SendVolume(int volume) => _profiles.SetTabVolume(_tab, volume);

    protected override void SendMute(bool isMuted) => _profiles.SetTabMute(_tab, isMuted);

    protected override void SendMove(RuleDevice device) => _profiles.MoveTab(_tab, device);

    private static string GetName(TabSnapshot tab) =>
        tab.Title.Length > 0 ? tab.Title : tab.Site.Length > 0 ? tab.Site : "Chrome tab";

    // A tab with its own device is always in that device's zone.
    private static CardState GetState(TabSnapshot tab, string zoneDeviceId) =>
        new(tab.Volume, tab.IsMuted, tab.Device is null ? null : zoneDeviceId, GetWarning(tab));

    private static string? GetWarning(TabSnapshot tab) => tab switch
    {
        { NeedsClick: true, WantedDevice: { } device } =>
            $"One click needed: open this tab in Chrome and click the Zonix icon. Then it moves to {device}.",
        { NeedsClick: true } =>
            "One click needed: open this tab in Chrome and click the Zonix icon. Then you can change its volume here.",
        { Problem: "names" } => "Chrome hides your device names. Click the Zonix icon in Chrome, open setup and do step 3.",
        { Problem: "missing" } => $"Chrome can't find {tab.WantedDevice}, so this tab plays on System Default.",
        { Problem: "duplicate" } =>
            $"Chrome sees two devices called {tab.WantedDevice}. Rename one in Windows sound settings.",
        _ => null,
    };

    private static BitmapImage? ReadIcon(string? text)
    {
        if (text is null)
            return null;

        try
        {
            using var data = new MemoryStream(Convert.FromBase64String(text));
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 64;
            image.StreamSource = data;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or IOException or ArgumentException)
        {
            return null; // Not a picture. The card shows a general icon.
        }
    }
}
