using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

namespace DeadlyTrickTranslator.UI;

internal static class WindowInterop
{
    private const int ExStyle = -20;
    private const int WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExLayered = 0x00080000, WsExNoActivate = 0x08000000;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private static readonly nint HwndTopMost = -1;

    public static void ConfigureTransparentOverlay(nint hwnd, Action<string>? log = null)
    {
        // Window styles are 32-bit values on both x86 and x64.
        // WS_EX_TRANSPARENT requires WS_EX_LAYERED to pass mouse input through across processes.
        int current = GetWindowLong(hwnd, ExStyle);
        if (SetWindowLong(hwnd, ExStyle, current | WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate) == 0
            && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        ExcludeFromCapture(hwnd, log);
    }

    public static void ExcludeFromCapture(nint hwnd, Action<string>? log = null)
    {
        if (!SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture))
            log?.Invoke($"SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE) failed with Win32 error {Marshal.GetLastPInvokeError()}.");
    }

    public static bool Position(nint hwnd, Rectangle pixels, bool topmost = false) =>
        SetWindowPos(hwnd, topmost ? HwndTopMost : 0, pixels.X, pixels.Y, pixels.Width, pixels.Height,
            topmost ? (0x0010u | 0x0200u) : (0x0010u | 0x0004u | 0x0200u));

    public static bool BringToForeground(nint hwnd) => SetForegroundWindow(hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint hwnd, int index, int value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint hwnd);
}
