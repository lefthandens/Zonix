using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using Zonix.Audio;
using Zonix.Hotkeys;
using Zonix.Profiles;

namespace Zonix.Soundboard;

/// <summary>
/// The imported sounds and collections. Zonix keeps its own copy of every file, so your originals are never changed,
/// and moving them breaks nothing. Use it from one thread only; copying happens in the background.
/// </summary>
/// <param name="folder">Where the copies are.</param>
public sealed class SoundLibrary(SoundDeckStore store, string folder)
{
    public const int MaxNameLength = 40;

    /// <summary>Raised when sounds or collections are added, changed, moved or removed. Not for volume.</summary>
    public event Action? Changed;

    public IReadOnlyList<Sound> Sounds => store.Current.Sounds;

    public IReadOnlyList<SoundCollection> Collections => store.Current.Collections;

    /// <summary>The collection you see. Null means all sounds.</summary>
    public SoundCollection? Active
    {
        get => Collections.FirstOrDefault(collection => collection.Id == store.Current.ActiveCollection);
        set
        {
            store.Current.ActiveCollection = value?.Id;
            SaveAndNotify();
        }
    }

    /// <summary>The sounds of a collection in their order, or all sounds for null.</summary>
    public IReadOnlyList<Sound> GetSounds(SoundCollection? collection) => collection is null
        ? Sounds
        : collection.SoundIds.Select(id => Sounds.FirstOrDefault(sound => sound.Id == id)).OfType<Sound>().ToList();

    public string GetPath(string fileName) => Path.Combine(folder, fileName);

    public bool IsMissing(Sound sound) => !File.Exists(GetPath(sound.File));

    // ---- Sounds ----

    /// <summary>Copies files into the library. Returns a message for each file that could not be added.</summary>
    public async Task<IReadOnlyList<string>> ImportAsync(IReadOnlyList<string> paths, SoundCollection? collection)
    {
        List<string> problems = [];
        foreach (var path in paths)
        {
            var id = Guid.NewGuid().ToString("N");
            var (file, seconds, problem) = await Task.Run(() => CopySound(path, id));
            if (file is null)
            {
                problems.Add($"{Path.GetFileName(path)} {problem}");
                continue;
            }

            var name = Path.GetFileNameWithoutExtension(path).Trim();
            store.Current.Sounds.Add(new Sound
            {
                Id = id,
                Name = name.Length == 0 ? "Sound" : Shorten(name),
                File = file,
                Seconds = seconds,
            });
            if (collection is not null && Collections.Contains(collection))
                collection.SoundIds.Add(id);
            SaveAndNotify();
        }

        return problems;
    }

    /// <summary>Gives a sound another file, for example because its own went missing. Returns what went wrong, or null.</summary>
    public async Task<string?> ReplaceFileAsync(Sound sound, string path)
    {
        var (file, seconds, problem) = await Task.Run(() => CopySound(path, Guid.NewGuid().ToString("N")));
        if (file is null)
            return $"{Path.GetFileName(path)} {problem}";

        DeleteLater(sound.File);
        sound.File = file;
        sound.Seconds = seconds;
        SaveAndNotify();
        return null;
    }

    /// <summary>Returns what went wrong, or null.</summary>
    public async Task<string?> SetPictureAsync(Sound sound, string path)
    {
        var name = $"{Guid.NewGuid():N}{Path.GetExtension(path).ToLowerInvariant()}";
        try
        {
            await Task.Run(() =>
            {
                LoadPicture(path); // Throws when it isn't a picture.
                CopyIn(path, name);
            });
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Could not use a picture: {ex}");
            return $"{Path.GetFileName(path)} can't be used as a picture.";
        }

        RemovePicture(sound);
        sound.Picture = name;
        SaveAndNotify();
        return null;
    }

    public void RemovePicture(Sound sound)
    {
        if (sound.Picture is not { } old)
            return;

        sound.Picture = null;
        DeleteLater(old);
        SaveAndNotify();
    }

    public static BitmapSource LoadPicture(string path)
    {
        using var file = File.OpenRead(path);
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.DecodePixelWidth = 128;
        picture.StreamSource = file;
        picture.EndInit();
        picture.Freeze();
        return picture;
    }

    public void Rename(Sound sound, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == sound.Name)
            return;

        sound.Name = Shorten(name);
        SaveAndNotify();
    }

    public void SetCategory(Sound sound, string category)
    {
        sound.Category = category;
        SaveAndNotify();
    }

    public void SetVolume(Sound sound, int volume)
    {
        sound.Volume = Math.Clamp(volume, 0, 100);
        store.Save();
    }

    /// <param name="device">Null means the Windows default.</param>
    public void SetDevice(Sound sound, RuleDevice? device)
    {
        sound.Device = device;
        SaveAndNotify();
    }

    public void SetLooping(Sound sound, bool isLooping)
    {
        sound.IsLooping = isLooping;
        SaveAndNotify();
    }

    public void SetHotkey(Sound sound, Hotkey? hotkey)
    {
        sound.Hotkey = hotkey?.ToString();
        SaveAndNotify();
    }

    /// <summary>Removes a sound everywhere, with Zonix's copy of the file. The original stays.</summary>
    public void Delete(Sound sound)
    {
        store.Current.Sounds.Remove(sound);
        foreach (var collection in Collections)
            collection.SoundIds.Remove(sound.Id);
        DeleteLater(sound.File);
        if (sound.Picture is { } picture)
            DeleteLater(picture);
        SaveAndNotify();
    }

    /// <summary>Puts a sound in the place of another. The others move up.</summary>
    public void Move(Sound sound, Sound target, SoundCollection? collection)
    {
        if (collection is null)
            Move(store.Current.Sounds, sound, target);
        else
            Move(collection.SoundIds, sound.Id, target.Id);
        SaveAndNotify();
    }

    private static void Move<T>(List<T> list, T item, T target)
    {
        var to = list.IndexOf(target);
        if (to >= 0 && list.Remove(item))
            list.Insert(to, item);
    }

    // ---- Collections ----

    public SoundCollection AddCollection()
    {
        var name = "New deck";
        for (var number = 2; Collections.Any(c => c.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)); number++)
            name = $"New deck {number}";

        var collection = new SoundCollection { Id = Guid.NewGuid().ToString("N"), Name = name };
        store.Current.Collections.Add(collection);
        Active = collection;
        return collection;
    }

    public void Rename(SoundCollection collection, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == collection.Name)
            return;

        collection.Name = Shorten(name);
        SaveAndNotify();
    }

    /// <summary>The sounds stay in the library.</summary>
    public void Delete(SoundCollection collection)
    {
        store.Current.Collections.Remove(collection);
        if (store.Current.ActiveCollection == collection.Id)
            store.Current.ActiveCollection = null;
        SaveAndNotify();
    }

    public void SetInCollection(Sound sound, SoundCollection collection, bool isIn)
    {
        if (isIn == collection.SoundIds.Contains(sound.Id))
            return;

        if (isIn)
            collection.SoundIds.Add(sound.Id);
        else
            collection.SoundIds.Remove(sound.Id);
        SaveAndNotify();
    }

    private void SaveAndNotify()
    {
        store.Save();
        Changed?.Invoke();
    }

    private static string Shorten(string name) => name.Length <= MaxNameLength ? name : name[..MaxNameLength].TrimEnd();

    // ---- Files, in the background ----

    private (string? File, double Seconds, string? Problem) CopySound(string path, string id)
    {
        if (!SoundFile.IsSupported(path))
            return (null, 0, "isn't an MP3, WAV, FLAC or OGG file.");

        double seconds;
        try
        {
            // Play a little of it in silence, so a file that can't be played is never added.
            using var sound = SoundFile.Open(path);
            if (sound.Read(new float[4800], 0, 4800) == 0)
                return (null, 0, "has no sound in it.");
            seconds = sound.Duration.TotalSeconds;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Could not read a sound: {ex}");
            return (null, 0, File.Exists(path) ? "can't be read. It may be damaged, or in use by another app." : "is not there any more.");
        }

        try
        {
            var name = id + Path.GetExtension(path).ToLowerInvariant();
            CopyIn(path, name);
            return (name, seconds, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not copy a sound: {ex}");
            return (null, 0, "couldn't be copied. Your disk may be full.");
        }
    }

    private void CopyIn(string path, string name)
    {
        Directory.CreateDirectory(folder);
        var target = GetPath(name);
        try
        {
            File.Copy(path, target);
            File.SetAttributes(target, FileAttributes.Normal); // A read-only copy could never be deleted.
        }
        catch
        {
            TryDelete(target); // Half a file is no use.
            throw;
        }
    }

    /// <summary>A sound that just stopped keeps its file open for a moment, so try a few times.</summary>
    private void DeleteLater(string name) => Task.Run(async () =>
    {
        for (var attempt = 0; attempt < 10 && !TryDelete(GetPath(name)); attempt++)
            await Task.Delay(300);
    });

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not delete {Path.GetFileName(path)}: {ex.Message}");
            return false;
        }
    }
}
