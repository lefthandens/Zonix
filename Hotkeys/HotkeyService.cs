using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace Zonix.Hotkeys;

/// <summary>
/// Global shortcuts, using the normal Windows function for them. Zonix never watches your typing:
/// Windows only tells it when one of these exact combinations is pressed.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private const int FirstId = 100;

    private readonly HwndSource _window;
    private readonly List<Action> _actions = [];
    private IReadOnlyList<(Hotkey Hotkey, Action Action)> _wanted = [];
    private bool _isPaused;

    public HotkeyService()
    {
        // An invisible window that only receives messages.
        _window = new HwndSource(new HwndSourceParameters("Zonix hotkeys") { ParentWindow = -3, WindowStyle = 0 });
        _window.AddHook(OnMessage);
    }

    /// <summary>Combinations that another program already has.</summary>
    public IReadOnlySet<Hotkey> Taken { get; private set; } = new HashSet<Hotkey>();

    /// <summary>Turned on while you press a new combination, so the old ones don't react.</summary>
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

    /// <summary>Replaces all shortcuts.</summary>
    public void Set(IReadOnlyList<(Hotkey Hotkey, Action Action)> hotkeys)
    {
        _wanted = hotkeys;
        Register();
    }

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
        foreach (var (hotkey, action) in _wanted)
        {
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
