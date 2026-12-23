using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

namespace DeadlyTrickTranslator.UI;

internal static class WindowInterop
{
    private const int ExStyle = -20;
    private const int WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;

    public static void MakeClickThrough(nint hwnd)
    {
        // Window styles are 32-bit values on both x86 and x64.
        int current = GetWindowLong(hwnd, ExStyle);
        if (SetWindowLong(hwnd, ExStyle, current | WsExTransparent | WsExToolWindow | WsExNoActivate) == 0
            && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    public static bool Position(nint hwnd, Rectangle pixels) =>
        SetWindowPos(hwnd, 0, pixels.X, pixels.Y, pixels.Width, pixels.Height, 0x0010 | 0x0004 | 0x0200);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint hwnd, int index, int value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint hwnd);
}
