using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Zonix.Audio;
using Zonix.Services;

namespace Zonix.ViewModels;

/// <summary>One choice in the device list. A null ID means System Default.</summary>
public sealed record DeviceOption(string? Id, string Name)
{
    public static readonly DeviceOption SystemDefault = new(null, "System Default");

    /// <summary>Screen readers read this text.</summary>
    public override string ToString() => Name;
}

/// <summary>One app card.</summary>
public sealed partial class AppViewModel : ObservableObject
{
    /// <summary>After you move a slider, ignore older values still arriving from Windows for this long.</summary>
    private static readonly TimeSpan UserChangeHold = TimeSpan.FromMilliseconds(500);

    private readonly IAudioMixerService _mixer;
    private readonly AppOnDevice _target;
    private AppSnapshot _latest;
    private IReadOnlyList<DeviceOption> _devices = [];
    private DateTime _holdUntil;
    private bool _isApplyingSnapshot;

    public AppViewModel(string deviceId, AppSnapshot snapshot, IAudioMixerService mixer, AppIconService icons)
    {
        _mixer = mixer;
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

    /// <summary>Windows has no setting to move its own system sounds.</summary>
    public bool CanMove => !IsSystemSounds;

    [ObservableProperty]
    public partial IReadOnlyList<DeviceOption> DeviceOptions { get; private set; }

    [ObservableProperty]
    public partial DeviceOption? SelectedDevice { get; set; }

    /// <summary>True when the app keeps playing somewhere else than the chosen device.</summary>
    [ObservableProperty]
    public partial bool IgnoresRoute { get; private set; }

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

    public void Update(AppSnapshot snapshot, IReadOnlyList<DeviceOption> devices)
    {
        _latest = snapshot;
        _devices = devices;
        if (DateTime.UtcNow >= _holdUntil)
            ApplyLatest();
    }

    /// <summary>Called about 30 times a second while the window is visible.</summary>
    public void Tick(IReadOnlyDictionary<AppOnDevice, float> levels)
    {
        // Jump up at once and fall smoothly, like a real level meter.
        var level = Math.Max(levels.GetValueOrDefault(_target), Level * 0.82);
        Level = level < 0.002 ? 0 : level;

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
        _mixer.SetVolume(_target, (float)(value / 100));
    }

    partial void OnIsMutedChanged(bool value)
    {
        if (_isApplyingSnapshot)
            return;

        _holdUntil = DateTime.UtcNow + UserChangeHold;
        _mixer.SetMute(_target, value);
    }

    partial void OnSelectedDeviceChanged(DeviceOption? value)
    {
        // The list briefly reports "nothing selected" while its choices are replaced. That is not a request.
        if (_isApplyingSnapshot || value is null)
            return;

        _holdUntil = DateTime.UtcNow + UserChangeHold;
        _mixer.MoveApp(_target, value.Id);
    }

    private void ApplyLatest()
    {
        _isApplyingSnapshot = true;

        List<DeviceOption> options = [DeviceOption.SystemDefault, .. _devices];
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
