using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zonix.Audio;
using Zonix.Profiles;
using Zonix.Services;

namespace Zonix.ViewModels;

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
    private MixerSnapshot _snapshot = new([], null);

    public MainViewModel(IAudioMixerService mixer, AppIconService icons, ThemeService themes, SettingsStore settings, Dispatcher dispatcher)
    {
        _mixer = mixer;
        _icons = icons;
        _themes = themes;
        _settings = settings;
        _profiles = new ProfileService(mixer, settings);
        _profiles.Changed += RefreshCards;
        Profiles = new ProfilesViewModel(_profiles);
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
        _meterTimer.Tick += (_, _) => UpdateMeters();
        _meterTimer.Start();
    }

    public ObservableCollection<ZoneViewModel> Zones { get; } = [];

    public ProfilesViewModel Profiles { get; }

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

    /// <summary>Stops the level meters while the window is minimized.</summary>
    public void SetWindowVisible(bool isVisible)
    {
        _mixer.MetersEnabled = isVisible;
        _meterTimer.IsEnabled = isVisible;
    }

    private void Apply(MixerSnapshot snapshot)
    {
        _snapshot = snapshot;
        _profiles.Update(snapshot);
        RefreshCards();
    }

    private void RefreshCards()
    {
        var snapshot = _snapshot;
        var devices = new DeviceChoices(
            snapshot.Zones.Select(z => new DeviceOption(z.DeviceId, z.FullName)).ToList(),
            snapshot.Zones.FirstOrDefault(z => z.IsDefault)?.DeviceId);
        Zones.SyncWith(
            snapshot.Zones,
            vm => vm.DeviceId,
            zone => zone.DeviceId,
            zone => new ZoneViewModel(zone, GetZoneColor(zone.DeviceId), _profiles, _icons, _focus),
            (vm, zone) => vm.Update(zone, devices));

        StatusMessage = snapshot.Error
            ?? (Zones.Count == 0 ? "No speakers or headphones found. Connect one and it will appear here." : null);
    }

    private void UpdateMeters()
    {
        var levels = _mixer.Levels;
        foreach (var zone in Zones)
            zone.Tick(levels);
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
