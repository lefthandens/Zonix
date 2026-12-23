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
/// <param name="owner">The profile it switches to, or null for "mute all".</param>
public sealed partial class HotkeyViewModel(OptionsViewModel options, Profile? owner) : ObservableObject
{
    public Profile? Owner { get; } = owner;

    public string Name => Owner?.Name ?? "Mute all sound";

    public Hotkey? Hotkey => options.GetHotkey(Owner);

    [ObservableProperty]
    public partial string? Problem { get; set; }

    [RelayCommand]
    private void Press(Hotkey? hotkey) => options.SetHotkey(this, hotkey);

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Hotkey));
    }
}

/// <summary>The settings panel.</summary>
public sealed partial class OptionsViewModel : ObservableObject
{
    private readonly SettingsStore _settings;
    private readonly ProfileService _profiles;
    private readonly HotkeyService _hotkeys;
    private readonly StartupService _startup;
    private readonly Action _toggleMute;
    private List<(Profile? Owner, string Name, Hotkey? Hotkey)> _applied = [];

    public OptionsViewModel(
        SettingsStore settings, ProfileService profiles, HotkeyService hotkeys, StartupService startup, Action toggleMute)
    {
        _settings = settings;
        _profiles = profiles;
        _hotkeys = hotkeys;
        _startup = startup;
        _toggleMute = toggleMute;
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

    public Hotkey? GetHotkey(Profile? owner) =>
        Hotkey.Parse(owner is null ? _settings.Current.MuteHotkey : owner.Hotkey);

    public void SetHotkey(HotkeyViewModel item, Hotkey? hotkey)
    {
        if (hotkey is not null && hotkey != item.Hotkey)
        {
            item.Problem = hotkey.Problem
                ?? (Hotkeys.FirstOrDefault(other => other != item && other.Hotkey == hotkey) is { } used
                    ? $"{hotkey} is already used for {used.Name}."
                    : null);
            if (item.Problem is not null)
                return;
        }

        item.Problem = null;
        if (item.Owner is null)
            _settings.Current.MuteHotkey = hotkey?.ToString();
        else
            item.Owner.Hotkey = hotkey?.ToString();
        _settings.Save();
        ApplyHotkeys();
    }

    private void ApplyHotkeys()
    {
        // This also runs for every volume change, so first check whether anything here is different.
        List<Profile?> owners = [null, .. _profiles.Profiles];
        var wanted = owners.Select(owner => (owner, owner?.Name ?? "", GetHotkey(owner))).ToList();
        if (wanted.SequenceEqual(_applied))
            return;

        _applied = wanted;
        _hotkeys.Set(wanted
            .Where(entry => entry.Item3 is not null)
            .Select(entry => (entry.Item3!, entry.owner is { } profile ? () => _profiles.Switch(profile) : _toggleMute))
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
