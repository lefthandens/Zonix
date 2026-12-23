using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Zonix.Profiles;

namespace Zonix.ViewModels;

/// <summary>One choice in the device list. A null ID means System Default.</summary>
public sealed record DeviceOption(string? Id, string Name)
{
    public static readonly DeviceOption SystemDefault = new(null, "System Default");

    /// <summary>The same for MicZone and SoundDeck, where Zonix itself follows the default.</summary>
    public static readonly DeviceOption WindowsDefault = new(null, "Windows default");

    /// <summary>Screen readers read this text.</summary>
    public override string ToString() => Name;
}

/// <summary>The devices a card can move to.</summary>
public sealed record DeviceChoices(IReadOnlyList<DeviceOption> Devices, string? DefaultId);

/// <summary>
/// A moved app gets a new card in another zone. This remembers to put the keyboard focus on that card,
/// so keyboard users don't lose their place.
/// </summary>
public sealed class FocusAfterMove
{
    public string? CardKey { get; set; }
}

/// <summary>What a card should show now.</summary>
/// <param name="DeviceId">The chosen device. Null means System Default.</param>
/// <param name="Warning">Something you need to do or know, or null.</param>
public sealed record CardState(int Volume, bool IsMuted, string? DeviceId, string? Warning);

/// <summary>One card with a volume, a mute button and a device: an app or a browser tab.</summary>
public abstract partial class CardViewModel : ObservableObject
{
    /// <summary>If it has not moved after this long, stop saying that it is moving.</summary>
    private static readonly TimeSpan MovingTimeout = TimeSpan.FromSeconds(5);

    private readonly FocusAfterMove _focus;
    private CardState _latest;
    private DeviceChoices _devices = new([], null);
    private DateTime _movingUntil;
    private DateTime _holdUntil;
    private bool _isDropping;
    private bool _isApplyingState;

    protected CardViewModel(string key, string name, string zoneDeviceId, CardState state, FocusAfterMove focus)
    {
        Key = key;
        ZoneDeviceId = zoneDeviceId;
        _latest = state;
        _focus = focus;

        // These first values describe the card. They must never be sent out as a request to change something.
        _isApplyingState = true;
        Name = name;
        DeviceOptions = [DeviceOption.SystemDefault];
        SelectedDevice = DeviceOption.SystemDefault;
        ApplyLatest();
    }

    public string Key { get; }

    /// <summary>The zone this card is in.</summary>
    public string ZoneDeviceId { get; }

    public virtual bool CanMove => true;

    /// <summary>After you change something, ignore older values still arriving for this long.</summary>
    protected virtual TimeSpan UserChangeHold => TimeSpan.FromMilliseconds(500);

    [ObservableProperty]
    public partial string Name { get; protected set; } = "";

    [ObservableProperty]
    public partial ImageSource? Icon { get; protected set; }

    [ObservableProperty]
    public partial IReadOnlyList<DeviceOption> DeviceOptions { get; private set; }

    [ObservableProperty]
    public partial DeviceOption? SelectedDevice { get; set; }

    /// <summary>0 to 100.</summary>
    [ObservableProperty]
    public partial double Volume { get; set; }

    [ObservableProperty]
    public partial bool IsMuted { get; set; }

    /// <summary>0.0 to 1.0.</summary>
    [ObservableProperty]
    public partial double Level { get; private set; }

    [ObservableProperty]
    public partial string? WarningText { get; private set; }

    /// <summary>Shown while the sound is moving, otherwise null.</summary>
    [ObservableProperty]
    public partial string? MovingText { get; private set; }

    /// <summary>Shown while the chosen device is disconnected, otherwise null.</summary>
    [ObservableProperty]
    public partial string? WaitingText { get; private set; }

    protected abstract void SendVolume(int volume);

    protected abstract void SendMute(bool isMuted);

    protected abstract void SendMove(RuleDevice device);

    protected void Show(CardState state, DeviceChoices devices, string? awaitedDevice)
    {
        _latest = state;
        _devices = devices;
        WarningText = state.Warning;
        WaitingText = awaitedDevice is null ? null : $"Goes back to {awaitedDevice} when it's connected.";
        if (WaitingText is not null || WarningText is not null)
            MovingText = null; // It isn't on its way.

        if (DateTime.UtcNow >= _holdUntil)
            ApplyLatest();
    }

    /// <summary>Called about 30 times a second while the window is visible.</summary>
    public void Tick(float newLevel)
    {
        // Jump up at once and fall smoothly, like a real level meter.
        var level = Math.Max(newLevel, Level * 0.82);
        Level = level < 0.002 ? 0 : level;

        if (MovingText is not null && DateTime.UtcNow >= _movingUntil)
            MovingText = null;

        if (_holdUntil != default && DateTime.UtcNow >= _holdUntil)
        {
            _holdUntil = default;
            ApplyLatest();
        }
    }

    /// <summary>Called when the card is dropped on another zone.</summary>
    public void MoveTo(string deviceId)
    {
        if (DeviceOptions.FirstOrDefault(o => o.Id == deviceId) is not { } device)
            return;

        _isDropping = true;
        if (device == SelectedDevice)
            OnSelectedDeviceChanged(device); // Already chosen, but it is not there yet. Ask again.
        else
            SelectedDevice = device;
        _isDropping = false;
    }

    /// <summary>True once, for the new card of something that was moved with its device list.</summary>
    public bool TakeFocusRequest()
    {
        if (_focus.CardKey != Key)
            return false;

        _focus.CardKey = null;
        return true;
    }

    partial void OnVolumeChanged(double value)
    {
        if (_isApplyingState)
            return;

        _holdUntil = DateTime.UtcNow + UserChangeHold;
        SendVolume((int)Math.Round(value));
    }

    partial void OnIsMutedChanged(bool value)
    {
        if (_isApplyingState)
            return;

        _holdUntil = DateTime.UtcNow + UserChangeHold;
        SendMute(value);
    }

    partial void OnSelectedDeviceChanged(DeviceOption? value)
    {
        // The list briefly reports "nothing selected" while its choices are replaced. That is not a request.
        if (_isApplyingState || value is null)
            return;

        _holdUntil = DateTime.UtcNow + UserChangeHold;
        _focus.CardKey = _isDropping ? null : Key;
        if ((value.Id ?? _devices.DefaultId) != ZoneDeviceId)
        {
            MovingText = $"Moving to {value.Name}…";
            _movingUntil = DateTime.UtcNow + MovingTimeout;
        }

        SendMove(new RuleDevice(value.Id, value.Name));
    }

    private void ApplyLatest()
    {
        _isApplyingState = true;

        List<DeviceOption> options = [DeviceOption.SystemDefault, .. _devices.Devices];
        var selected = options.Find(o => o.Id == _latest.DeviceId);
        if (selected is null)
        {
            selected = new DeviceOption(_latest.DeviceId, "Disconnected device");
            options.Add(selected);
        }

        if (!options.SequenceEqual(DeviceOptions))
            DeviceOptions = options;
        SelectedDevice = selected;
        Volume = _latest.Volume;
        IsMuted = _latest.IsMuted;

        _isApplyingState = false;
    }
}
