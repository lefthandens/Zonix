using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Zonix.Audio;
using Zonix.Profiles;
using Zonix.Services;

namespace Zonix.ViewModels;

/// <summary>One choice in the device list. A null ID means System Default.</summary>
public sealed record DeviceOption(string? Id, string Name)
{
    public static readonly DeviceOption SystemDefault = new(null, "System Default");

    /// <summary>Screen readers read this text.</summary>
    public override string ToString() => Name;
}

/// <summary>The devices an app can move to.</summary>
public sealed record DeviceChoices(IReadOnlyList<DeviceOption> Devices, string? DefaultId);

/// <summary>
/// A moved app gets a new card in another zone. This remembers to put the keyboard focus on that card,
/// so keyboard users don't lose their place.
/// </summary>
public sealed class FocusAfterMove
{
    public string? AppKey { get; set; }
}

/// <summary>One app card.</summary>
public sealed partial class AppViewModel : ObservableObject
{
    /// <summary>After you move a slider, ignore older values still arriving from Windows for this long.</summary>
    private static readonly TimeSpan UserChangeHold = TimeSpan.FromMilliseconds(500);

    /// <summary>If the app has not moved after this long, stop saying that it is moving.</summary>
    private static readonly TimeSpan MovingTimeout = TimeSpan.FromSeconds(5);

    private readonly FocusAfterMove _focus;
    private readonly ProfileService _profiles;
    private readonly AppOnDevice _target;
    private AppSnapshot _latest;
    private DeviceChoices _devices = new([], null);
    private DateTime _movingUntil;
    private bool _isDropping;
    private DateTime _holdUntil;
    private bool _isApplyingSnapshot;

    public AppViewModel(string deviceId, AppSnapshot snapshot, ProfileService profiles, AppIconService icons, FocusAfterMove focus)
    {
        _focus = focus;
        _profiles = profiles;
        _latest = snapshot;
        _target = new AppOnDevice(deviceId, snapshot.Key);
        Key = snapshot.Key;
        Name = snapshot.Name;
        IsSystemSounds = snapshot.IsSystemSounds;

        // These first values describe the app. They must never be sent to Windows as a request to move it.
        _isApplyingSnapshot = true;
        DeviceOptions = [DeviceOption.SystemDefault];
        SelectedDevice = DeviceOption.SystemDefault;
        ApplyLatest();

        if (snapshot.IconSource is { } source)
            _ = LoadIconAsync(source, icons);
    }

    public string Key { get; }
    public string Name { get; }
    public bool IsSystemSounds { get; }
    public string ZoneDeviceId => _target.DeviceId;

    /// <summary>Windows has no setting to move its own system sounds.</summary>
    public bool CanMove => !IsSystemSounds;

    [ObservableProperty]
    public partial IReadOnlyList<DeviceOption> DeviceOptions { get; private set; }

    [ObservableProperty]
    public partial DeviceOption? SelectedDevice { get; set; }

    /// <summary>True when the app keeps playing somewhere else than the chosen device.</summary>
    [ObservableProperty]
    public partial bool IgnoresRoute { get; private set; }

    /// <summary>Shown while Windows is moving the app, otherwise null.</summary>
    [ObservableProperty]
    public partial string? MovingText { get; private set; }

    /// <summary>Shown while the chosen device is disconnected, otherwise null.</summary>
    [ObservableProperty]
    public partial string? WaitingText { get; private set; }

    [ObservableProperty]
    public partial ImageSource? Icon { get; private set; }

    /// <summary>0 to 100.</summary>
    [ObservableProperty]
    public partial double Volume { get; set; }

    [ObservableProperty]
    public partial bool IsMuted { get; set; }

    /// <summary>0.0 to 1.0.</summary>
    [ObservableProperty]
    public partial double Level { get; private set; }

    public void Update(AppSnapshot snapshot, DeviceChoices devices)
    {
        _latest = snapshot;
        _devices = devices;
        WaitingText = _profiles.GetAwaitedDevice(Key) is { } awaited ? $"Goes back to {awaited} when it's connected." : null;
        if (WaitingText is not null)
            MovingText = null; // It can't move there now.

        if (DateTime.UtcNow >= _holdUntil)
            ApplyLatest();
    }

    /// <summary>Called about 30 times a second while the window is visible.</summary>
    public void Tick(IReadOnlyDictionary<AppOnDevice, float> levels)
    {
        // Jump up at once and fall smoothly, like a real level meter.
        var level = Math.Max(levels.GetValueOrDefault(_target), Level * 0.82);
        Level = level < 0.002 ? 0 : level;

        if (MovingText is not null && (DateTime.UtcNow >= _movingUntil || IgnoresRoute))
            MovingText = null;

        if (_holdUntil != default && DateTime.UtcNow >= _holdUntil)
        {
            _holdUntil = default;
            ApplyLatest();
        }
    }

    partial void OnVolumeChanged(double value)
    {
        if (_isApplyingSnapshot)
            return;

        _holdUntil = DateTime.UtcNow + UserChangeHold;
        _profiles.SetVolume(_target, Name, (int)Math.Round(value));
    }

    partial void OnIsMutedChanged(bool value)
    {
        if (_isApplyingSnapshot)
            return;

        _holdUntil = DateTime.UtcNow + UserChangeHold;
        _profiles.SetMute(_target, Name, value);
    }

    partial void OnSelectedDeviceChanged(DeviceOption? value)
    {
        // The list briefly reports "nothing selected" while its choices are replaced. That is not a request.
        if (_isApplyingSnapshot || value is null)
            return;

        _holdUntil = DateTime.UtcNow + UserChangeHold;
        _focus.AppKey = _isDropping ? null : Key;
        if ((value.Id ?? _devices.DefaultId) != ZoneDeviceId)
        {
            MovingText = $"Moving to {value.Name}…";
            _movingUntil = DateTime.UtcNow + MovingTimeout;
        }

        _profiles.MoveApp(_target, Name, new RuleDevice(value.Id, value.Name));
    }

    /// <summary>Called when the card is dropped on another zone.</summary>
    public void MoveTo(string deviceId)
    {
        if (DeviceOptions.FirstOrDefault(o => o.Id == deviceId) is not { } device)
            return;

        _isDropping = true;
        if (device == SelectedDevice)
            OnSelectedDeviceChanged(device); // Already chosen, but the app is not there yet. Ask again.
        else
            SelectedDevice = device;
        _isDropping = false;
    }

    /// <summary>True once, for the new card of an app that was moved with its device list.</summary>
    public bool TakeFocusRequest()
    {
        if (_focus.AppKey != Key)
            return false;

        _focus.AppKey = null;
        return true;
    }

    private void ApplyLatest()
    {
        _isApplyingSnapshot = true;

        List<DeviceOption> options = [DeviceOption.SystemDefault, .. _devices.Devices];
        var selected = options.Find(o => o.Id == _latest.RoutedDeviceId);
        if (selected is null)
        {
            selected = new DeviceOption(_latest.RoutedDeviceId, "Disconnected device");
            options.Add(selected);
        }

        if (!options.SequenceEqual(DeviceOptions))
            DeviceOptions = options;
        SelectedDevice = selected;
        IgnoresRoute = _latest.IgnoresRoute;

        Volume = Math.Round(_latest.Volume * 100);
        IsMuted = _latest.IsMuted;
        _isApplyingSnapshot = false;
    }

    private async Task LoadIconAsync(string source, AppIconService icons) =>
        Icon = await icons.GetIconAsync(source);
}
