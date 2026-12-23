using System.Diagnostics;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zonix.Audio;
using Zonix.Hotkeys;
using Zonix.Profiles;

namespace Zonix.ViewModels;

public sealed record TalkOption(TalkMode Mode, string Name);

/// <summary>What SoundDeck must know to play sounds for others.</summary>
/// <param name="OutputId">The virtual device, or null when there is none.</param>
/// <param name="IsVoiceSent">True when your voice goes to the same place.</param>
/// <param name="HasEcho">True when Windows itself plays into a virtual device.</param>
public sealed record VoiceChat(string? OutputId, bool IsVoiceSent, bool HasEcho);

/// <summary>Push-to-talk and the virtual microphone.</summary>
public sealed partial class MicZoneViewModel
{
    private const string CablePage = "https://vb-audio.com/Cable/";

    private VoiceStatus _voiceStatus = new(false, null, null);
    private Hotkey? _reservedKey;
    private bool _hasEcho;

    // ---- Push-to-talk ----

    public IReadOnlyList<TalkOption> TalkOptions { get; } =
    [
        new(TalkMode.Off, "Off"),
        new(TalkMode.Hold, "Hold a key to talk"),
        new(TalkMode.Toggle, "Press a key to turn on or off"),
    ];

    public TalkOption? SelectedTalkOption
    {
        get => TalkOptions.First(option => option.Mode == Mic.TalkMode);
        set
        {
            if (value is not null && value.Mode != Mic.TalkMode)
                Change(mic => mic with { TalkMode = value.Mode });
        }
    }

    public bool UsesTalkKey => Mic.TalkMode != TalkMode.Off;

    public Hotkey? TalkKey => Hotkey.ParseSingleKey(Mic.TalkKey);

    [ObservableProperty]
    public partial string? TalkKeyProblem { get; private set; }

    /// <summary>True while the talk key opens your microphone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TalkStatus))]
    public partial bool IsTalking { get; private set; }

    /// <summary>True when the talk key decides about mute, and the mute button can't.</summary>
    public bool IsTalkKeyActive => UsesTalkKey && TalkKey is not null;

    public string? TalkStatus => (Mic.TalkMode, TalkKey) switch
    {
        (TalkMode.Off, _) => null,
        (_, null) => "Choose a key. Until then, your microphone works normally.",
        _ when IsTalking => "Your microphone is on.",
        (TalkMode.Hold, { } key) => $"Muted. Hold {key} to talk.",
        (_, { } key) => $"Muted. Press {key} to talk.",
    };

    /// <summary>True while the key box waits for a key.</summary>
    public bool IsRecording { get => _hotkeys.IsPaused; set => _hotkeys.IsPaused = value; }

    [RelayCommand]
    private void PressTalkKey(Hotkey? key)
    {
        TalkKeyProblem = key?.SingleKeyProblem
            ?? (key is not null && _hotkeys.FindUse(key, this) is { } use ? $"{key} is already used for {use}." : null);
        if (TalkKeyProblem is null)
            Change(mic => mic with { TalkKey = key?.ToString() });
    }

    private void UpdateTalking()
    {
        var key = IsTalkKeyActive ? TalkKey : null;
        if (key != _reservedKey)
        {
            // Not registered in Windows, because your game needs the key too. This only prevents using it twice.
            _reservedKey = key;
            _hotkeys.Set(this, key is null ? [] : [new HotkeyAction(key, "push-to-talk", null)]);
        }

        _talk.Update(_snapshot.Microphones, _current, Mic.TalkMode, key is null ? 0 : KeyInterop.VirtualKeyFromKey(key.Key));
    }

    // ---- Virtual microphone ----

    /// <summary>The connected devices that pass sound on to a virtual microphone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVirtualOutput))]
    public partial IReadOnlyList<DeviceOption> VirtualOutputs { get; private set; } = [];

    public bool HasVirtualOutput => VirtualOutputs.Count > 0;

    [ObservableProperty]
    public partial DeviceOption? SelectedOutput { get; set; }

    /// <summary>Send your voice to the virtual microphone.</summary>
    public bool IsSending
    {
        get => _settings.Current.IsVirtualMicOn;
        set
        {
            _settings.Current.IsVirtualMicOn = value;
            _settings.Save();
            Refresh();
        }
    }

    /// <summary>What to do in the other app while sending works, otherwise null.</summary>
    [ObservableProperty]
    public partial string? SendingText { get; private set; }

    [ObservableProperty]
    public partial string? SendingProblem { get; private set; }

    /// <summary>Shown when others could hear themselves, otherwise null.</summary>
    [ObservableProperty]
    public partial string? EchoWarning { get; private set; }

    [ObservableProperty]
    public partial VoiceChat VoiceChat { get; private set; } = new(null, false, false);

    public bool SuppressesNoise
    {
        get => Mic.SuppressesNoise;
        set => Change(mic => mic with { SuppressesNoise = value });
    }

    [ObservableProperty]
    public partial string? NoiseProblem { get; private set; }

    public bool HasGate
    {
        get => Mic.HasGate;
        set => Change(mic => mic with { HasGate = value });
    }

    /// <summary>0 to 100, on the same scale as the level meter.</summary>
    public double GateLevel
    {
        get => Mic.GateLevel;
        set
        {
            if ((int)Math.Round(value) is var level && level != Mic.GateLevel)
                Change(mic => mic with { GateLevel = level });
        }
    }

    [ObservableProperty]
    public partial string? GateText { get; private set; }

    /// <summary>Call when outputs come, go or become the default.</summary>
    /// <param name="hasEcho">True when Windows uses a virtual device as the default for sound or calls.</param>
    public void SetOutputs(IReadOnlyList<DeviceOption> outputs, bool hasEcho = false)
    {
        // VB-CABLE has a second input for 16 channels. The normal one goes first.
        var found = outputs.Where(output => VirtualDevice.IsVirtual(output.Name))
            .OrderBy(output => output.Name.Replace(" ", "").Contains("16ch", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (hasEcho == _hasEcho && found.SequenceEqual(VirtualOutputs))
            return;

        _hasEcho = hasEcho;
        _isApplyingState = true;
        VirtualOutputs = found;
        _isApplyingState = false;
        Refresh();
    }

    [RelayCommand]
    private void OpenCablePage()
    {
        try
        {
            Process.Start(new ProcessStartInfo(CablePage) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Could not open a website: {ex}");
        }
    }

    partial void OnSelectedOutputChanged(DeviceOption? value)
    {
        if (_isApplyingState || value?.Id is null)
            return;

        _settings.Current.VirtualOutput = new RuleDevice(value.Id, value.Name);
        _settings.Save();
        Refresh();
    }

    private void UpdateSending()
    {
        var wanted = _settings.Current.VirtualOutput;
        var output = VirtualOutputs.FirstOrDefault(option => option.Id == wanted?.Id)
            ?? VirtualOutputs.FirstOrDefault(option => option.Name == wanted?.Name)
            ?? VirtualOutputs.FirstOrDefault();
        _isApplyingState = true;
        SelectedOutput = output;
        _isApplyingState = false;

        // A virtual microphone as the source would hear itself, over and over.
        var isLoop = _current is not null && VirtualDevice.IsVirtual(_current.FullName);
        _voice.Effects = new VoiceEffects(Mic.SuppressesNoise, Mic.HasGate, Mic.GateLevel / 100.0);
        _voice.Route = IsSending && output?.Id is { } outputId && _current is not null && !isLoop
            ? new VoiceRoute(_current.Id, outputId)
            : null;

        var isRunning = _voice.Route is not null && _voiceStatus.IsRunning;
        SendingText = isRunning ? $"Working. In Discord or your game, choose this microphone: {NameVirtualMicrophone(output!)}." : null;
        SendingProblem = !IsSending || output is null ? null
            : isLoop ? "Choose your real microphone at the top of this page. A virtual one would only hear itself."
            : _voice.Route is null ? null
            : _voiceStatus.Problem;
        NoiseProblem = isRunning ? _voiceStatus.NoiseProblem : null;
        EchoWarning = _hasEcho
            ? "Windows uses the virtual cable as your default output, so friends can hear themselves and all your other sound. Choose your speakers or headset in the Windows sound settings, also for calls."
            : null;
        VoiceChat = new VoiceChat(output?.Id, _voice.Route is not null, _hasEcho);
        ShowGate();
    }

    private void ShowGate() => GateText = !HasGate || SendingText is null ? null
        : _voice.IsGateOpen ? "Open: others hear you now." : "Closed: others hear nothing now.";

    /// <summary>VB-CABLE plays into "CABLE Input", and other apps hear that as the microphone "CABLE Output".</summary>
    private string NameVirtualMicrophone(DeviceOption output)
    {
        var partners = _snapshot.Microphones.Where(mic => output.Name.EndsWith($"({mic.HardwareName})", StringComparison.Ordinal)).ToList();
        return partners.Count == 1 ? partners[0].FullName : "the one that belongs to your virtual cable";
    }

    // ---- Shared ----

    /// <summary>The microphone choices of the active profile.</summary>
    private MicSettings Mic => _settings.Current.Active.Mic;

    private void Change(Func<MicSettings, MicSettings> change)
    {
        Remember(change);
        Refresh();
    }

    private void Remember(Func<MicSettings, MicSettings> change)
    {
        _settings.Current.Active.Mic = change(Mic);
        _settings.Save();
    }

    private void ShowChoices()
    {
        OnPropertyChanged(nameof(SelectedTalkOption));
        OnPropertyChanged(nameof(UsesTalkKey));
        OnPropertyChanged(nameof(TalkKey));
        OnPropertyChanged(nameof(IsTalkKeyActive));
        OnPropertyChanged(nameof(TalkStatus));
        OnPropertyChanged(nameof(IsSending));
        OnPropertyChanged(nameof(SuppressesNoise));
        OnPropertyChanged(nameof(HasGate));
        OnPropertyChanged(nameof(GateLevel));
    }
}
