using System.Runtime.InteropServices;
using System.Windows.Threading;
using Zonix.Audio;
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
    private readonly MicZoneViewModel _page;

    public MicZoneTests()
    {
        _settings = new SettingsStore(_folder.FullName);
        _page = new MicZoneViewModel(_service, _settings, Dispatcher.CurrentDispatcher);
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
        Assert.Null(_settings.Current.Microphone);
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
        Assert.Equal(new RuleDevice("headset", "Headset (UGREEN)"), _settings.Current.Microphone);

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
        _settings.Current.Microphone = new RuleDevice("old", "Headset (UGREEN)");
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
        Assert.Null(store.Current.Microphone);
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
