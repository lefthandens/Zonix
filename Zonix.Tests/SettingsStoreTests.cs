using System.IO;
using Zonix.Services;

namespace Zonix.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private AppSettings LoadFrom(string json)
    {
        File.WriteAllText(_folder.SettingsFile, json);
        using var store = new SettingsStore(_folder.FullName);
        return store.Current;
    }

    [Fact]
    public void First_run_has_the_standard_profiles()
    {
        using var store = new SettingsStore(_folder.FullName);
        Assert.Equal(["Everyday", "Gaming", "Work", "Music"], store.Current.Profiles.Select(p => p.Name));
        Assert.Equal("Everyday", store.Current.ActiveProfile);
    }

    [Fact]
    public void Settings_from_the_previous_version_still_load()
    {
        var settings = LoadFrom("""{ "Theme": "Dark", "ZoneColors": { "a": 2 } }""");
        Assert.Equal(AppTheme.Dark, settings.Theme);
        Assert.Equal(2, settings.ZoneColors["a"]);
        Assert.Equal(4, settings.Profiles.Count);
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("")]
    [InlineData("""{ "Theme": "Purple" }""")]
    [InlineData("[1, 2]")]
    public void A_damaged_file_gives_defaults_and_is_kept(string json)
    {
        Assert.Equal(4, LoadFrom(json).Profiles.Count);
        Assert.Equal(json, File.ReadAllText(_folder.SettingsFile + ".damaged"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{ "Profiles": null, "ZoneColors": null }""")]
    [InlineData("""{ "Profiles": [ null, { "Name": " " } ] }""")]
    public void Missing_parts_are_repaired(string json) => Assert.Equal(4, LoadFrom(json).Profiles.Count);

    [Fact]
    public void Impossible_values_are_repaired()
    {
        var settings = LoadFrom("""
            { "ActiveProfile": "Gone", "Profiles": [
                { "Name": "A", "Rules": { "x": { "Volume": 900 }, "y": null } }, { "Name": "a" }, { "Name": "B", "Rules": null } ] }
            """);
        Assert.Equal(["A", "B"], settings.Profiles.Select(p => p.Name));
        Assert.Equal("A", settings.ActiveProfile);
        Assert.Equal(100, Assert.Single(settings.Profiles[0].Rules).Value.Volume);
    }

    [Fact]
    public void Shortcuts_are_repaired()
    {
        var settings = LoadFrom("""
            { "MuteHotkey": "ctrl + alt + m", "Profiles": [
                { "Name": "A", "Hotkey": "Ctrl+Alt+M" }, { "Name": "B", "Hotkey": "Ctrl+C" }, { "Name": "C", "Hotkey": "Ctrl+Alt+3" } ] }
            """);
        Assert.Equal("Ctrl+Alt+M", settings.MuteHotkey);
        Assert.Equal([null, null, "Ctrl+Alt+3"], settings.Profiles.Select(p => p.Hotkey));
        Assert.True(settings.MinimizeToTray);
    }

    [Fact]
    public void A_locked_file_is_never_replaced()
    {
        const string original = """{ "Theme": "Dark" }""";
        File.WriteAllText(_folder.SettingsFile, original);
        SettingsStore store;
        using (new FileStream(_folder.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
            store = new SettingsStore(_folder.FullName);

        store.Current.Theme = AppTheme.Light;
        store.Save();
        store.Dispose();
        Assert.Equal(original, File.ReadAllText(_folder.SettingsFile));
    }

    [Fact]
    public void The_last_change_is_written_when_closing()
    {
        var store = new SettingsStore(_folder.FullName);
        for (var i = 0; i < 100; i++)
        {
            store.Current.ZoneColors["a"] = i;
            store.Save();
        }

        store.Dispose();
        using var again = new SettingsStore(_folder.FullName);
        Assert.Equal(99, again.Current.ZoneColors["a"]);
        Assert.False(File.Exists(_folder.SettingsFile + ".tmp"));
    }
}
