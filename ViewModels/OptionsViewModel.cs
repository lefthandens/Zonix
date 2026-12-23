using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zonix.Hotkeys;
using Zonix.Profiles;
using Zonix.Services;

namespace Zonix.ViewModels;

/// <summary>One shortcut in the settings panel.</summary>
/// <param name="owner">The profile it switches to, null for "mute all", or <see cref="OptionsViewModel.StopSounds"/>.</param>
public sealed partial class HotkeyViewModel(OptionsViewModel options, object? owner) : ObservableObject
{
    public object? Owner { get; } = owner;

    public string Name => OptionsViewModel.GetName(Owner);

    public Hotkey? Hotkey => options.GetHotkey(Owner);

    public string? Warning => Hotkey?.Warning;

    [ObservableProperty]
    public partial string? Problem { get; set; }

    [RelayCommand]
    private void Press(Hotkey? hotkey) => options.SetHotkey(this, hotkey);

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Hotkey));
        OnPropertyChanged(nameof(Warning));
    }
}

/// <summary>The settings panel.</summary>
public sealed partial class OptionsViewModel : ObservableObject
{
    /// <summary>Stands for the shortcut that stops all SoundDeck sounds.</summary>
    public static readonly object StopSounds = new();

    private readonly SettingsStore _settings;
    private readonly ProfileService _profiles;
    private readonly IHotkeyService _hotkeys;
    private readonly StartupService _startup;
    private readonly Action _toggleMute;
    private readonly Action _stopSounds;
    private List<(object? Owner, string Name, Hotkey? Hotkey)> _applied = [];

    public OptionsViewModel(
        SettingsStore settings, ProfileService profiles, IHotkeyService hotkeys, StartupService startup, Action toggleMute,
        Action stopSounds)
    {
        _settings = settings;
        _profiles = profiles;
        _hotkeys = hotkeys;
        _startup = startup;
        _toggleMute = toggleMute;
        _stopSounds = stopSounds;
        _profiles.Changed += ApplyHotkeys;
        ApplyHotkeys();
    }

    public ObservableCollection<HotkeyViewModel> Hotkeys { get; } = [];

    public string Version { get; } = $"Zonix {typeof(OptionsViewModel).Assembly.GetName().Version?.ToString(3)}";

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string? StartupProblem { get; private set; }

    public bool MinimizeToTray
    {
        get => _settings.Current.MinimizeToTray;
        set
        {
            _settings.Current.MinimizeToTray = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public bool ShowVirtualDevices
    {
        get => _settings.Current.ShowVirtualDevices;
        set
        {
            _settings.Current.ShowVirtualDevices = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public bool StartWithWindows
    {
        get
        {
            try
            {
                return _startup.IsEnabled;
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Could not read the startup setting: {ex}");
                return false;
            }
        }
        set
        {
            try
            {
                _startup.IsEnabled = value;
                StartupProblem = null;
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Could not change the startup setting: {ex}");
                StartupProblem = "Windows didn't allow this change. A security program may be blocking it.";
            }

            OnPropertyChanged();
        }
    }

    /// <summary>True while a shortcut box waits for keys.</summary>
    public bool IsRecording
    {
        get => _hotkeys.IsPaused;
        set
        {
            _hotkeys.IsPaused = value;
            if (!value)
                ShowTaken();
        }
    }

    partial void OnIsOpenChanged(bool value)
    {
        IsRecording = false;
        ShowTaken();
        OnPropertyChanged(nameof(StartWithWindows)); // It can also be changed in Task Manager.
    }

    [RelayCommand]
    private void Open() => IsOpen = true;

    [RelayCommand]
    private void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(AppFolders.Logs);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppFolders.Logs}\""))?.Dispose();
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Could not open the log folder: {ex}");
        }
    }

    public static string GetName(object? owner) => owner switch
    {
        null => "Mute all sound",
        Profile profile => profile.Name,
        _ => "Stop all SoundDeck sounds",
    };

    public Hotkey? GetHotkey(object? owner) => owner switch
    {
        null => Hotkey.Parse(_settings.Current.MuteHotkey),
        Profile profile => Hotkey.Parse(profile.Hotkey),
        _ => Hotkey.Parse(_settings.Current.StopSoundsHotkey, allowsSimple: true),
    };
    public void SetHotkey(HotkeyViewModel item, Hotkey? hotkey)
    {
        if (hotkey is not null && hotkey != item.Hotkey)
        {
            item.Problem = hotkey.GetProblem(allowsSimple: item.Owner == StopSounds)
                ?? (Hotkeys.FirstOrDefault(other => other != item && other.Hotkey == hotkey) is { } used
                    ? $"{hotkey} is already used for {used.Name}."
                    : null)
                ?? (_hotkeys.FindUse(hotkey, this) is { } use ? $"{hotkey} is already used for {use}." : null);
            if (item.Problem is not null)
                return;
        }

        item.Problem = null;
        if (item.Owner is null)
            _settings.Current.MuteHotkey = hotkey?.ToString();
        else if (item.Owner is Profile profile)
            profile.Hotkey = hotkey?.ToString();
        else
            _settings.Current.StopSoundsHotkey = hotkey?.ToString();
        _settings.Save();
        ApplyHotkeys();
    }

    private void ApplyHotkeys()
    {
        // This also runs for every volume change, so first check whether anything here is different.
        List<object?> owners = [null, StopSounds, .. _profiles.Profiles];
        var wanted = owners.Select(owner => (owner, GetName(owner), GetHotkey(owner))).ToList();
        if (wanted.SequenceEqual(_applied))
            return;

        _applied = wanted;
        _hotkeys.Set(this, wanted
            .Where(entry => entry.Item3 is not null)
            .Select(entry => new HotkeyAction(entry.Item3!, entry.Item2, entry.owner switch
            {
                null => _toggleMute,
                Profile profile => () => _profiles.Switch(profile),
                _ => _stopSounds,
            }))
            .ToList());

        if (!Hotkeys.Select(item => item.Owner).SequenceEqual(owners))
        {
            Hotkeys.Clear();
            foreach (var owner in owners)
                Hotkeys.Add(new HotkeyViewModel(this, owner));
        }

        foreach (var item in Hotkeys)
            item.Refresh();
        ShowTaken();
    }

    private void ShowTaken()
    {
        if (_hotkeys.IsPaused)
            return;

        foreach (var item in Hotkeys)
        {
            item.Problem = item.Hotkey is { } hotkey && _hotkeys.Taken.Contains(hotkey)
                ? "Another program uses this now, so it doesn't work here."
                : null;
        }
    }
}
