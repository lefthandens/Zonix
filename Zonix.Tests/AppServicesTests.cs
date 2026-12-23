using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using Zonix.Hotkeys;
using Zonix.Services;

namespace Zonix.Tests;

public sealed class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+1", ModifierKeys.Control | ModifierKeys.Alt, Key.D1)]
    [InlineData("Ctrl+Shift+F5", ModifierKeys.Control | ModifierKeys.Shift, Key.F5)]
    [InlineData("Alt+Shift+Num 7", ModifierKeys.Alt | ModifierKeys.Shift, Key.NumPad7)]
    [InlineData("Ctrl+Alt+Page Up", ModifierKeys.Control | ModifierKeys.Alt, Key.PageUp)]
    [InlineData("F13", ModifierKeys.None, Key.F13)]
    public void Text_and_keys_match_both_ways(string text, ModifierKeys modifiers, Key key)
    {
        var hotkey = new Hotkey(modifiers, key);
        Assert.Equal(text, hotkey.ToString());
        Assert.Equal(hotkey, Hotkey.Parse(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("+")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+C")]
    [InlineData("F5")]
    [InlineData("Ctrl+Alt+Banana")]
    [InlineData("Win+Alt+1")]
    public void Unusable_shortcuts_are_refused(string? text) => Assert.Null(Hotkey.Parse(text));

    [Theory]
    [InlineData("F6", true)]
    [InlineData("Shift+F6", true)]
    [InlineData("Ctrl+Alt+1", true)]
    [InlineData("F12", false)] // Windows keeps it for debugging.
    [InlineData("Alt+F4", false)]
    [InlineData("Ctrl+C", false)]
    [InlineData("A", false)]
    public void Sounds_may_use_a_single_F_key(string text, bool isAllowed) =>
        Assert.Equal(isAllowed, Hotkey.Parse(text, allowsSimple: true) is not null);

    [Fact]
    public void Only_simple_shortcuts_have_a_warning()
    {
        Assert.NotNull(new Hotkey(ModifierKeys.None, Key.F6).Warning);
        Assert.Null(new Hotkey(ModifierKeys.Control | ModifierKeys.Alt, Key.F6).Warning);
        Assert.Null(new Hotkey(ModifierKeys.None, Key.F13).Warning);
    }
    [Fact]
    public void Every_problem_is_explained()
    {
        Assert.NotNull(new Hotkey(ModifierKeys.Control, Key.C).Problem);
        Assert.NotNull(new Hotkey(ModifierKeys.Control | ModifierKeys.Alt, Key.Escape).Problem);
        Assert.NotNull(new Hotkey(ModifierKeys.Control | ModifierKeys.Windows | ModifierKeys.Alt, Key.D1).Problem);
        Assert.Null(new Hotkey(ModifierKeys.Control | ModifierKeys.Alt, Key.D1).Problem);
    }
}

/// <summary>Uses its own registry key, never the real startup list.</summary>
public sealed class StartupServiceTests : IDisposable
{
    private readonly string _key = $@"Software\ZonixTests\{Guid.NewGuid():N}";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);

    [Fact]
    public void Turning_it_on_and_off()
    {
        var startup = new StartupService(@"C:\My Apps\Zonix.exe", _key);
        Assert.False(startup.IsEnabled);

        startup.IsEnabled = true;
        Assert.True(startup.IsEnabled);
        using (var run = Registry.CurrentUser.OpenSubKey($@"{_key}\Run"))
            Assert.Equal("\"C:\\My Apps\\Zonix.exe\" --tray", run!.GetValue("Zonix"));
        Assert.False(new StartupService(@"C:\Other\Zonix.exe", _key).IsEnabled);

        startup.IsEnabled = false;
        Assert.False(startup.IsEnabled);
        startup.IsEnabled = false; // Again is harmless.
    }

    [Fact]
    public void The_switch_in_Task_Manager_counts_too()
    {
        var startup = new StartupService(@"C:\Zonix.exe", _key) { IsEnabled = true };
        using var approved = Registry.CurrentUser.CreateSubKey($@"{_key}\Explorer\StartupApproved\Run");
        approved.SetValue("Zonix", new byte[] { 3, 0, 0, 0 });
        Assert.False(startup.IsEnabled);

        startup.IsEnabled = true;
        Assert.True(startup.IsEnabled);
    }
}

public sealed class LogFileTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string Read(string name) => File.ReadAllText(Path.Combine(_folder.FullName, name));

    [Fact]
    public void Errors_are_written_once_and_information_is_not()
    {
        var log = new LogFile(_folder.FullName);
        log.TraceEvent(null, "", TraceEventType.Error, 0, "It {broke}");
        log.TraceEvent(null, "", TraceEventType.Error, 0, "It {broke}");
        log.TraceEvent(null, "", TraceEventType.Information, 0, "All fine");
        Assert.EndsWith("Error: It {broke}", Assert.Single(Read("zonix.log").Trim().Split('\n')));
    }

    [Fact]
    public void A_big_log_is_replaced()
    {
        var log = new LogFile(_folder.FullName, maxBytes: 100);
        for (var i = 0; i < 20; i++)
            log.Append("Error", $"Problem number {i}");
        Assert.True(new FileInfo(Path.Combine(_folder.FullName, "zonix.log")).Length < 200);
        Assert.Contains("Problem number 19", Read("zonix.log"));
        Assert.True(File.Exists(Path.Combine(_folder.FullName, "zonix.old.log")));
    }
}

public sealed class SingleInstanceTests
{
    [Fact]
    public void A_second_start_shows_the_first()
    {
        var name = $"ZonixTest-{Guid.NewGuid():N}";
        using var shown = new ManualResetEventSlim();
        var first = SingleInstance.TryStart(name, shown.Set);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryStart(name, () => { }));
        Assert.True(shown.Wait(TimeSpan.FromSeconds(5)));

        first.Dispose();
        // Windows lets go of the name a moment later.
        SingleInstance? next = null;
        Assert.True(SpinWait.SpinUntil(() => (next = SingleInstance.TryStart(name, () => { })) is not null, TimeSpan.FromSeconds(5)));
        next!.Dispose();
    }
}
