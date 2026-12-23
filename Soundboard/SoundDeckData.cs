using System.IO;
using Zonix.Hotkeys;
using Zonix.Profiles;
using Zonix.Services;

namespace Zonix.Soundboard;

/// <summary>One imported sound and its button.</summary>
public sealed class Sound
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>The name of Zonix's own copy, in the Sounds folder.</summary>
    public string File { get; set; } = "";

    public string Category { get; set; } = SoundCategories.Custom;

    /// <summary>0 to 100.</summary>
    public int Volume { get; set; } = 100;

    /// <summary>The name of the button's picture in the Sounds folder, or null for the category's icon.</summary>
    public string? Picture { get; set; }

    public double Seconds { get; set; }

    /// <summary>Where it plays. Null means the Windows default.</summary>
    public RuleDevice? Device { get; set; }

    public bool IsLooping { get; set; }

    /// <summary>For example "F6" or "Ctrl+Alt+1". Works in every program.</summary>
    public string? Hotkey { get; set; }
}

/// <summary>A named set of buttons in the order you gave them. One sound can be in several.</summary>
public sealed class SoundCollection
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public List<string> SoundIds { get; set; } = [];
}

public static class SoundCategories
{
    public const string Custom = "Custom";

    public static IReadOnlyList<string> All { get; } = ["Gaming", "Memes", "Reactions", "Alerts", "Voice Clips", Custom];
}

/// <summary>Everything SoundDeck remembers between runs.</summary>
public sealed class SoundDeckData
{
    public List<Sound> Sounds { get; set; } = [];

    public List<SoundCollection> Collections { get; set; } = [new() { Id = "first", Name = "My deck" }];

    /// <summary>The collection you see. Null means all sounds.</summary>
    public string? ActiveCollection { get; set; } = "first";

    /// <summary>Repairs anything missing or impossible, for example after someone edited the file by hand.</summary>
    public SoundDeckData Repair()
    {
        Sounds = (Sounds ?? [])
            .Where(sound => !string.IsNullOrWhiteSpace(sound?.Id) && IsPlainFileName(sound.File))
            .DistinctBy(sound => sound.Id)
            .ToList();
        var used = new HashSet<Hotkey>();
        foreach (var sound in Sounds)
        {
            sound.Name = string.IsNullOrWhiteSpace(sound.Name) ? "Sound" : sound.Name;
            sound.Category = SoundCategories.All.Contains(sound.Category) ? sound.Category : SoundCategories.Custom;
            sound.Volume = Math.Clamp(sound.Volume, 0, 100);
            sound.Picture = IsPlainFileName(sound.Picture) ? sound.Picture : null;
            if (string.IsNullOrWhiteSpace(sound.Device?.Id) || string.IsNullOrWhiteSpace(sound.Device.Name))
                sound.Device = null;
            sound.Hotkey = Hotkey.Parse(sound.Hotkey, allowsSimple: true) is { } hotkey && used.Add(hotkey) ? hotkey.ToString() : null;
        }

        var known = Sounds.Select(sound => sound.Id).ToHashSet();
        Collections = (Collections ?? [])
            .Where(collection => !string.IsNullOrWhiteSpace(collection?.Id))
            .DistinctBy(collection => collection.Id)
            .ToList();
        foreach (var collection in Collections)
        {
            collection.Name = string.IsNullOrWhiteSpace(collection.Name) ? "Collection" : collection.Name;
            collection.SoundIds = (collection.SoundIds ?? []).Where(id => id is not null && known.Contains(id)).Distinct().ToList();
        }

        if (Collections.All(collection => collection.Id != ActiveCollection))
            ActiveCollection = null;
        return this;
    }

    /// <summary>A name with a path in it could point at files that are not Zonix's own, and those must never be deleted.</summary>
    private static bool IsPlainFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.Trim('.', ' ').Length > 0;
}

/// <summary>The SoundDeck file, sounddeck.json.</summary>
public sealed class SoundDeckStore(string? folder = null)
    : JsonStore<SoundDeckData>(folder, "sounddeck.json", data => data.Repair());
