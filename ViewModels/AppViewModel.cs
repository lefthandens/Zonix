using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Zonix.Audio;
using Zonix.Services;

namespace Zonix.ViewModels;

/// <summary>One app card.</summary>
public sealed partial class AppViewModel : ObservableObject
{
    /// <summary>After you move a slider, ignore older values still arriving from Windows for this long.</summary>
    private static readonly TimeSpan UserChangeHold = TimeSpan.FromMilliseconds(500);

    private readonly IAudioMixerService _mixer;
    private readonly AppOnDevice _target;
    private AppSnapshot _latest;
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
        ApplyLatest();

        if (snapshot.IconSource is { } source)
            _ = LoadIconAsync(source, icons);
    }

    public string Key { get; }
    public string Name { get; }
    public bool IsSystemSounds { get; }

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

    public void Update(AppSnapshot snapshot)
    {
        _latest = snapshot;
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

    private void ApplyLatest()
    {
        _isApplyingSnapshot = true;
        Volume = Math.Round(_latest.Volume * 100);
        IsMuted = _latest.IsMuted;
        _isApplyingSnapshot = false;
    }

    private async Task LoadIconAsync(string source, AppIconService icons) =>
        Icon = await icons.GetIconAsync(source);
}
