using System.Diagnostics;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zonix.Audio;
using Zonix.Hotkeys;
using Zonix.Profiles;
using Zonix.Services;

namespace Zonix.ViewModels;

/// <summary>The MicZone page: choose a microphone, set its volume, mute it and see how loud it is.</summary>
public sealed partial class MicZoneViewModel : ObservableObject
{
    private static readonly DeviceOption WindowsDefault = DeviceOption.WindowsDefault;

    /// <summary>After you change something, ignore older values still arriving for this long.</summary>
    private static readonly TimeSpan UserChangeHold = TimeSpan.FromMilliseconds(500);

    private readonly IMicrophoneService _service;
    private readonly PushToTalk _talk;
    private readonly IVoiceService _voice;
    private readonly IHotkeyService _hotkeys;
    private readonly SettingsStore _settings;

    /// <summary>Bluetooth microphones you chose to measure since Zonix started.</summary>
    private readonly HashSet<string> _allowedBluetooth = [];

    private MicrophoneSnapshot _snapshot = new([], null, null);
    private Microphone? _current;
    private Profile _shownProfile;
    private DateTime _holdUntil;
    private float _recentPeak;
    private bool _isVisible;
    private bool _isApplyingState;

    public MicZoneViewModel(
        IMicrophoneService service, PushToTalk talk, IVoiceService voice, IHotkeyService hotkeys,
        SettingsStore settings, Dispatcher dispatcher)
    {
        _service = service;
        _talk = talk;
        _voice = voice;
        _hotkeys = hotkeys;
        _settings = settings;
        _shownProfile = settings.Current.Active;
        _talk.TalkingChanged += isTalking => dispatcher.InvokeAsync(() => IsTalking = isTalking);
        _voice.StatusChanged += status => dispatcher.InvokeAsync(() => ShowVoiceStatus(status));        _service.SnapshotChanged += snapshot => dispatcher.InvokeAsync(() => Apply(snapshot));
    }

    [ObservableProperty]
    public partial IReadOnlyList<DeviceOption> Options { get; private set; } = [WindowsDefault];

    [ObservableProperty]
    public partial DeviceOption? SelectedOption { get; set; } = WindowsDefault;

    /// <summary>False when there is no microphone to control.</summary>
    [ObservableProperty]
    public partial bool HasMicrophone { get; private set; }

    /// <summary>Shown in place of the controls: loading, no microphone, or a problem. Null when all is well.</summary>
    [ObservableProperty]
    public partial string? StatusMessage { get; private set; } = "Looking for your microphones…";

    [ObservableProperty]
    public partial string Name { get; private set; } = "";

    [ObservableProperty]
    public partial string Details { get; private set; } = "";

    /// <summary>Shown while the chosen microphone is disconnected, otherwise null.</summary>
    [ObservableProperty]
    public partial string? WaitingText { get; private set; }

    /// <summary>0 to 100.</summary>
    [ObservableProperty]
    public partial double Volume { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MuteText))]
    public partial bool IsMuted { get; set; }

    public string MuteText => IsMuted ? "Unmute microphone" : "Mute microphone";

    /// <summary>Where the level is on the meter, 0.0 to 1.0.</summary>
    [ObservableProperty]
    public partial double Level { get; private set; }

    [ObservableProperty]
    public partial string LevelText { get; private set; } = "";

    [ObservableProperty]
    public partial string? MeterProblem { get; private set; }

    /// <summary>True for a Bluetooth microphone you have not chosen to measure yet.</summary>
    [ObservableProperty]
    public partial bool AsksToMeasure { get; private set; }

    /// <summary>Call when the page appears or disappears. Zonix only opens the microphone while you see the meter.</summary>
    public void SetVisible(bool isVisible)
    {
        _isVisible = isVisible;
        _service.IsWatching = isVisible;
        UpdateMeasuring();
    }

    /// <summary>Call when profiles change. A profile you switch to brings its own microphone settings.</summary>
    public void UpdateProfile()
    {
        if (_settings.Current.Active == _shownProfile)
            return;

        _shownProfile = _settings.Current.Active;
        TalkKeyProblem = null;
        Refresh();
        if (_current is not null && WaitingText is null && Mic.Volume is { } volume)
            _service.SetVolume(_current.Id, volume / 100f);
    }

    internal void ShowVoiceStatus(VoiceStatus status)
    {
        _voiceStatus = status;
        UpdateSending();
    }

    /// <summary>Called about 30 times a second while the page is visible.</summary>
    public void Tick()
    {
        if (_holdUntil != default && DateTime.UtcNow >= _holdUntil)
        {
            _holdUntil = default;
            ShowVolume();
        }

        ShowGate();
        if (_service.MeasuredId is null || MeterProblem is not null)
            return;

        // Jump up at once and fall smoothly. The words fall slower than the bar, so they stay readable.
        var peak = _service.TakeLevel();
        var position = Math.Max(SoundLevel.ToPosition(peak), Level - 0.03);
        Level = position < 0.002 ? 0 : position;
        _recentPeak = Math.Max(peak, _recentPeak * 0.95f);
        LevelText = SoundLevel.Judge(_recentPeak) switch
        {
            LevelState.High => "Too loud. Lower the volume or move back a little.",
            LevelState.Normal => "Good level",
            LevelState.Low => "Quiet",
            _ => "No sound right now",
        };
    }

    internal void Apply(MicrophoneSnapshot snapshot)
    {
        _snapshot = snapshot;
        Refresh();
    }

    [RelayCommand]
    private void ToggleMute() => IsMuted = !IsMuted;

    [RelayCommand]
    private void AllowMeasuring()
    {
        if (_current is null)
            return;

        _allowedBluetooth.Add(_current.Id);
        UpdateMeasuring();
    }

    [RelayCommand]
    private void OpenWindowsSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Could not open Windows Settings: {ex}");
        }
    }

    partial void OnSelectedOptionChanged(DeviceOption? value)
    {
        // The list briefly reports "nothing selected" while its choices are replaced. That is not a request.
        if (_isApplyingState || value is null)
            return;

        Change(mic => mic with { Device = value.Id is null ? null : new RuleDevice(value.Id, value.Name) });
    }

    partial void OnVolumeChanged(double value)
    {
        if (_isApplyingState || _current is null)
            return;

        _holdUntil = DateTime.UtcNow + UserChangeHold;
        _service.SetVolume(_current.Id, (float)(value / 100));
        if (WaitingText is null)
            Remember(mic => mic with { Volume = (int)Math.Round(value) });
    }

    partial void OnIsMutedChanged(bool value)
    {
        if (_isApplyingState || _current is null)
            return;

        _holdUntil = DateTime.UtcNow + UserChangeHold;
        _service.SetMute(_current.Id, value);
        UpdateMeasuring();
    }

    private void Refresh()
    {
        var microphones = _snapshot.Microphones;
        var wanted = Mic.Device;
        var chosen = Find(wanted);
        var previousId = _current?.Id;
        _current = chosen ?? microphones.FirstOrDefault(mic => mic.IsDefault) ?? microphones.FirstOrDefault();
        if (_current?.Id != previousId)
            _holdUntil = default; // That was about another microphone.

        _isApplyingState = true;
        List<DeviceOption> options = [WindowsDefault, .. microphones.Select(mic => new DeviceOption(mic.Id, mic.FullName))];
        if (wanted is not null && chosen is null)
            options.Add(new DeviceOption(wanted.Id, wanted.Name));
        if (!options.SequenceEqual(Options))
            Options = options;
        SelectedOption = wanted is null ? WindowsDefault : options.Find(option => option.Id == (chosen?.Id ?? wanted.Id));
        _isApplyingState = false;

        HasMicrophone = _current is not null;
        StatusMessage = _snapshot.Error
            ?? (_current is null ? "No microphone found. Connect one and it will appear here." : null);
        WaitingText = wanted is not null && chosen is null && _current is not null
            ? $"{wanted.Name} isn't connected. Until it's back, you control the microphone below."
            : null;
        MeterProblem = _snapshot.MeterError;
        Name = _current?.Name ?? "";
        Details = _current is null ? "" : Describe(_current);
        ShowChoices();
        UpdateTalking();
        UpdateSending();
        if (DateTime.UtcNow >= _holdUntil)
            ShowVolume();
        UpdateMeasuring();
    }

    private void ShowVolume()
    {
        if (_current is null)
            return;

        _isApplyingState = true;
        Volume = Math.Round(_current.Volume * 100);
        IsMuted = _current.IsMuted;
        _isApplyingState = false;
        UpdateMeasuring();
    }

    private void UpdateMeasuring()
    {
        // Listening makes many Bluetooth headsets switch to call quality, so that needs your permission first.
        // With push-to-talk, mute changes with every word, so the microphone stays open.
        var isSilent = IsMuted && !IsTalkKeyActive;
        AsksToMeasure = _current is { IsBluetooth: true } mic && !isSilent && !_allowedBluetooth.Contains(mic.Id);

        // A muted microphone gives only silence, so there is no reason to open it.
        var id = _isVisible && !isSilent && !AsksToMeasure ? _current?.Id : null;
        if (id != _service.MeasuredId)
        {
            _service.MeasuredId = id;
            _recentPeak = 0;
            Level = 0;
        }

        if (id is null || MeterProblem is not null)
            LevelText = isSilent ? "Muted" : "Not measuring";
    }

    /// <summary>Looks at the ID first, then the name, because Windows can give a device a new ID.</summary>
    private Microphone? Find(RuleDevice? device)
    {
        if (device is null)
            return null;

        var microphones = _snapshot.Microphones;
        if (microphones.FirstOrDefault(mic => mic.Id == device.Id) is { } same)
            return same;

        var sameName = microphones.Where(mic => mic.FullName == device.Name).ToList();
        return sameName.Count == 1 ? sameName[0] : null;
    }

    private static string Describe(Microphone mic)
    {
        List<string> parts = [mic.HardwareName];
        if (mic.IsBluetooth)
            parts.Add("Bluetooth");
        if (mic.IsDefault)
            parts.Add(mic.IsCallDefault ? "the Windows default" : "the Windows default, except for calls");
        else if (mic.IsCallDefault)
            parts.Add("the Windows default for calls");
        return string.Join(", ", parts);
    }
}
