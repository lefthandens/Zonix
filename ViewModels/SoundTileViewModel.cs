using System.Diagnostics;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zonix.Audio;
using Zonix.Hotkeys;
using Zonix.Profiles;
using Zonix.Services;
using Zonix.Soundboard;

namespace Zonix.ViewModels;

/// <summary>Whether a sound is in one collection. Shown as a checkbox.</summary>
public sealed class CollectionChoice(SoundLibrary library, Sound sound, SoundCollection collection)
{
    public string Name => collection.Name;

    public bool IsIn
    {
        get => collection.SoundIds.Contains(sound.Id);
        set => library.SetInCollection(sound, collection, value);
    }
}

/// <summary>One button of the soundboard, and its editor.</summary>
public sealed partial class SoundTileViewModel : ObservableObject
{
    private readonly SoundDeckViewModel _deck;
    private readonly SoundLibrary _library;
    private readonly ISoundPlayer _player;
    private readonly IFilePicker _picker;
    private string? _shownPicture;
    private bool _isApplyingState;

    public SoundTileViewModel(SoundDeckViewModel deck, SoundLibrary library, ISoundPlayer player, IFilePicker picker, Sound sound)
    {
        _deck = deck;
        _library = library;
        _player = player;
        _picker = picker;
        Sound = sound;
    }

    public Sound Sound { get; }

    public string Name
    {
        get => Sound.Name;
        set
        {
            _library.Rename(Sound, value);
            OnPropertyChanged(); // An empty name is not used, so show the old one again.
        }
    }

    public IReadOnlyList<string> Categories => SoundCategories.All;

    public string Category
    {
        get => Sound.Category;
        set
        {
            if (value is not null && value != Sound.Category)
                _library.SetCategory(Sound, value);
        }
    }

    /// <summary>0 to 100.</summary>
    public double Volume
    {
        get => Sound.Volume;
        set
        {
            _library.SetVolume(Sound, (int)Math.Round(value));
            _player.SetVolume(Sound.Id, Sound.Volume / 100f);
            OnPropertyChanged();
        }
    }

    /// <summary>Repeat until you stop it.</summary>
    public bool IsLooping
    {
        get => Sound.IsLooping;
        set
        {
            _library.SetLooping(Sound, value);
            _player.SetLooping(Sound.Id, value);
        }
    }

    [ObservableProperty]
    public partial IReadOnlyList<DeviceOption> DeviceOptions { get; private set; } = [DeviceOption.WindowsDefault];

    [ObservableProperty]
    public partial DeviceOption? SelectedDevice { get; set; } = DeviceOption.WindowsDefault;

    /// <summary>Shown while the chosen device is disconnected, otherwise null.</summary>
    [ObservableProperty]
    public partial string? WaitingText { get; private set; }

    public Hotkey? Hotkey => Hotkey.Parse(Sound.Hotkey, allowsSimple: true);

    public string? HotkeyText => Hotkey?.ToString();

    public string? HotkeyWarning => Hotkey?.Warning;

    [ObservableProperty]
    public partial string? HotkeyProblem { get; set; }

    public string Length    {
        get
        {
            var time = TimeSpan.FromSeconds(Math.Max(1, Math.Round(Sound.Seconds)));
            return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
        }
    }

    /// <summary>The picture you chose, or null for the category's icon.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPicture))]
    public partial ImageSource? Picture { get; private set; }

    public bool HasPicture => Picture is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsPlaying { get; set; }

    /// <summary>True when Zonix's copy of the file is gone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsMissing { get; set; }

    [ObservableProperty]
    public partial bool IsConfirmingDelete { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<CollectionChoice> Choices { get; private set; } = [];

    public string StatusText => IsMissing ? "File missing" : IsPlaying ? "Playing" : Length;

    /// <summary>Puts another button in the place of this one.</summary>
    public void TakePlaceOf(SoundTileViewModel dragged) => _deck.Move(dragged, this);

    public void Refresh()
    {
        IsMissing = _library.IsMissing(Sound);
        Choices = _library.Collections.Select(collection => new CollectionChoice(_library, Sound, collection)).ToList();
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Category));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsLooping));
        OnPropertyChanged(nameof(Hotkey));
        OnPropertyChanged(nameof(HotkeyText));
        OnPropertyChanged(nameof(HotkeyWarning));
        RefreshDevices();
        if (Sound.Picture != _shownPicture)
            ShowPicture();
    }

    public void RefreshDevices()
    {
        var chosen = _deck.FindDevice(Sound.Device);
        List<DeviceOption> options = [DeviceOption.WindowsDefault, .. _deck.Devices];
        if (Sound.Device is { } away && chosen is null)
            options.Add(new DeviceOption(away.Id, away.Name));

        _isApplyingState = true;
        if (!options.SequenceEqual(DeviceOptions))
            DeviceOptions = options;
        SelectedDevice = options.Find(option => option.Id == (chosen?.Id ?? Sound.Device?.Id));
        _isApplyingState = false;

        WaitingText = Sound.Device is { } device && chosen is null
            ? $"{device.Name} isn't connected. Until it's back, this sound plays on the Windows default."
            : null;
    }

    partial void OnSelectedDeviceChanged(DeviceOption? value)
    {
        // The list briefly reports "nothing selected" while its choices are replaced. That is not a request.
        if (!_isApplyingState && value is not null)
            _library.SetDevice(Sound, value.Id is null ? null : new RuleDevice(value.Id, value.Name));
    }

    [RelayCommand]
    private void PressHotkey(Hotkey? hotkey) => _deck.SetHotkey(this, hotkey);

    [RelayCommand]
    private void Play()
    {
        IsMissing = _library.IsMissing(Sound);
        if (IsMissing)
            _deck.Edit(this); // That is where you can choose the file again.
        else
            _deck.Play(Sound);
    }

    [RelayCommand]
    private void Stop() => _player.Stop(Sound.Id);

    [RelayCommand]
    private void Edit()
    {
        IsConfirmingDelete = false;
        _deck.Edit(this);
    }

    [RelayCommand]
    private void MoveEarlier() => _deck.MoveBy(this, -1);

    [RelayCommand]
    private void MoveLater() => _deck.MoveBy(this, 1);

    [RelayCommand]
    private async Task ChoosePictureAsync()
    {
        if (_picker.PickPicture() is { } path && await _library.SetPictureAsync(Sound, path) is { } problem)
            _deck.Message = problem;
    }

    [RelayCommand]
    private void RemovePicture() => _library.RemovePicture(Sound);

    [RelayCommand]
    private async Task ReplaceFileAsync()
    {
        if (_picker.PickSounds(allowSeveral: false) is not [var path])
            return;

        _player.Stop(Sound.Id);
        if (await _library.ReplaceFileAsync(Sound, path) is { } problem)
            _deck.Message = problem;
    }

    [RelayCommand]
    private void AskDelete() => IsConfirmingDelete = true;

    [RelayCommand]
    private void Keep() => IsConfirmingDelete = false;

    [RelayCommand]
    private void Delete()
    {
        _player.Stop(Sound.Id);
        _library.Delete(Sound);
    }

    private void ShowPicture()
    {
        _shownPicture = Sound.Picture;
        try
        {
            Picture = Sound.Picture is { } name ? SoundLibrary.LoadPicture(_library.GetPath(name)) : null;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Could not show a picture: {ex.Message}");
            Picture = null; // The category's icon takes its place.
        }
    }
}
