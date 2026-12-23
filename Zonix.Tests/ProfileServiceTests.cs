using Zonix.Audio;
using Zonix.Profiles;
using Zonix.Services;

namespace Zonix.Tests;

public sealed class ProfileServiceTests : IDisposable
{
    private const string Headset = "headset-id";
    private const string Speakers = "speakers-id";
    private static readonly RuleDevice HeadsetDevice = new(Headset, "Headset (USB)");
    private static readonly AppOnDevice Game = new(Speakers, "game");

    private readonly TempFolder _folder = new();
    private readonly FakeMixer _mixer = new();
    private readonly SettingsStore _settings;
    private readonly ProfileService _service;

    public ProfileServiceTests()
    {
        _settings = new SettingsStore(_folder.FullName);
        _service = new ProfileService(_mixer, _settings);
    }

    public void Dispose()
    {
        _settings.Dispose();
        _folder.Dispose();
    }

    private static AppSnapshot App(string key, int volume = 100, bool muted = false, string? routed = null) =>
        new(key, key, null, false, volume / 100f, muted, routed, false);

    private static ZoneSnapshot Zone(string id, string name, params AppSnapshot[] apps) =>
        new(id, name, "USB", id == Speakers, apps);

    /// <summary>Both devices connected, with these apps on the speakers.</summary>
    private static MixerSnapshot Both(params AppSnapshot[] apps) =>
        new([Zone(Headset, "Headset"), Zone(Speakers, "Speakers", apps)], null);

    private static MixerSnapshot OnlySpeakers(params AppSnapshot[] apps) =>
        new([Zone(Speakers, "Speakers", apps)], null);

    [Fact]
    public void An_app_without_a_rule_is_left_alone()
    {
        _service.Update(Both(App("game", routed: Headset)));
        Assert.Empty(_mixer.Take());
    }

    [Fact]
    public void Choices_are_applied_when_the_app_opens_again()
    {
        _service.Update(Both(App("game")));
        _service.MoveApp(Game, "Game", HeadsetDevice);
        _service.SetVolume(Game, "Game", 30);
        _service.SetMute(Game, "Game", true);
        Assert.Equal(["move game headset-id", "volume game 30", "mute game True"], _mixer.Take());

        _service.Update(Both());
        _service.Update(Both(App("game")));
        Assert.Equal(["volume game 30", "mute game True", "move game headset-id"], _mixer.Take());
    }

    [Fact]
    public void A_rule_is_applied_only_once_while_the_app_is_open()
    {
        _service.SetVolume(Game, "Game", 30);
        _mixer.Take();
        _service.Update(Both(App("game")));
        Assert.Single(_mixer.Take());

        // The user changes the volume in Windows. Zonix must not fight that.
        _service.Update(Both(App("game", volume: 80)));
        Assert.Empty(_mixer.Take());
    }

    [Fact]
    public void Nothing_is_sent_when_the_app_is_already_right()
    {
        _service.MoveApp(Game, "Game", HeadsetDevice);
        _service.SetVolume(Game, "Game", 30);
        _mixer.Take();
        _service.Update(Both());
        _service.Update(Both(App("game", volume: 30, routed: Headset)));
        Assert.Empty(_mixer.Take());
    }

    [Fact]
    public void Unplugging_falls_back_and_returning_restores()
    {
        _service.Update(Both(App("game")));
        _service.MoveApp(Game, "Game", HeadsetDevice);
        _mixer.Take();

        _service.Update(OnlySpeakers(App("game", routed: Headset)));
        Assert.Equal(["move game default"], _mixer.Take());
        Assert.Equal("Headset (USB)", _service.GetAwaitedDevice("game"));

        _service.Update(OnlySpeakers(App("game")));
        Assert.Empty(_mixer.Take());

        _service.Update(Both(App("game")));
        Assert.Equal(["move game headset-id"], _mixer.Take());
        Assert.Null(_service.GetAwaitedDevice("game"));
    }

    [Fact]
    public void An_app_opened_while_its_device_is_missing_moves_when_it_returns()
    {
        _service.MoveApp(Game, "Game", HeadsetDevice);
        _service.Update(Both());
        _mixer.Take();
        _service.Update(OnlySpeakers(App("game")));
        Assert.Empty(_mixer.Take());
        _service.Update(Both(App("game")));
        Assert.Equal(["move game headset-id"], _mixer.Take());
    }

    [Fact]
    public void Reconnecting_does_not_reset_the_volume()
    {
        _service.MoveApp(Game, "Game", HeadsetDevice);
        _service.SetVolume(Game, "Game", 30);
        _service.Update(Both(App("game", 30, routed: Headset)));
        _service.Update(OnlySpeakers(App("game", 75)));
        _mixer.Take();
        _service.Update(Both(App("game", 75)));
        Assert.Equal(["move game headset-id"], _mixer.Take());
    }

    [Fact]
    public void A_device_with_a_new_id_is_recognized_by_name()
    {
        _service.MoveApp(Game, "Game", new RuleDevice("old-id", "Headset (USB)"));
        _service.Update(Both());
        _mixer.Take();
        _service.Update(Both(App("game")));
        Assert.Equal(["move game headset-id"], _mixer.Take());
    }

    [Fact]
    public void Two_devices_with_the_same_name_are_not_guessed()
    {
        _service.MoveApp(Game, "Game", new RuleDevice("old-id", "Headset (USB)"));
        _service.Update(Both());
        _mixer.Take();
        _service.Update(new([Zone("a", "Headset"), Zone("b", "Headset"), Zone(Speakers, "Speakers", App("game"))], null));
        Assert.Empty(_mixer.Take());
    }

    [Fact]
    public void Switching_profile_applies_its_rules_to_open_apps()
    {
        _service.Update(Both(App("game"), App("music")));
        _service.SetVolume(Game, "Game", 30);
        var gaming = _service.Profiles.Single(p => p.Name == "Gaming");
        gaming.Rules["game"] = new AppRule { AppName = "Game", Device = HeadsetDevice, Volume = 90 };
        _mixer.Take();

        _service.Switch(gaming);
        Assert.Equal(["volume game 90", "move game headset-id"], _mixer.Take()); // Music has no rule and stays as it is.
        Assert.Equal(30, _service.Profiles[0].Rules["game"].Volume); // The other profile kept its own choice.
    }

    [Fact]
    public void Changes_are_saved_in_the_active_profile_only()
    {
        _service.Switch(_service.Profiles.Single(p => p.Name == "Music"));
        _service.SetVolume(Game, "Game", 55);
        Assert.Equal(55, _service.Active.Rules["game"].Volume);
        Assert.All(_service.Profiles.Where(p => p.Name != "Music"), p => Assert.Empty(p.Rules));
    }

    [Fact]
    public void System_sounds_are_changed_but_not_remembered()
    {
        _service.SetVolume(new AppOnDevice(Speakers, AppIdentity.SystemSounds.Key), "System Sounds", 10);
        Assert.Single(_mixer.Take());
        Assert.Empty(_service.Active.Rules);
    }

    [Fact]
    public void A_new_profile_starts_as_a_separate_copy()
    {
        _service.SetVolume(Game, "Game", 30);
        var original = _service.Active;
        var copy = _service.Add();
        _service.SetVolume(Game, "Game", 80);
        Assert.Same(copy, _service.Active);
        Assert.Equal(80, copy.Rules["game"].Volume);
        Assert.Equal(30, original.Rules["game"].Volume);
        Assert.NotEqual(copy.Name, _service.Add().Name);
    }

    [Fact]
    public void Renaming_checks_the_name()
    {
        var active = _service.Active;
        Assert.NotNull(_service.Rename(active, "  "));
        Assert.NotNull(_service.Rename(active, "gaming"));
        Assert.NotNull(_service.Rename(active, new string('x', ProfileService.MaxNameLength + 1)));
        Assert.Null(_service.Rename(active, " Streaming "));
        Assert.Equal("Streaming", _service.Active.Name);
    }

    [Fact]
    public void Deleting_the_active_profile_switches_and_the_last_one_stays()
    {
        while (_service.Profiles.Count > 1)
            _service.Delete(_service.Active);
        _service.Delete(_service.Active);
        Assert.Same(_service.Profiles.Single(), _service.Active);
    }

    [Fact]
    public void A_failed_move_is_forgotten_but_the_volume_is_kept()
    {
        _service.MoveApp(Game, "Game", HeadsetDevice);
        _service.SetVolume(Game, "Game", 30);
        _service.ForgetFailedMove("game", null); // A different move failed.
        Assert.NotNull(_service.Active.Rules["game"].Device);
        _service.ForgetFailedMove("game", Headset);
        Assert.Null(_service.Active.Rules["game"].Device);
        Assert.Equal(30, _service.Active.Rules["game"].Volume);
    }

    [Fact]
    public void Rules_survive_a_restart()
    {
        _service.MoveApp(Game, "Game", HeadsetDevice);
        _service.SetVolume(Game, "Game", 30);
        _settings.Dispose();

        using var settings = new SettingsStore(_folder.FullName);
        var mixer = new FakeMixer();
        new ProfileService(mixer, settings).Update(Both(App("game")));
        Assert.Equal(["volume game 30", "move game headset-id"], mixer.Take());
    }

    [Theory]
    [InlineData(@"C:\Users\A\AppData\Local\Discord\app-1.0.9032\Discord.exe", @"c:\users\a\appdata\local\discord\app-*\discord.exe")]
    [InlineData(@"C:\Games\app-store\Game.exe", @"c:\games\app-store\game.exe")]
    public void App_updates_keep_the_same_key(string path, string key) => Assert.Equal(key, AppIdentity.GetKey(path));
}
