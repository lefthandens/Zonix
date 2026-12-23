using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace Zonix.Hotkeys;

/// <summary>A shortcut and what it does.</summary>
/// <param name="Name">Shown when you try to use the same keys for something else.</param>
/// <param name="Action">Null only keeps the keys from being used twice. Other programs still get them.</param>
public sealed record HotkeyAction(Hotkey Hotkey, string Name, Action? Action);

/// <summary>Global shortcuts for all parts of Zonix.</summary>
public interface IHotkeyService
{
    /// <summary>Raised after the shortcuts were registered again, so <see cref="Taken"/> may be different.</summary>
    event Action? Registered;

    /// <summary>Combinations that Windows refused, because another program already has them.</summary>
    IReadOnlySet<Hotkey> Taken { get; }

    /// <summary>Turned on while you press a new combination, so the old ones don't react.</summary>
    bool IsPaused { get; set; }

    /// <summary>Replaces all shortcuts of one part of Zonix. The other parts keep theirs.</summary>
    void Set(object owner, IReadOnlyList<HotkeyAction> hotkeys);

    /// <summary>What another part of Zonix uses this combination for, or null.</summary>
    string? FindUse(Hotkey hotkey, object exceptOwner);
}

/// <summary>
/// Uses the normal Windows function for shortcuts. Zonix never watches your typing:
/// Windows only tells it when one of these exact combinations is pressed.
/// </summary>
public sealed class HotkeyService : IHotkeyService, IDisposable
{
    private const int HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private const int FirstId = 100;

    private readonly HwndSource _window;
    private readonly List<Action> _actions = [];
    private readonly List<(object Owner, IReadOnlyList<HotkeyAction> Hotkeys)> _wanted = [];
    private bool _isPaused;

    public HotkeyService()
    {
        // An invisible window that only receives messages.
        _window = new HwndSource(new HwndSourceParameters("Zonix hotkeys") { ParentWindow = -3, WindowStyle = 0 });
        _window.AddHook(OnMessage);
    }

    public event Action? Registered;

    public IReadOnlySet<Hotkey> Taken { get; private set; } = new HashSet<Hotkey>();

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (value == _isPaused)
                return;

            _isPaused = value;
            Register();
        }
    }

    public void Set(object owner, IReadOnlyList<HotkeyAction> hotkeys)
    {
        var index = _wanted.FindIndex(entry => entry.Owner == owner);
        if (index < 0)
            _wanted.Add((owner, hotkeys));
        else
            _wanted[index] = (owner, hotkeys);
        Register();
    }

    public string? FindUse(Hotkey hotkey, object exceptOwner) => _wanted
        .Where(entry => entry.Owner != exceptOwner)
        .SelectMany(entry => entry.Hotkeys)
        .FirstOrDefault(entry => entry.Hotkey == hotkey)?.Name;

    public void Dispose()
    {
        Unregister();
        _window.Dispose();
    }

    private void Register()
    {
        Unregister();
        if (_isPaused)
            return;

        var taken = new HashSet<Hotkey>();
        foreach (var (hotkey, _, action) in _wanted.SelectMany(entry => entry.Hotkeys))
        {
            if (action is null)
                continue;
            if (Register(FirstId + _actions.Count, hotkey))
            {
                _actions.Add(action);
            }
            else
            {
                Trace.TraceWarning($"The shortcut {hotkey} is used by another program.");
                taken.Add(hotkey);
            }
        }

        Taken = taken;
        Registered?.Invoke();
    }

    private void Unregister()
    {
        for (var i = 0; i < _actions.Count; i++)
            UnregisterHotKey(_window.Handle, FirstId + i);
        _actions.Clear();
    }

    private bool Register(int id, Hotkey hotkey) =>
        // ModifierKeys has the same numbers as Windows: Alt 1, Ctrl 2, Shift 4.
        RegisterHotKey(_window.Handle, id, (uint)hotkey.Modifiers | NoRepeat, (uint)KeyInterop.VirtualKeyFromKey(hotkey.Key));

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        var index = (int)wParam - FirstId;
        if (message == HotkeyMessage && index >= 0 && index < _actions.Count)
        {
            handled = true;
            _actions[index]();
        }

        return 0;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
