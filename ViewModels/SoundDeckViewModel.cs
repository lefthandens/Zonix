using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zonix.Audio;
using Zonix.Hotkeys;
using Zonix.Profiles;
using Zonix.Services;
using Zonix.Soundboard;

namespace Zonix.ViewModels;

/// <summary>One button in the collection switch.</summary>
/// <param name="collection">Null means all sounds.</param>
public sealed class CollectionButton(SoundLibrary library, SoundCollection? collection) : ObservableObject
{
    public SoundCollection? Collection { get; } = collection;

    public string Name => Collection?.Name ?? "All sounds";

    public bool IsActive
    {
        get => library.Active == Collection;
        set
        {
            if (value && !IsActive)
                library.Active = Collection;
        }
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(IsActive));
    }
}

/// <summary>The SoundDeck page: a board of sound buttons, in collections.</summary>
public sealed partial class SoundDeckViewModel : ObservableObject
{
    private const string AnyCategory = "All categories";

    private readonly SoundLibrary _library;
    private readonly ISoundPlayer _player;
    private readonly IFilePicker _picker;
    private readonly IHotkeyService _hotkeys;
    private readonly SettingsStore _settings;
    private Profile _shownProfile;
    private VoiceChat _voiceChat = new(null, false, false);
    private List<(Sound Sound, string Name, Hotkey Hotkey)> _appliedHotkeys = [];
    private IReadOnlySet<string> _playing = new HashSet<string>();

    public SoundDeckViewModel(
        SoundLibrary library, ISoundPlayer player, IFilePicker picker, IHotkeyService hotkeys,
        SettingsStore settings, Dispatcher dispatcher)
    {
        _library = library;
        _player = player;
        _picker = picker;
        _hotkeys = hotkeys;
        _settings = settings;
        _shownProfile = settings.Current.Active;
        _hotkeys.Registered += ShowTaken;
        _library.Changed += Refresh;
        _player.PlayingChanged += playing => dispatcher.InvokeAsync(() => ShowPlaying(playing));
        _player.Failed += failure => dispatcher.InvokeAsync(() => ShowFailure(failure));
        Refresh();
    }

    public ObservableCollection<CollectionButton> Collections { get; } = [];

    public ObservableCollection<SoundTileViewModel> Tiles { get; } = [];

    public IReadOnlyList<string> Categories { get; } = [AnyCategory, .. SoundCategories.All];

    [ObservableProperty]
    public partial string Category { get; set; } = AnyCategory;

    /// <summary>The sound in the editor, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorOpen))]
    public partial SoundTileViewModel? Edited { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorOpen))]
    public partial bool IsEditingCollection { get; private set; }

    public bool IsEditorOpen => Edited is not null || IsEditingCollection;

    [ObservableProperty]
    public partial bool IsConfirmingDelete { get; private set; }

    /// <summary>False for "All sounds", which can't be renamed or deleted.</summary>
    public bool CanEditCollection => _library.Active is not null;

    public string CollectionName
    {
        get => _library.Active?.Name ?? "";
        set
        {
            if (_library.Active is { } active)
                _library.Rename(active, value);
            OnPropertyChanged(); // An empty name is not used, so show the old one again.
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopAllCommand))]
    public partial bool IsAnythingPlaying { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddText))]
    public partial bool IsImporting { get; private set; }

    public string AddText => IsImporting ? "Adding…" : "Add sounds";

    /// <summary>What went wrong, shown in a bar until you dismiss it. Null when all is well.</summary>
    [ObservableProperty]
    public partial string? Message { get; set; }

    /// <summary>Shown in place of the buttons when there are none.</summary>
    [ObservableProperty]
    public partial string? EmptyText { get; private set; }

    /// <summary>The connected outputs a sound can play on.</summary>
    public IReadOnlyList<DeviceOption> Devices { get; private set; } = [];

    /// <summary>True while the shortcut box waits for keys.</summary>
    public bool IsRecording { get => _hotkeys.IsPaused; set => _hotkeys.IsPaused = value; }

    /// <summary>Call when outputs come or go.</summary>
    public void SetDevices(IReadOnlyList<DeviceOption> devices)
    {
        if (devices.SequenceEqual(Devices))
            return;

        Devices = devices;
        foreach (var tile in ShownTiles)
            tile.RefreshDevices();
    }

    /// <summary>The device if it is connected. Looks at the ID first, then the name, because Windows can give a device a new ID.</summary>
    public DeviceOption? FindDevice(RuleDevice? device)
    {
        if (device is null)
            return null;
        if (Devices.FirstOrDefault(option => option.Id == device.Id) is { } same)
            return same;

        var sameName = Devices.Where(option => option.Name == device.Name).ToList();
        return sameName.Count == 1 ? sameName[0] : null;
    }

    /// <summary>Plays from the beginning. A repeating sound that already plays stops instead, so one key is enough for it.</summary>
    public void Play(Sound sound)
    {
        if (sound.IsLooping && _playing.Contains(sound.Id))
            _player.Stop(sound.Id);
        else
            _player.Play(sound.Id, _library.GetPath(sound.File), new PlayOptions(sound.Volume / 100f, FindDevice(sound.Device)?.Id, sound.IsLooping));
    }

    public void SetHotkey(SoundTileViewModel tile, Hotkey? hotkey)
    {
        if (hotkey is not null && hotkey != tile.Hotkey)
        {
            var used = _appliedHotkeys.FirstOrDefault(entry => entry.Hotkey == hotkey && entry.Sound != tile.Sound).Name
                ?? _hotkeys.FindUse(hotkey, this);
            tile.HotkeyProblem = hotkey.GetProblem(allowsSimple: true)
                ?? (used is null ? null : $"{hotkey} is already used for {used}.");
            if (tile.HotkeyProblem is not null)
                return;
        }

        tile.HotkeyProblem = null;
        _library.SetHotkey(tile.Sound, hotkey);
    }

    /// <summary>Call when profiles change. A profile you switch to shows the collection you used there.</summary>
    public void UpdateProfile()
    {
        if (_settings.Current.Active == _shownProfile)
            return;

        _shownProfile = _settings.Current.Active;
        var wanted = _shownProfile.SoundCollection;
        if (wanted == "")
            _library.Active = null;
        else if (_library.Collections.FirstOrDefault(collection => collection.Id == wanted) is { } collection)
            _library.Active = collection;
        RememberCollection();
    }

    private void RememberCollection()
    {
        var shown = _library.Active?.Id ?? "";
        if (_settings.Current.Active != _shownProfile || _shownProfile.SoundCollection == shown)
            return;

        _shownProfile.SoundCollection = shown;
        _settings.Save();
    }

    /// <summary>False without a virtual device. Nothing can reach voice chat then.</summary>
    public bool CanSend => _voiceChat.OutputId is not null;

    /// <summary>Friends in voice chat hear the sounds too.</summary>
    public bool IsSending
    {
        get => CanSend && _settings.Current.SendsSounds;
        set
        {
            _settings.Current.SendsSounds = value;
            _settings.Save();
            UpdateSending();
        }
    }

    /// <summary>How loud friends hear the sounds, 0 to 100.</summary>
    public double SentVolume
    {
        get => _settings.Current.SentSoundVolume;
        set
        {
            _settings.Current.SentSoundVolume = (int)Math.Round(value);
            _settings.Save();
            UpdateSending();
        }
    }

    public string SendingText =>
        !CanSend ? "This needs a virtual microphone. Open MicZone to see how to get one."
        : !IsSending ? "Only you hear the sounds."
        : !_voiceChat.IsVoiceSent ? "Friends hear your sounds, but not your voice. Turn on \"Send my voice to a virtual microphone\" in MicZone."
        : "Friends hear your voice and your sounds, also while you are muted in Zonix. Use headphones, or your microphone picks the sounds up again.";

    /// <summary>Shown when friends could hear themselves, otherwise null.</summary>
    public string? EchoWarning => IsSending && _voiceChat.HasEcho
        ? "Friends may hear themselves. Open MicZone to see how to fix it."
        : null;

    /// <summary>Call when the virtual microphone changes.</summary>
    public void SetVoiceChat(VoiceChat voiceChat)
    {
        _voiceChat = voiceChat;
        UpdateSending();
    }

    private void UpdateSending()
    {
        _player.SetVoiceChat(IsSending ? _voiceChat.OutputId : null, (float)(SentVolume / 100));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(IsSending));
        OnPropertyChanged(nameof(SentVolume));
        OnPropertyChanged(nameof(SendingText));
        OnPropertyChanged(nameof(EchoWarning));
    }

    /// <summary>Call when the page appears. A file may have gone missing since the last time.</summary>
    public void SetVisible(bool isVisible)
    {
        if (isVisible)
            Refresh();
    }

    public void Edit(SoundTileViewModel tile)
    {
        IsEditingCollection = false;
        Edited = tile;
    }

    public void MoveBy(SoundTileViewModel tile, int steps)
    {
        var target = Tiles.IndexOf(tile) + steps;
        if (target >= 0 && target < Tiles.Count && Tiles.Contains(tile))
            Move(tile, Tiles[target]);
    }

    /// <summary>Puts a button in the place of another.</summary>
    public void Move(SoundTileViewModel tile, SoundTileViewModel target)
    {
        if (tile != target)
            _library.Move(tile.Sound, target.Sound, _library.Active);
    }

    /// <summary>Adds files to the library, and to the collection you see.</summary>
    public async Task ImportAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || IsImporting)
            return;

        IsImporting = true;
        try
        {
            var problems = await _library.ImportAsync(paths, _library.Active);
            Message = problems.Count switch
            {
                0 => null,
                <= 3 => string.Join("\n", problems),
                _ => string.Join("\n", [.. problems.Take(3), $"{problems.Count - 3} more files could not be added."]),
            };
        }
        finally
        {
            IsImporting = false;
        }

        Category = AnyCategory; // New sounds start as Custom. A filter could hide them.
    }

    [RelayCommand]
    private Task AddSoundsAsync() => ImportAsync(_picker.PickSounds(allowSeveral: true));

    [RelayCommand(CanExecute = nameof(IsAnythingPlaying))]
    private void StopAll() => _player.StopAll();

    [RelayCommand]
    private void DismissMessage() => Message = null;

    [RelayCommand]
    private void CloseEditor()
    {
        IsRecording = false;
        Edited = null;
        IsEditingCollection = false;
    }

    [RelayCommand]
    private void NewCollection()
    {
        _library.AddCollection();
        EditCollection();
    }

    [RelayCommand]
    private void EditCollection()
    {
        Edited = null;
        IsConfirmingDelete = false;
        IsEditingCollection = CanEditCollection;
    }

    [RelayCommand]
    private void AskDeleteCollection() => IsConfirmingDelete = true;

    [RelayCommand]
    private void KeepCollection() => IsConfirmingDelete = false;

    [RelayCommand]
    private void DeleteCollection()
    {
        if (_library.Active is { } active)
            _library.Delete(active);
        CloseEditor();
    }

    partial void OnCategoryChanged(string value) => Refresh();

    /// <summary>The tiles on the board, and the one in the editor when a filter hides it.</summary>
    private IEnumerable<SoundTileViewModel> ShownTiles =>
        Edited is { } edited && !Tiles.Contains(edited) ? Tiles.Append(edited) : Tiles;

    /// <summary>Shortcuts work for all sounds, also for those in a collection you don't see.</summary>
    private void ApplyHotkeys()
    {
        var wanted = _library.Sounds
            .Select(sound => (Sound: sound, sound.Name, Hotkey: Hotkey.Parse(sound.Hotkey, allowsSimple: true)!))
            .Where(entry => entry.Hotkey is not null)
            .ToList();
        if (wanted.SequenceEqual(_appliedHotkeys))
            return;

        _appliedHotkeys = wanted;
        _hotkeys.Set(this, wanted.Select(entry => new HotkeyAction(entry.Hotkey, entry.Name, () => Play(entry.Sound))).ToList());
    }

    private void ShowTaken()
    {
        foreach (var tile in ShownTiles)
        {
            tile.HotkeyProblem = tile.Hotkey is { } hotkey && _hotkeys.Taken.Contains(hotkey)
                ? "Another program uses this now, so it doesn't work here."
                : null;
        }
    }

    private void Refresh()
    {
        ApplyHotkeys();
        RememberCollection();
        SoundCollection?[] wanted = [null, .. _library.Collections];
        if (!Collections.Select(button => button.Collection).SequenceEqual(wanted))
        {
            Collections.Clear();
            foreach (var collection in wanted)
                Collections.Add(new CollectionButton(_library, collection));
        }

        foreach (var button in Collections)
            button.Refresh();

        var all = _library.GetSounds(_library.Active);
        var shown = all.Where(sound => Category == AnyCategory || sound.Category == Category).ToList();

        // The sound in the editor stays when you give it another category, so you can go on editing.
        Tiles.SyncWith(
            shown,
            tile => tile.Sound.Id,
            sound => sound.Id,
            sound => Edited?.Sound == sound ? Edited : new SoundTileViewModel(this, _library, _player, _picker, sound),
            (tile, _) => tile.Refresh());
        if (Edited is { } edited)
        {
            if (!_library.Sounds.Contains(edited.Sound))
                Edited = null;
            else if (!Tiles.Contains(edited))
                edited.Refresh();
        }

        if (!CanEditCollection)
            IsEditingCollection = false;
        OnPropertyChanged(nameof(CanEditCollection));
        OnPropertyChanged(nameof(CollectionName));
        ShowPlaying(_playing);
        EmptyText = shown.Count > 0 ? null
            : all.Count > 0 ? $"No sounds in {Category} here."
            : _library.Sounds.Count > 0
                ? "This collection is empty. Add sounds here, or open a sound in All sounds and tick this collection."
                : "No sounds yet. Choose Add sounds, or drop MP3, WAV, FLAC or OGG files here.";
    }

    internal void ShowPlaying(IReadOnlySet<string> playing)
    {
        _playing = playing;
        IsAnythingPlaying = playing.Count > 0;
        foreach (var tile in ShownTiles)
            tile.IsPlaying = playing.Contains(tile.Sound.Id);
    }

    private void ShowFailure(SoundFailure failure)
    {
        var sound = _library.Sounds.FirstOrDefault(sound => sound.Id == failure.SoundId);
        Message = sound is null ? failure.Message : $"{sound.Name} {failure.Message}";
        Refresh();
    }
}
