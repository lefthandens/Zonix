using System.Windows.Input;

namespace Zonix.Hotkeys;

/// <summary>A key combination such as Ctrl+Alt+1.</summary>
public sealed record Hotkey(ModifierKeys Modifiers, Key Key)
{
    /// <summary>The keys that can be used, with the name shown for each.</summary>
    private static readonly Dictionary<Key, string> KeyNames = GetKeyNames();

    /// <summary>What is wrong with this combination, or null when it can be used.</summary>
    public string? Problem => GetProblem(allowsSimple: false);

    /// <summary>Shown next to a simple shortcut, because it takes the key away from every other program. Otherwise null.</summary>
    public string? Warning => IsSimple ? $"While Zonix runs, {this} only does this. It stops working in games and other apps." : null;

    /// <summary>True for combinations that games and other programs often use themselves, such as F6.</summary>
    private bool IsSimple =>
        new[] { ModifierKeys.Control, ModifierKeys.Alt, ModifierKeys.Shift }.Count(m => Modifiers.HasFlag(m)) < 2
        && Key is not (>= Key.F13 and <= Key.F24);

    /// <summary>What is wrong with this as a talk key, or null when it can be used.</summary>
    public string? SingleKeyProblem =>
        !KeyNames.ContainsKey(Key) ? "Use a letter, a number, an arrow or an F key."
        : Modifiers != ModifierKeys.None ? "Use one key, without Ctrl, Alt or Shift."
        : null;

    /// <param name="allowsSimple">True for sounds, which may use an F key without holding two other keys.</param>
    public string? GetProblem(bool allowsSimple)
    {
        if (!KeyNames.ContainsKey(Key))
            return "Use a letter, a number, an arrow or an F key.";
        if (Modifiers.HasFlag(ModifierKeys.Windows))
            return "Windows keeps shortcuts with the Windows key for itself.";
        if (!IsSimple)
            return null;

        // Shortcuts work in every program, so simple ones like Ctrl+C would break copying everywhere.
        if (!allowsSimple)
            return "Hold two of Ctrl, Alt and Shift, for example Ctrl+Alt+1.";
        if (Key is < Key.F1 or > Key.F24)
            return "Use an F key, or hold two of Ctrl, Alt and Shift, for example Ctrl+Alt+1.";
        return this switch
        {
            { Key: Key.F12, Modifiers: ModifierKeys.None } => "Windows keeps F12 for itself. Choose another F key.",
            { Key: Key.F4, Modifiers: ModifierKeys.Alt } => "Alt+F4 closes windows. Choose another shortcut.",
            _ => null,
        };
    }

    /// <summary>Reads text such as "Ctrl+Alt+1". Returns null when it is not a usable combination.</summary>
    public static Hotkey? Parse(string? text, bool allowsSimple = false) =>
        Read(text) is { } hotkey && hotkey.GetProblem(allowsSimple) is null ? hotkey : null;

    /// <summary>Reads a talk key, such as "V". Returns null when it can't be used.</summary>
    public static Hotkey? ParseSingleKey(string? text) =>
        Read(text) is { SingleKeyProblem: null } hotkey ? hotkey : null;

    private static Hotkey? Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        var modifiers = ModifierKeys.None;
        foreach (var part in parts[..^1])
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL": modifiers |= ModifierKeys.Control; break;
                case "ALT": modifiers |= ModifierKeys.Alt; break;
                case "SHIFT": modifiers |= ModifierKeys.Shift; break;
                default: return null;
            }
        }

        var key = KeyNames.FirstOrDefault(entry => entry.Value.Equals(parts[^1], StringComparison.OrdinalIgnoreCase)).Key;
        return new Hotkey(modifiers, key);
    }

    public override string ToString()
    {
        List<string> parts = [];
        if (Modifiers.HasFlag(ModifierKeys.Control))
            parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt))
            parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift))
            parts.Add("Shift");
        parts.Add(KeyNames.GetValueOrDefault(Key) ?? Key.ToString());
        return string.Join("+", parts);
    }

    private static Dictionary<Key, string> GetKeyNames()
    {
        var names = new Dictionary<Key, string>
        {
            [Key.Insert] = "Insert", [Key.Delete] = "Delete", [Key.Home] = "Home", [Key.End] = "End",
            [Key.PageUp] = "Page Up", [Key.PageDown] = "Page Down",
            [Key.Up] = "Up", [Key.Down] = "Down", [Key.Left] = "Left", [Key.Right] = "Right",
        };
        for (var i = 0; i < 26; i++)
            names[Key.A + i] = ((char)('A' + i)).ToString();
        for (var i = 0; i < 10; i++)
        {
            names[Key.D0 + i] = i.ToString();
            names[Key.NumPad0 + i] = $"Num {i}";
        }

        for (var i = 0; i < 24; i++)
            names[Key.F1 + i] = $"F{i + 1}";
        return names;
    }
}
