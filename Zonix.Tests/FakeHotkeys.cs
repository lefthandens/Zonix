using Zonix.Hotkeys;

namespace Zonix.Tests;

internal sealed class FakeHotkeys : IHotkeyService
{
    private readonly Dictionary<object, IReadOnlyList<HotkeyAction>> _wanted = [];

    public event Action? Registered;

    public HashSet<Hotkey> Refused { get; } = [];
    public IReadOnlySet<Hotkey> Taken => Refused;
    public bool IsPaused { get; set; }

    public void Set(object owner, IReadOnlyList<HotkeyAction> hotkeys)
    {
        _wanted[owner] = hotkeys;
        Registered?.Invoke();
    }

    public string? FindUse(Hotkey hotkey, object exceptOwner) => _wanted
        .Where(entry => entry.Key != exceptOwner)
        .SelectMany(entry => entry.Value)
        .FirstOrDefault(entry => entry.Hotkey == hotkey)?.Name;

    public void Press(Hotkey hotkey) => _wanted.Values.SelectMany(list => list).Single(entry => entry.Hotkey == hotkey).Action!();
}
