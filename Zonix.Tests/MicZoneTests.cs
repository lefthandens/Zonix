using System.Runtime.InteropServices;
using System.Windows.Threading;
using System.Windows.Input;
using Zonix.Audio;
using Zonix.Hotkeys;
using Zonix.Profiles;
using Zonix.Services;
using Zonix.ViewModels;

namespace Zonix.Tests;

public sealed class SoundLevelTests
{
    [Fact]
    public void The_peak_is_the_loudest_sample_in_either_direction()
    {
        float[] samples = [0.1f, -0.5f, 0.3f];
        Assert.Equal(0.5f, SoundLevel.FindPeak(MemoryMarshal.AsBytes(samples.AsSpan())));
    }

    [Fact]
    public void Strange_samples_never_break_the_meter()
    {
        float[] samples = [float.NaN, float.PositiveInfinity, 3f];
        Assert.Equal(1f, SoundLevel.FindPeak(MemoryMarshal.AsBytes(samples.AsSpan())));
        Assert.Equal(0f, SoundLevel.FindPeak([]));
    }

    [Theory]
    [InlineData(0f, LevelState.Silent, 0.0)]
    [InlineData(0.001f, LevelState.Silent, 0.0)] // -60 dB
    [InlineData(0.01f, LevelState.Low, 0.333)] // -40 dB
    [InlineData(0.1f, LevelState.Normal, 0.667)] // -20 dB
    [InlineData(1f, LevelState.High, 1.0)] // 0 dB
    public void Levels_have_a_state_and_a_place(float peak, LevelState state, double position)
    {
        Assert.Equal(state, SoundLevel.Judge(peak));
        Assert.Equal(position, SoundLevel.ToPosition(peak), 0.001);
    }
}

public sealed class MicZoneTests : IDisposable
{
    private static readonly Microphone Array = new("array", "Microphone Array", "Realtek", true, true, false, 0.8f, false);
    private static readonly Microphone Headset = new("headset", "Headset", "UGREEN", false, false, true, 0.5f, false);

    private readonly TempFolder _folder = new();
    private readonly SettingsStore _settings;
    private readonly FakeMicrophones _service = new();
    private readonly FakeVoice _voice = new();
    private readonly FakeHotkeys _hotkeys = new();
    private readonly HashSet<int> _keysDown = [];
    private readonly PushToTalk _talk;
    private readonly MicZoneViewModel _page;
    private DateTime _now = DateTime.UtcNow;

    public MicZoneTests()
    {
        _settings = new SettingsStore(_folder.FullName);
        _talk = new PushToTalk(_service, _settings, _keysDown.Contains);
        _page = new MicZoneViewModel(_service, _talk, _voice, _hotkeys, _settings, Dispatcher.CurrentDispatcher);
    }

    public void Dispose()
    {
        _settings.Dispose();
        _folder.Dispose();
    }

    private void Show(params Microphone[] microphones) => _page.Apply(new MicrophoneSnapshot(microphones, null, null));

    private void Choose(string id) => _page.SelectedOption = _page.Options.First(option => option.Id == id);

    [Fact]
    public void Starts_with_the_Windows_default_and_changes_nothing()
    {
        Show(Headset, Array);
        Assert.Equal("Microphone Array", _page.Name);
        Assert.Equal(80, _page.Volume);
        Assert.Null(_page.StatusMessage);
        Assert.Empty(_service.Requests);
        Assert.Null(_settings.Current.Active.Mic.Device);
    }

    [Fact]
    public void Volume_and_mute_go_to_the_shown_microphone()
    {
        Show(Array, Headset);
        Choose("headset");
        Assert.Equal(50, _page.Volume);
        Assert.Empty(_service.Requests);

        _page.Volume = 30;
        _page.ToggleMuteCommand.Execute(null);
        Assert.Equal(["volume headset 30", "mute headset True"], _service.Requests);
    }

    [Fact]
    public void An_older_value_does_not_move_the_slider_back()
    {
        Show(Array);
        _page.Volume = 30;
        Show(Array with { Volume = 0.6f });
        Assert.Equal(30, _page.Volume);
    }

    [Fact]
    public void A_chosen_microphone_is_remembered_while_it_is_away()
    {
        Show(Array, Headset);
        Choose("headset");
        Assert.Equal(new RuleDevice("headset", "Headset (UGREEN)"), _settings.Current.Active.Mic.Device);

        Show(Array);
        Assert.Equal("Microphone Array", _page.Name);
        Assert.Contains("Headset (UGREEN) isn't connected", _page.WaitingText);
        Assert.Equal("headset", _page.SelectedOption?.Id);

        Show(Array, Headset);
        Assert.Equal("Headset", _page.Name);
        Assert.Null(_page.WaitingText);
    }

    [Fact]
    public void A_microphone_with_a_new_ID_is_recognized_by_name()
    {
        _settings.Current.Active.Mic = new MicSettings { Device = new RuleDevice("old", "Headset (UGREEN)") };
        Show(Array, Headset);
        Assert.Equal("Headset", _page.Name);
        Assert.Equal("headset", _page.SelectedOption?.Id);
    }

    [Fact]
    public void Measures_only_while_you_see_the_page()
    {
        Show(Array);
        Assert.Null(_service.MeasuredId);
        _page.SetVisible(true);
        Assert.Equal("array", _service.MeasuredId);
        _page.SetVisible(false);
        Assert.Null(_service.MeasuredId);
        Assert.False(_service.IsWatching);
    }

    [Fact]
    public void A_muted_microphone_is_not_opened()
    {
        _page.SetVisible(true);
        Show(Array with { IsMuted = true });
        Assert.Null(_service.MeasuredId);
        Assert.Equal("Muted", _page.LevelText);

        _page.IsMuted = false;
        Assert.Equal("array", _service.MeasuredId);
    }

    [Fact]
    public void A_Bluetooth_microphone_is_only_opened_after_you_agree()
    {
        _page.SetVisible(true);
        Show(Headset);
        Assert.True(_page.AsksToMeasure);
        Assert.Null(_service.MeasuredId);

        _page.AllowMeasuringCommand.Execute(null);
        Assert.False(_page.AsksToMeasure);
        Assert.Equal("headset", _service.MeasuredId);
    }

    [Fact]
    public void The_meter_jumps_up_and_falls_smoothly()
    {
        _page.SetVisible(true);
        Show(Array);
        _service.Level = 0.1f;
        _page.Tick();
        Assert.Equal(0.667, _page.Level, 0.001);
        Assert.Equal("Good level", _page.LevelText);

        _page.Tick();
        Assert.Equal(0.637, _page.Level, 0.001);
    }

    [Fact]
    public void Without_a_microphone_there_is_a_message()
    {
        Show();
        Assert.False(_page.HasMicrophone);
        Assert.StartsWith("No microphone found", _page.StatusMessage);
    }

    [Theory]
    [InlineData("""{ "Microphone": { "Id": null, "Name": "x" } }""")]
    [InlineData("""{ "Microphone": { "Id": "x" } }""")]
    [InlineData("""{ "Microphone": null }""")]
    public void An_impossible_choice_in_the_file_becomes_the_default(string json)
    {
        using var folder = new TempFolder();
        System.IO.File.WriteAllText(folder.SettingsFile, json);
        using var store = new SettingsStore(folder.FullName);
        Assert.Null(store.Current.Active.Mic.Device);
    }

    private const int V = 0x56;
    private static readonly Microphone Cable =
        new("cable", "CABLE Output", "VB-Audio Virtual Cable", false, false, false, 1f, false);

    private void UseTalkKey(TalkMode mode)
    {
        _page.SelectedTalkOption = _page.TalkOptions.Single(option => option.Mode == mode);
        _page.PressTalkKeyCommand.Execute(new Hotkey(ModifierKeys.None, Key.V));
    }

    /// <summary>Moves the clock and looks at the key.</summary>
    private void Look(bool isDown, int milliseconds = 10)
    {
        if (isDown)
            _keysDown.Add(V);
        else
            _keysDown.Clear();
        _now += TimeSpan.FromMilliseconds(milliseconds);
        _talk.Look(_now);
    }

    [Fact]
    public void Holding_the_key_opens_the_microphone()
    {
        Show(Array);
        UseTalkKey(TalkMode.Hold);
        Assert.Equal("Muted. Hold V to talk.", _page.TalkStatus);
        Look(false);
        Look(true);
        Look(false, 100); // Still on, for the end of the word.
        Assert.Equal(["mute array True", "mute array False"], _service.Requests);
        Look(false, 150);
        Assert.Equal("mute array True", _service.Requests[^1]);
        Assert.Equal(3, _service.Requests.Count);
    }

    [Fact]
    public void In_the_other_mode_each_press_switches()
    {
        Show(Array);
        UseTalkKey(TalkMode.Toggle);
        Look(false);
        Look(true);
        Look(true, 300); // Holding it changes nothing.
        Look(false);
        Assert.Equal(["mute array True", "mute array False"], _service.Requests);
        Look(true);
        Assert.Equal("mute array True", _service.Requests[^1]);
    }

    [Fact]
    public void Without_a_key_nothing_is_muted()
    {
        Show(Array);
        _page.SelectedTalkOption = _page.TalkOptions.Single(option => option.Mode == TalkMode.Hold);
        Look(false);
        Assert.Empty(_service.Requests);
        Assert.StartsWith("Choose a key", _page.TalkStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Turning_it_off_gives_the_microphone_its_own_state_back(bool wasMuted)
    {
        Show(Array with { IsMuted = wasMuted });
        UseTalkKey(TalkMode.Hold);
        Look(false);
        _page.SelectedTalkOption = _page.TalkOptions[0];
        Look(true);
        Assert.Equal($"mute array {wasMuted}", _service.Requests[^1]);
        Assert.Empty(_settings.Current.MutedByZonix);
    }

    [Fact]
    public void Closing_Zonix_gives_the_microphone_back()
    {
        Show(Array);
        UseTalkKey(TalkMode.Hold);
        Look(false);
        _talk.Dispose();
        Assert.Equal("mute array False", _service.Requests[^1]);
        Assert.Empty(_settings.Current.MutedByZonix);
    }

    [Fact]
    public void After_a_crash_or_unplugging_the_microphone_is_unmuted_when_it_is_there()
    {
        _settings.Current.MutedByZonix["headset"] = false;
        Show(Array);
        Assert.Empty(_service.Requests);
        Show(Array, Headset with { IsMuted = true });
        Assert.Equal(["mute headset False"], _service.Requests);
        Assert.Empty(_settings.Current.MutedByZonix);
    }

    [Fact]
    public void The_talk_key_must_be_one_free_key()
    {
        Show(Array);
        _hotkeys.Set("deck", [new HotkeyAction(new Hotkey(ModifierKeys.None, Key.F6), "Airhorn", () => { })]);
        _page.PressTalkKeyCommand.Execute(new Hotkey(ModifierKeys.None, Key.F6));
        Assert.Equal("F6 is already used for Airhorn.", _page.TalkKeyProblem);
        _page.PressTalkKeyCommand.Execute(new Hotkey(ModifierKeys.Control, Key.V));
        Assert.StartsWith("Use one key", _page.TalkKeyProblem);
        Assert.Null(_page.TalkKey);

        UseTalkKey(TalkMode.Hold);
        Assert.Null(_page.TalkKeyProblem);
        Assert.Equal("push-to-talk", _hotkeys.FindUse(new Hotkey(ModifierKeys.None, Key.V), "deck"));
    }

    [Fact]
    public void Each_profile_has_its_own_microphone_settings()
    {
        Show(Array, Headset);
        _page.Volume = 30;
        UseTalkKey(TalkMode.Hold);
        Look(false);

        _settings.Current.ActiveProfile = "Work";
        _page.UpdateProfile();
        Assert.False(_page.UsesTalkKey);
        Assert.Equal("mute array False", _service.Requests[^1]); // And no volume, because Work never had one.

        _settings.Current.ActiveProfile = "Everyday";
        _page.UpdateProfile();
        Assert.True(_page.IsTalkKeyActive);
        Assert.Equal("volume array 30", _service.Requests[^1]);
    }

    [Fact]
    public void The_microphone_of_an_older_version_goes_to_every_profile()
    {
        using var folder = new TempFolder();
        System.IO.File.WriteAllText(folder.SettingsFile, """{ "Microphone": { "Id": "x", "Name": "Mic (USB)" } }""");
        using var store = new SettingsStore(folder.FullName);
        Assert.All(store.Current.Profiles, profile => Assert.Equal(new RuleDevice("x", "Mic (USB)"), profile.Mic.Device));
        Assert.Null(store.Current.Microphone);
    }

    [Fact]
    public void Impossible_microphone_settings_are_repaired()
    {
        using var folder = new TempFolder();
        System.IO.File.WriteAllText(folder.SettingsFile,
            """{ "MutedByZonix": null, "VirtualOutput": { "Id": "" }, "Profiles": [ { "Name": "A", "Mic": { "Volume": 900, "TalkMode": 7, "TalkKey": "Ctrl+V", "GateLevel": -4 } } ] }""");
        using var store = new SettingsStore(folder.FullName);
        Assert.Equal(new MicSettings { Volume = 100, GateLevel = 0 }, store.Current.Active.Mic);
        Assert.Empty(store.Current.MutedByZonix);
        Assert.Null(store.Current.VirtualOutput);
    }

    [Fact]
    public void The_voice_goes_only_to_a_virtual_device()
    {
        Show(Array, Cable);
        _page.SetOutputs([new("s", "Speakers (Realtek)")]);
        _page.IsSending = true;
        Assert.False(_page.HasVirtualOutput);
        Assert.Null(_voice.Route);

        _page.SetOutputs([new("s", "Speakers (Realtek)"), new("c", "CABLE Input (VB-Audio Virtual Cable)")]);
        Assert.Equal(new VoiceRoute("array", "c"), _voice.Route);
        _page.ShowVoiceStatus(new VoiceStatus(true, null, null));
        Assert.Contains("CABLE Output (VB-Audio Virtual Cable)", _page.SendingText);

        _page.IsSending = false;
        Assert.Null(_voice.Route);
        Assert.Null(_page.SendingText);
    }

    [Fact]
    public void The_normal_cable_is_used_and_echo_is_reported()
    {
        Show(Array, Cable);
        _page.SetOutputs([new("16", "CABLE In 16 Ch (VB-Audio Virtual Cable)"), new("c", "CABLE Input (VB-Audio Virtual Cable)")]);
        Assert.Equal(new VoiceChat("c", false, false), _page.VoiceChat);
        Assert.Null(_page.EchoWarning);

        _page.IsSending = true;
        _page.SetOutputs(_page.VirtualOutputs, hasEcho: true);
        Assert.Equal(new VoiceChat("c", true, true), _page.VoiceChat);
        Assert.NotNull(_page.EchoWarning);
    }

    [Fact]
    public void A_virtual_microphone_never_hears_itself()
    {
        Show(Array, Cable);
        _page.SetOutputs([new("c", "CABLE Input (VB-Audio Virtual Cable)")]);
        _page.IsSending = true;
        Choose("cable");
        Assert.Null(_voice.Route);
        Assert.StartsWith("Choose your real microphone", _page.SendingProblem);
    }

    private sealed class FakeVoice : IVoiceService
    {
#pragma warning disable CS0067 // The tests hand over the status themselves.
        public event Action<VoiceStatus>? StatusChanged;
#pragma warning restore CS0067

        public VoiceRoute? Route { get; set; }
        public VoiceEffects Effects { get; set; } = new(false, false, 0);
        public bool IsGateOpen => false;
        public void Start() { }
        public void Dispose() { }
    }

    private sealed class FakeMicrophones : IMicrophoneService
    {
#pragma warning disable CS0067 // The tests hand over snapshots themselves.
        public event Action<MicrophoneSnapshot>? SnapshotChanged;
#pragma warning restore CS0067

        public List<string> Requests { get; } = [];
        public float Level { get; set; }
        public bool IsWatching { get; set; }
        public string? MeasuredId { get; set; }

        public void Start() { }

        public float TakeLevel()
        {
            var level = Level;
            Level = 0;
            return level;
        }

        public void SetVolume(string id, float volume) => Requests.Add($"volume {id} {volume * 100:0}");
        public void SetMute(string id, bool isMuted) => Requests.Add($"mute {id} {isMuted}");
        public void Dispose() { }
    }
}
