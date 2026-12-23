using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DeadlyTrickTranslator.UI;

internal sealed class GameHotKey : IDisposable
{
    public const string DisplayName = "Insert, Home, or Page Up";
    private const int WmHotKey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private static readonly (int Id, uint Key, string Name)[] Bindings =
        [(1, 0x2D, "Insert"), (2, 0x24, "Home"), (3, 0x21, "Page Up")];
    private readonly HwndSource _source;
    private readonly Action _pressed;
    private readonly Action<string, int> _onConflict;
    private readonly HashSet<int> _registered = [];
    private bool _enabled;

    public GameHotKey(Action pressed, Action<string, int> onConflict)
    {
        _pressed = pressed;
        _onConflict = onConflict;
        _source = new HwndSource(new HwndSourceParameters("DeadlyTrickTranslator.HotKey") { ParentWindow = new nint(-3) });
        _source.AddHook(HandleMessage);
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled == _enabled)
            return;
        _enabled = enabled;
        if (enabled)
        {
            foreach (var (id, key, name) in Bindings)
            {
                if (RegisterHotKey(_source.Handle, id, ModNoRepeat, key))
                    _registered.Add(id);
                else
                    _onConflict(name, Marshal.GetLastPInvokeError());
            }
        }
        else
        {
            foreach (var id in _registered)
                UnregisterHotKey(_source.Handle, id);
            _registered.Clear();
        }
    }

    private nint HandleMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmHotKey && _registered.Contains((int)wParam))
        {
            handled = true;
            _pressed();
        }
        return 0;
    }

    public void Dispose()
    {
        SetEnabled(false);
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
