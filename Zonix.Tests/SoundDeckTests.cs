using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NAudio.Wave;
using System.Windows.Input;
using Zonix.Audio;
using Zonix.Hotkeys;
using Zonix.Profiles;
using Zonix.Services;
using Zonix.Soundboard;
using Zonix.ViewModels;

namespace Zonix.Tests;

public sealed class SoundVoiceTests
{
    /// <summary>Always gives 1.0, a set number of times.</summary>
    private sealed class Ones(int left, int channels = 2) : ISampleProvider
    {
        private int _left = left;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, channels);

        public int Read(float[] buffer, int offset, int count)
        {
            var read = Math.Min(count, _left);
            Array.Fill(buffer, 1f, offset, read);
            _left -= read;
            return read;
        }
    }

    private sealed class Broken : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

        public int Read(float[] buffer, int offset, int count) => throw new InvalidDataException();
    }

    [Fact]
    public void Plays_at_its_volume_and_ends_with_the_file()
    {
        var ended = 0;
        var voice = new SoundVoice("a", new Ones(6), 0.5f, () => ended++);
        var buffer = new float[4];
        Assert.Equal(4, voice.Read(buffer, 0, 4));
        Assert.All(buffer, sample => Assert.Equal(0.5f, sample));
        Assert.False(voice.IsOver);

        Assert.Equal(2, voice.Read(buffer, 0, 4));
        Assert.True(voice.IsOver);
        Assert.Equal(0, voice.Read(buffer, 0, 4));
        Assert.Equal(1, ended);
    }

    [Fact]
    public void Others_can_hear_it_softer()
    {
        var voice = new SoundVoice("a", new Ones(1000), 0.5f, () => { }, gain: 0.5f);
        var buffer = new float[4];
        voice.Read(buffer, 0, 4);
        Assert.All(buffer, sample => Assert.Equal(0.25f, sample));
        voice.Volume = 1; // Your own change counts for both.
        voice.Read(buffer, 0, 4);
        Assert.Equal(0.5f, buffer[3]);
    }

    [Fact]
    public void Stopping_fades_out_instead_of_clicking()
    {
        var voice = new SoundVoice("a", new Ones(1000), 1, () => { });
        var buffer = new float[4];
        voice.Read(buffer, 0, 4);
        voice.Stop();
        Assert.Equal(4, voice.Read(buffer, 0, 4));
        Assert.Equal([0.75f, 0.5f, 0.25f, 0f], buffer);
        Assert.Equal(0, voice.Read(buffer, 0, 4));
    }

    [Fact]
    public void Surround_sound_is_folded_into_two()
    {
        var folded = new SoundFile.StereoSamples(new Ones(12, channels: 6));
        var buffer = new float[8];
        Assert.Equal(4, folded.Read(buffer, 0, 8)); // Two moments of six channels.
        Assert.All(buffer[..4], sample => Assert.Equal(1.2f, sample, 0.001f));
    }

    [Fact]
    public void A_broken_file_ends_only_itself()
    {
        var voice = new SoundVoice("a", new Broken(), 1, () => { });
        Assert.Equal(0, voice.Read(new float[4], 0, 4));
        Assert.True(voice.IsOver);
        Assert.IsType<InvalidDataException>(voice.Problem);
    }
}

public sealed class SoundDeckTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly SoundDeckStore _store;
    private readonly SoundLibrary _library;
    private readonly FakePlayer _player = new();
    private readonly FakePicker _picker = new();
    private readonly FakeHotkeys _hotkeys = new();
    private readonly SettingsStore _settings;
    private readonly SoundDeckViewModel _deck;

    public SoundDeckTests()
    {
        _store = new SoundDeckStore(_folder.FullName);
        _settings = new SettingsStore(_folder.FullName);
        _library = new SoundLibrary(_store, Path.Combine(_folder.FullName, "Sounds"));
        _deck = new SoundDeckViewModel(_library, _player, _picker, _hotkeys, _settings, Dispatcher.CurrentDispatcher);
    }

    public void Dispose()
    {
        _store.Dispose();
        _settings.Dispose();
        _folder.Dispose();
    }

    private string MakeWave(string name, int rate = 44100, int channels = 1, double seconds = 0.5)
    {
        var path = Path.Combine(_folder.FullName, name);
        using var writer = new WaveFileWriter(path, new WaveFormat(rate, 16, channels));
        for (var i = 0; i < rate * seconds * channels; i++)
            writer.WriteSample(0.25f);
        return path;
    }

    private Task Import(params string[] names) => _deck.ImportAsync(names.Select(name => MakeWave(name)).ToList());

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(20);
        Assert.True(condition());
    }

    [Theory]
    [InlineData(44100, 1)]
    [InlineData(48000, 2)]
    [InlineData(22050, 2)]
    public void Every_file_reads_as_48_kHz_stereo(int rate, int channels)
    {
        using var sound = SoundFile.Open(MakeWave("a.wav", rate, channels));
        Assert.Equal(48000, sound.WaveFormat.SampleRate);
        Assert.Equal(2, sound.WaveFormat.Channels);
        var samples = 0;
        var buffer = new float[960];
        for (int read; (read = sound.Read(buffer, 0, buffer.Length)) > 0;)
            samples += read;
        Assert.InRange(samples, 47000, 49000); // Half a second, both sides.
        Assert.Equal(0.5, sound.Duration.TotalSeconds, 0.05);
    }

    [Fact]
    public async Task Imported_sounds_are_copied_and_remembered()
    {
        await Import("Airhorn.wav");
        File.Delete(Path.Combine(_folder.FullName, "Airhorn.wav"));

        var tile = Assert.Single(_deck.Tiles);
        Assert.Equal("Airhorn", tile.Name);
        Assert.False(tile.IsMissing);
        _store.Dispose();

        using var again = new SoundDeckStore(_folder.FullName);
        Assert.Equal("Airhorn", Assert.Single(again.Current.Sounds).Name);
        Assert.Equal([tile.Sound.Id], again.Current.Collections[0].SoundIds);
    }

    [Fact]
    public async Task Files_that_are_no_sound_are_refused_with_a_reason()
    {
        string[] fakes = ["notes.txt", "fake.mp3", "fake.ogg"];
        foreach (var name in fakes)
            File.WriteAllText(Path.Combine(_folder.FullName, name), "hello");
        await _deck.ImportAsync([.. fakes.Select(name => Path.Combine(_folder.FullName, name)), MakeWave("good.wav")]);

        Assert.Equal("good", Assert.Single(_deck.Tiles).Name);
        Assert.Contains("notes.txt isn't an MP3", _deck.Message);
        Assert.Contains("fake.mp3 can't be read", _deck.Message);
        Assert.Contains("fake.ogg can't be read", _deck.Message);
        Assert.Single(Directory.GetFiles(Path.Combine(_folder.FullName, "Sounds")));
    }

    [Fact]
    public async Task Buttons_play_stop_and_change_volume()
    {
        await Import("a.wav");
        var tile = _deck.Tiles[0];
        tile.PlayCommand.Execute(null);
        tile.Volume = 40;
        tile.StopCommand.Execute(null);
        Assert.Equal(["play a 100", "volume a 40", "stop a"], _player.Take(_library));
        tile.PlayCommand.Execute(null);
        Assert.Equal(["play a 40"], _player.Take(_library));
    }

    [Fact]
    public async Task A_missing_file_opens_the_editor_instead_of_playing()
    {
        await Import("a.wav");
        var tile = _deck.Tiles[0];
        File.Delete(_library.GetPath(tile.Sound.File));
        tile.PlayCommand.Execute(null);
        Assert.Empty(_player.Take(_library));
        Assert.Equal("File missing", tile.StatusText);
        Assert.Same(tile, _deck.Edited);

        _picker.Sounds = [MakeWave("b.wav")];
        await tile.ReplaceFileCommand.ExecuteAsync(null);
        Assert.False(tile.IsMissing);
        Assert.Equal("a", tile.Name);
    }

    [Fact]
    public async Task Deleting_removes_the_copy_but_not_the_original()
    {
        await Import("a.wav");
        var tile = _deck.Tiles[0];
        var copy = _library.GetPath(tile.Sound.File);
        tile.EditCommand.Execute(null);
        tile.DeleteCommand.Execute(null);
        Assert.Empty(_deck.Tiles);
        Assert.Null(_deck.Edited);
        Assert.Empty(_library.Collections[0].SoundIds);
        await WaitUntil(() => !File.Exists(copy));
        Assert.True(File.Exists(Path.Combine(_folder.FullName, "a.wav")));
    }

    [Fact]
    public async Task A_button_can_have_its_own_picture()
    {
        await Import("a.wav");
        var tile = _deck.Tiles[0];
        _picker.Picture = Path.Combine(_folder.FullName, "a.wav");
        await tile.ChoosePictureCommand.ExecuteAsync(null);
        Assert.False(tile.HasPicture);
        Assert.Contains("can't be used as a picture", _deck.Message);

        _picker.Picture = Path.Combine(_folder.FullName, "p.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4)));
        using (var file = File.Create(_picker.Picture))
            encoder.Save(file);
        await tile.ChoosePictureCommand.ExecuteAsync(null);
        Assert.True(tile.HasPicture);

        tile.RemovePictureCommand.Execute(null);
        Assert.False(tile.HasPicture);
        await WaitUntil(() => Directory.GetFiles(Path.Combine(_folder.FullName, "Sounds")).Length == 1);
    }

    [Fact]
    public async Task Buttons_can_change_places()
    {
        await Import("a.wav", "b.wav", "c.wav");
        _deck.Tiles[2].TakePlaceOf(_deck.Tiles[0]);
        Assert.Equal(["b", "c", "a"], _deck.Tiles.Select(tile => tile.Name));
        _deck.Tiles[2].MoveEarlierCommand.Execute(null);
        Assert.Equal(["b", "a", "c"], _deck.Tiles.Select(tile => tile.Name));
        _deck.Tiles[0].MoveEarlierCommand.Execute(null); // Already first.
        Assert.Equal(["b", "a", "c"], _deck.Tiles.Select(tile => tile.Name));
        Assert.Equal(["a", "b", "c"], _library.Sounds.Select(sound => sound.Name)); // Only this collection changed.
    }

    [Fact]
    public async Task Collections_keep_their_own_sounds()
    {
        await Import("a.wav");
        _deck.NewCollectionCommand.Execute(null);
        Assert.True(_deck.IsEditingCollection);
        Assert.Empty(_deck.Tiles);
        _deck.CollectionName = "Streams";
        Assert.Equal(["All sounds", "My deck", "Streams"], _deck.Collections.Select(button => button.Name));

        _deck.Collections[0].IsActive = true;
        _deck.Tiles[0].Choices.Single(choice => choice.Name == "Streams").IsIn = true;
        _deck.Collections[2].IsActive = true;
        Assert.Single(_deck.Tiles);

        _deck.DeleteCollectionCommand.Execute(null);
        Assert.Equal(["All sounds", "My deck"], _deck.Collections.Select(button => button.Name));
        Assert.Single(_library.Sounds);
        Assert.Null(_library.Active);
    }

    [Fact]
    public async Task Categories_filter_the_board()
    {
        await Import("a.wav", "b.wav");
        _deck.Tiles[0].Category = "Memes";
        _deck.Category = "Memes";
        Assert.Equal("a", Assert.Single(_deck.Tiles).Name);
        _deck.Category = "Alerts";
        Assert.Equal("No sounds in Alerts here.", _deck.EmptyText);
    }

    [Fact]
    public async Task An_empty_name_is_not_used()
    {
        await Import("a.wav");
        _deck.Tiles[0].Name = "  ";
        Assert.Equal("a", _deck.Tiles[0].Name);
        _deck.Tiles[0].Name = " Horn ";
        Assert.Equal("Horn", _deck.Tiles[0].Name);
    }

    [Fact]
    public void A_looping_file_goes_on_without_a_gap()
    {
        using var sound = SoundFile.Open(MakeWave("a.wav", 48000, 2, 0.1));
        sound.IsLooping = true;
        var buffer = new float[48000]; // Five times as long as the file.
        Assert.Equal(buffer.Length, sound.Read(buffer, 0, buffer.Length));
        Assert.All(buffer, sample => Assert.Equal(0.25f, sample, 0.001f));

        sound.IsLooping = false;
        Assert.InRange(sound.Read(buffer, 0, buffer.Length), 0, 9600);
        Assert.Equal(0, sound.Read(buffer, 0, buffer.Length));
    }

    [Fact]
    public async Task A_sound_plays_on_its_own_device_while_that_is_connected()
    {
        await Import("a.wav");
        var tile = _deck.Tiles[0];
        _deck.SetDevices([new("s", "Speakers"), new("h", "Headset")]);
        tile.SelectedDevice = tile.DeviceOptions.Single(option => option.Id == "h");
        Assert.Equal(new RuleDevice("h", "Headset"), tile.Sound.Device);
        tile.PlayCommand.Execute(null);

        _deck.SetDevices([new("s", "Speakers")]);
        Assert.Contains("Headset isn't connected", tile.WaitingText);
        Assert.Equal("h", tile.SelectedDevice?.Id);
        tile.PlayCommand.Execute(null);

        _deck.SetDevices([new("s", "Speakers"), new("new", "Headset")]); // Windows gave it another ID.
        Assert.Null(tile.WaitingText);
        tile.PlayCommand.Execute(null);
        Assert.Equal(["play a 100 on h", "play a 100", "play a 100 on new"], _player.Take(_library));
    }

    [Fact]
    public async Task Playing_a_repeating_sound_again_stops_it()
    {
        await Import("a.wav");
        var tile = _deck.Tiles[0];
        tile.IsLooping = true;
        tile.PlayCommand.Execute(null);
        _deck.ShowPlaying(new HashSet<string> { tile.Sound.Id });
        tile.PlayCommand.Execute(null);
        Assert.Equal(["loop a True", "play a 100 looping", "stop a"], _player.Take(_library));
    }

    [Fact]
    public async Task Shortcuts_play_sounds_from_every_collection()
    {
        await Import("a.wav");
        _deck.Tiles[0].PressHotkeyCommand.Execute(new Hotkey(ModifierKeys.None, Key.F6));
        Assert.Equal("F6", _deck.Tiles[0].HotkeyText);
        Assert.Contains("F6", _deck.Tiles[0].HotkeyWarning);

        _deck.NewCollectionCommand.Execute(null);
        Assert.Empty(_deck.Tiles);
        _hotkeys.Press(new Hotkey(ModifierKeys.None, Key.F6));
        Assert.Equal(["play a 100"], _player.Take(_library));
    }

    [Fact]
    public async Task A_shortcut_can_be_used_only_once()
    {
        await Import("a.wav", "b.wav");
        var f6 = new Hotkey(ModifierKeys.None, Key.F6);
        var f10 = new Hotkey(ModifierKeys.None, Key.F10);
        _hotkeys.Set("settings", [new HotkeyAction(f10, "Stop all SoundDeck sounds", () => { })]);
        _deck.Tiles[0].PressHotkeyCommand.Execute(f6);

        _deck.Tiles[1].PressHotkeyCommand.Execute(f6);
        Assert.Equal("F6 is already used for a.", _deck.Tiles[1].HotkeyProblem);
        _deck.Tiles[1].PressHotkeyCommand.Execute(f10);
        Assert.Equal("F10 is already used for Stop all SoundDeck sounds.", _deck.Tiles[1].HotkeyProblem);
        Assert.Null(_deck.Tiles[1].Hotkey);

        _deck.Tiles[0].PressHotkeyCommand.Execute(null); // Delete frees it.
        _deck.Tiles[1].PressHotkeyCommand.Execute(f6);
        Assert.Equal(f6, _deck.Tiles[1].Hotkey);
        Assert.Null(_deck.Tiles[1].HotkeyProblem);
    }

    [Fact]
    public async Task A_shortcut_of_another_program_is_shown()
    {
        await Import("a.wav");
        var f6 = new Hotkey(ModifierKeys.None, Key.F6);
        _hotkeys.Refused.Add(f6);
        _deck.Tiles[0].PressHotkeyCommand.Execute(f6);
        Assert.StartsWith("Another program uses this", _deck.Tiles[0].HotkeyProblem);
    }

    [Fact]
    public void Each_profile_shows_its_own_collection()
    {
        _deck.NewCollectionCommand.Execute(null);
        var second = _library.Active!;

        _settings.Current.ActiveProfile = "Work";
        _deck.UpdateProfile();
        Assert.Same(second, _library.Active); // Work never chose one, so nothing changes.
        _deck.Collections[0].IsActive = true;

        _settings.Current.ActiveProfile = "Everyday";
        _deck.UpdateProfile();
        Assert.Same(second, _library.Active);
        _settings.Current.ActiveProfile = "Work";
        _deck.UpdateProfile();
        Assert.Null(_library.Active);

        _library.Delete(second);
        _settings.Current.ActiveProfile = "Everyday"; // Its collection is gone.
        _deck.UpdateProfile();
        Assert.Null(_library.Active);
    }

    [Fact]
    public void Sounds_go_to_voice_chat_only_when_you_turn_it_on()
    {
        _deck.IsSending = true;
        Assert.False(_deck.IsSending); // There is no virtual device.
        Assert.Null(_player.VoiceChat);
        _deck.IsSending = false;

        _deck.SetVoiceChat(new VoiceChat("cable", true, false));
        Assert.True(_deck.CanSend);
        Assert.Null(_player.VoiceChat);

        _deck.IsSending = true;
        _deck.SentVolume = 40;
        Assert.Equal("cable 40", _player.VoiceChat);
        Assert.Contains("your voice and your sounds", _deck.SendingText);

        _deck.SetVoiceChat(new VoiceChat("cable", false, true));
        Assert.Contains("but not your voice", _deck.SendingText);
        Assert.NotNull(_deck.EchoWarning);

        _deck.SetVoiceChat(new VoiceChat(null, false, false)); // The cable is gone.
        Assert.Null(_player.VoiceChat);
        Assert.True(_settings.Current.SendsSounds); // It goes on when the cable is back.
    }

    [Fact]
    public void A_file_edited_by_hand_is_repaired_and_can_never_point_outside_the_folder()
    {
        using var folder = new TempFolder();
        File.WriteAllText(Path.Combine(folder.FullName, "sounddeck.json"), """
            { "Sounds": [ null,
                { "Id": "1", "File": "a.wav", "Volume": 900, "Category": "Nope", "Picture": "..\\x.png" },
                { "Id": "2", "File": "..\\..\\important.wav" }, { "Id": "3", "File": "C:\\x.wav" }, { "Id": "4", "File": ".." } ],
              "Collections": [ { "Id": "c", "SoundIds": [ "1", "1", "2", null ] } ], "ActiveCollection": "gone" }
            """);
        using var store = new SoundDeckStore(folder.FullName);
        var sound = Assert.Single(store.Current.Sounds);
        Assert.Equal((100, "Custom", null), (sound.Volume, sound.Category, sound.Picture));
        Assert.Equal(["1"], Assert.Single(store.Current.Collections).SoundIds);
        Assert.Null(store.Current.ActiveCollection);
    }

    private sealed class FakePicker : IFilePicker
    {
        public IReadOnlyList<string> Sounds { get; set; } = [];
        public IReadOnlyList<string> PickSounds(bool allowSeveral) => Sounds;
        public string? Picture { get; set; }
        public string? PickPicture() => Picture;
    }

    private sealed class FakePlayer : ISoundPlayer
    {
        private readonly List<(string What, string Id, string After)> _requests = [];

#pragma warning disable CS0067 // These tests look at requests only.
        public event Action<IReadOnlySet<string>>? PlayingChanged;
        public event Action<SoundFailure>? Failed;
#pragma warning restore CS0067

        public void Start() { }
        public void Play(string soundId, string path, PlayOptions options) => _requests.Add(("play", soundId,
            $" {options.Volume * 100:0}{(options.DeviceId is null ? "" : " on " + options.DeviceId)}{(options.IsLooping ? " looping" : "")}"));
        public void SetLooping(string soundId, bool isLooping) => _requests.Add(("loop", soundId, $" {isLooping}"));
        public void Stop(string soundId) => _requests.Add(("stop", soundId, ""));
        public void StopAll() => _requests.Add(("stop all", "", ""));
        public void SetVolume(string soundId, float volume) => _requests.Add(("volume", soundId, $" {volume * 100:0}"));
        public string? VoiceChat { get; private set; }
        public void SetVoiceChat(string? deviceId, float volume) => VoiceChat = deviceId is null ? null : $"{deviceId} {volume * 100:0}";
        public void Dispose() { }

        public string[] Take(SoundLibrary library)
        {
            var taken = _requests.Select(r => $"{r.What} {library.Sounds.FirstOrDefault(s => s.Id == r.Id)?.Name}{r.After}").ToArray();
            _requests.Clear();
            return taken;
        }
    }
}
