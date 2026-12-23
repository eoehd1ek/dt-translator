using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;

namespace DeadlyTrickTranslator.UI;

internal static class WindowInterop
{
    private const int ExStyle = -20;
    private const int WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const uint DwmwcpDoNotRound = 1;
    private const uint DwmwaColorNone = 0xFFFFFFFE;

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    public static void ConfigureTransparentOverlay(nint hwnd, Action<string>? log = null)
    {
        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            target.BackgroundColor = Colors.Transparent;

        // Window styles are 32-bit values on both x86 and x64.
        int current = GetWindowLong(hwnd, ExStyle);
        if (SetWindowLong(hwnd, ExStyle, current | WsExTransparent | WsExToolWindow | WsExNoActivate) == 0
            && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        int hr = DwmExtendFrameIntoClientArea(hwnd, ref margins);
        if (hr != 0)
            log?.Invoke($"DwmExtendFrameIntoClientArea returned 0x{hr:X8}.");

        // Best-effort Windows 11 border/corner cleanup; safely ignored on older Windows 10 builds.
        uint corner = DwmwcpDoNotRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(uint));
        uint borderColor = DwmwaColorNone;
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(uint));

        if (!SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture))
            log?.Invoke($"SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE) failed with Win32 error {Marshal.GetLastPInvokeError()}.");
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

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins margins);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref uint value, int size);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint hwnd);
}
