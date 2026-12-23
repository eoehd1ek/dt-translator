using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DeadlyTrickTranslator.UI;

internal sealed class GameHotKey : IDisposable
{
    public const string InputDisplayName = "Insert, Home, or Page Up";
    public const string TogglePauseDisplayName = "F2";
    private const int WmHotKey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private static readonly (int Id, uint Key, string Name)[] InputBindings =
        [(1, 0x2D, "Insert"), (2, 0x24, "Home"), (3, 0x21, "Page Up")];
    private static readonly (int Id, uint Key, string Name)[] TogglePauseBindings =
        [(4, 0x71, "F2")];
    private readonly HwndSource _source;
    private readonly Action _openInput;
    private readonly Action _togglePause;
    private readonly Action<string, int> _onConflict;
    private readonly HashSet<int> _registeredInput = [];
    private readonly HashSet<int> _registeredTogglePause = [];
    private bool _inputEnabled;
    private bool _togglePauseEnabled;

    public GameHotKey(Action openInput, Action togglePause, Action<string, int> onConflict)
    {
        _openInput = openInput;
        _togglePause = togglePause;
        _onConflict = onConflict;
        _source = new HwndSource(new HwndSourceParameters("DeadlyTrickTranslator.HotKey") { ParentWindow = new nint(-3) });
        _source.AddHook(HandleMessage);
    }

    public void SetEnabled(bool inputEnabled, bool togglePauseEnabled)
    {
        UpdateGroup(ref _inputEnabled, inputEnabled, InputBindings, _registeredInput);
        UpdateGroup(ref _togglePauseEnabled, togglePauseEnabled, TogglePauseBindings, _registeredTogglePause);
    }

    private void UpdateGroup(ref bool current, bool enabled,
        (int Id, uint Key, string Name)[] bindings, HashSet<int> registered)
    {
        if (enabled == current)
            return;
        current = enabled;
        if (enabled)
        {
            foreach (var (id, key, name) in bindings)
            {
                if (RegisterHotKey(_source.Handle, id, ModNoRepeat, key))
                    registered.Add(id);
                else
                    _onConflict(name, Marshal.GetLastPInvokeError());
            }
        }
        else
        {
            foreach (var id in registered)
                UnregisterHotKey(_source.Handle, id);
            registered.Clear();
        }
    }

    private nint HandleMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != WmHotKey)
            return 0;

        int id = (int)wParam;
        if (_registeredInput.Contains(id))
        {
            handled = true;
            _openInput();
        }
        else if (_registeredTogglePause.Contains(id))
        {
            handled = true;
            _togglePause();
        }
        return 0;
    }

    public void Dispose()
    {
        SetEnabled(inputEnabled: false, togglePauseEnabled: false);
        _source.RemoveHook(HandleMessage);
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}
