using System.Diagnostics;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zonix.Audio;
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

    public string Length
    {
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
        if (Sound.Picture != _shownPicture)
            ShowPicture();
    }

    [RelayCommand]
    private void Play()
    {
        IsMissing = _library.IsMissing(Sound);
        if (IsMissing)
            _deck.Edit(this); // That is where you can choose the file again.
        else
            _player.Play(Sound.Id, _library.GetPath(Sound.File), Sound.Volume / 100f);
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
