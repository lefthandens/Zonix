using Zonix.Audio;
using Zonix.Profiles;
using Zonix.Services;

namespace Zonix.ViewModels;

/// <summary>The card of one Windows app.</summary>
public sealed class AppViewModel : CardViewModel
{
    private readonly ProfileService _profiles;
    private readonly AppOnDevice _target;

    public AppViewModel(string deviceId, AppSnapshot app, ProfileService profiles, AppIconService icons, FocusAfterMove focus)
        : base(app.Key, app.Name, deviceId, GetState(app), focus)
    {
        _profiles = profiles;
        _target = new AppOnDevice(deviceId, app.Key);
        IsSystemSounds = app.IsSystemSounds;

        if (app.IconSource is { } source)
            _ = LoadIconAsync(source, icons);
    }

    public bool IsSystemSounds { get; }

    /// <summary>Windows has no setting to move its own system sounds.</summary>
    public override bool CanMove => !IsSystemSounds;

    public void Update(AppSnapshot app, DeviceChoices devices) =>
        Show(GetState(app), devices, _profiles.GetAwaitedDevice(Key));

    protected override void SendVolume(int volume) => _profiles.SetVolume(_target, Name, volume);

    protected override void SendMute(bool isMuted) => _profiles.SetMute(_target, Name, isMuted);

    protected override void SendMove(RuleDevice device) => _profiles.MoveApp(_target, Name, device);

    private static CardState GetState(AppSnapshot app) => new(
        (int)Math.Round(app.Volume * 100), app.IsMuted, app.RoutedDeviceId,
        app.IgnoresRoute ? "Still playing here. Restart the app, or check the sound device in its own settings." : null);

    private async Task LoadIconAsync(string source, AppIconService icons) => Icon = await icons.GetIconAsync(source);
}
