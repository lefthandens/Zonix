using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zonix.Audio;
using Zonix.Browser;
using Zonix.Hotkeys;
using Zonix.Profiles;
using Zonix.Services;
using Zonix.Soundboard;

namespace Zonix.ViewModels;

public enum AppPage
{
    Mixer,
    MicZone,
    SoundDeck,
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IAudioMixerService _mixer;
    private readonly AppIconService _icons;
    private readonly ThemeService _themes;
    private readonly SettingsStore _settings;
    private readonly ProfileService _profiles;
    private readonly FocusAfterMove _focus = new();
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _meterTimer;
    private readonly BrowserLink _browser;
    private MixerSnapshot _snapshot = new([], null);
    private IReadOnlyList<TabSnapshot> _tabs = [];
    private bool _isWindowVisible = true;

    public MainViewModel(
        IAudioMixerService mixer, IMicrophoneService microphones, PushToTalk talk, IVoiceService voice,
        SoundLibrary sounds, ISoundPlayer player,
        BrowserLink browser, AppIconService icons, ThemeService themes, SettingsStore settings,
        HotkeyService hotkeys, StartupService startup, Dispatcher dispatcher)
    {
        _mixer = mixer;
        _icons = icons;
        _themes = themes;
        _settings = settings;
        _browser = browser;
        _profiles = new ProfileService(mixer, browser, settings);
        _profiles.Changed += RefreshCards;
        Profiles = new ProfilesViewModel(_profiles);
        Chrome = new ChromeViewModel(browser, dispatcher);
        MicZone = new MicZoneViewModel(microphones, talk, voice, hotkeys, settings, dispatcher);
        _profiles.Changed += MicZone.UpdateProfile;
        SoundDeck = new SoundDeckViewModel(sounds, player, new FilePicker(), hotkeys, settings, dispatcher);
        _profiles.Changed += SoundDeck.UpdateProfile;
        MicZone.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MicZoneViewModel.VoiceChat))
                SoundDeck.SetVoiceChat(MicZone.VoiceChat);
        };
        Options = new OptionsViewModel(settings, _profiles, hotkeys, startup, ToggleMute, player.StopAll);
        Options.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OptionsViewModel.ShowVirtualDevices))
                RefreshCards();
        };
        _browser.TabsChanged += tabs => dispatcher.InvokeAsync(() =>
        {
            _tabs = tabs;
            _profiles.UpdateTabs(tabs);
            RefreshCards();
        });
        _dispatcher = dispatcher;
        _mixer.SnapshotChanged += snapshot => _dispatcher.InvokeAsync(() => Apply(snapshot));
        _mixer.RoutingFailed += failure => _dispatcher.InvokeAsync(() =>
        {
            _profiles.ForgetFailedMove(failure.AppKey, failure.DeviceId);
            RoutingError = failure.Message;
        });

        _meterTimer = new DispatcherTimer(DispatcherPriority.Render, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(33),
        };
        _meterTimer.Tick += (_, _) =>
        {
            if (Page == AppPage.MicZone)
                MicZone.Tick();
            else
                UpdateMeters();
        };
        _meterTimer.Start();
    }

    public ObservableCollection<ZoneViewModel> Zones { get; } = [];

    public ProfilesViewModel Profiles { get; }

    public ChromeViewModel Chrome { get; }

    public MicZoneViewModel MicZone { get; }

    public SoundDeckViewModel SoundDeck { get; }

    /// <summary>The page you see.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMixerOpen), nameof(IsMicZoneOpen), nameof(IsSoundDeckOpen))]
    public partial AppPage Page { get; set; }

    public bool IsMixerOpen => Page == AppPage.Mixer;

    public bool IsMicZoneOpen => Page == AppPage.MicZone;

    public bool IsSoundDeckOpen => Page == AppPage.SoundDeck;

    public OptionsViewModel Options { get; }

    /// <summary>True when every device is muted.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MuteText))]
    public partial bool IsAllMuted { get; private set; }

    public string MuteText => IsAllMuted ? "Unmute all" : "Mute all";

    public AppTheme Theme
    {
        get => _themes.Theme;
        set
        {
            _themes.Theme = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Shown in place of the zones: loading, no devices, or a problem. Null when all is well.</summary>
    [ObservableProperty]
    public partial string? StatusMessage { get; private set; } = "Looking for your audio devices…";

    /// <summary>Shown in a bar at the top when an app could not be moved.</summary>
    [ObservableProperty]
    public partial string? RoutingError { get; private set; }

    [RelayCommand]
    private void ToggleMute() => _mixer.SetAllMuted(!IsAllMuted);

    [RelayCommand]
    private void DismissRoutingError() => RoutingError = null;

    [RelayCommand]
    private void OpenWindowsMixer()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:apps-volume") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Could not open Windows Settings: {ex}");
            RoutingError = "Windows Settings did not open. Open it yourself: Settings > System > Sound > Volume mixer.";
        }
    }

    /// <summary>Stops the level meters while you can't see the window.</summary>
    public void SetWindowVisible(bool isVisible)
    {
        _isWindowVisible = isVisible;
        UpdatePages();
    }

    partial void OnPageChanged(AppPage value) => UpdatePages();

    /// <summary>Only the page you see measures sound.</summary>
    private void UpdatePages()
    {
        _meterTimer.IsEnabled = _isWindowVisible && Page != AppPage.SoundDeck; // Nothing moves there.
        _mixer.MetersEnabled = _isWindowVisible && Page == AppPage.Mixer;
        MicZone.SetVisible(_isWindowVisible && Page == AppPage.MicZone);
        SoundDeck.SetVisible(_isWindowVisible && Page == AppPage.SoundDeck);
    }

    private void Apply(MixerSnapshot snapshot)
    {
        _snapshot = snapshot;
        IsAllMuted = snapshot.Zones.Count > 0 && snapshot.Zones.All(zone => zone.IsMuted);
        _profiles.Update(snapshot);
        RefreshCards();
    }

    private void RefreshCards()
    {
        var snapshot = _snapshot;
        var tabsByZone = _tabs.ToLookup(tab => GetTabZone(tab)?.DeviceId);
        List<DeviceOption> all = [.. snapshot.Zones.Select(z => new DeviceOption(z.DeviceId, z.FullName))];
        var shown = ZoneOrder.Sort(
            snapshot.Zones.Where(zone => _settings.Current.ShowVirtualDevices || IsUseful(zone, tabsByZone.Contains(zone.DeviceId))),
            _settings.Current.ZoneOrder);
        var devices = new DeviceChoices(
            all.Where(option => shown.Any(zone => zone.DeviceId == option.Id)).ToList(),
            snapshot.Zones.FirstOrDefault(z => z.IsDefault)?.DeviceId);
        SoundDeck.SetDevices(all);
        MicZone.SetOutputs(all, snapshot.Zones.Any(zone =>
            (zone.IsDefault || zone.IsCallDefault) && VirtualDevice.IsVirtual(zone.FullName)));
        Zones.SyncWith(
            shown,
            vm => vm.DeviceId,
            zone => zone.DeviceId,
            zone => new ZoneViewModel(zone, GetZoneColor(zone.DeviceId), _profiles, _icons, _focus, MoveZone),
            (vm, zone) => vm.Update(
                HasMovedTabs ? HideRouteWarnings(zone) : zone, tabsByZone[zone.DeviceId], devices));

        StatusMessage = snapshot.Error
            ?? (Zones.Count == 0 ? "No speakers or headphones found. Connect one and it will appear here." : null);
    }

    private void MoveZone(ZoneViewModel zone, ZoneViewModel target)
    {
        if (zone == target)
            return;

        _settings.Current.ZoneOrder = ZoneOrder.Move(
            _settings.Current.ZoneOrder, Zones.Select(shown => shown.DeviceId), zone.DeviceId, target.DeviceId);
        _settings.Save();
        RefreshCards();
    }

    /// <summary>
    /// A virtual cable is only in the way, unless your sound goes there. Then hiding it would hide those apps too.
    /// </summary>
    internal static bool IsUseful(ZoneSnapshot zone, bool hasTabs) =>
        !VirtualDevice.IsVirtual(zone.FullName) || zone.IsDefault || hasTabs || zone.Apps.Any(app => !app.IsSystemSounds);

    private bool HasMovedTabs => _tabs.Any(tab => tab.Device is not null);

    /// <summary>With moved tabs, a browser plays on several devices on purpose. That is not a problem to report.</summary>
    private static ZoneSnapshot HideRouteWarnings(ZoneSnapshot zone) => zone with
    {
        Apps = zone.Apps.Select(app => IsBrowser(app) ? app with { IgnoresRoute = false } : app).ToList(),
    };

    private static bool IsBrowser(AppSnapshot app) =>
        app.Key.EndsWith(@"\chrome.exe", StringComparison.Ordinal) || app.Key.EndsWith(@"\msedge.exe", StringComparison.Ordinal);

    /// <summary>A tab without its own device plays wherever the browser plays.</summary>
    private ZoneSnapshot? GetTabZone(TabSnapshot tab)
    {
        var zones = _snapshot.Zones;
        if (tab.Device is not null && zones.FirstOrDefault(z => z.FullName == tab.Device) is { } own)
            return own;

        var browserDevice = zones.SelectMany(z => z.Apps).FirstOrDefault(IsBrowser)?.RoutedDeviceId;
        return zones.FirstOrDefault(z => z.DeviceId == browserDevice)
            ?? zones.FirstOrDefault(z => z.IsDefault)
            ?? zones.FirstOrDefault();
    }

    private void UpdateMeters()
    {
        var levels = _mixer.Levels;
        foreach (var zone in Zones)
            zone.Tick(levels, _browser.Levels);
    }

    /// <summary>A device keeps its color forever. A new device gets the first color that no other device has.</summary>
    private int GetZoneColor(string deviceId)
    {
        var colors = _settings.Current.ZoneColors;
        if (colors.TryGetValue(deviceId, out var saved) && saved is >= 0 and < ZoneViewModel.ColorCount)
            return saved;

        var shown = Zones.Select(z => z.ColorIndex).ToHashSet();
        var color = Enumerable.Range(0, ZoneViewModel.ColorCount)
            .OrderBy(c => shown.Contains(c))
            .ThenBy(c => colors.Values.Count(used => used == c))
            .First();
        colors[deviceId] = color;
        _settings.Save();
        return color;
    }
}
