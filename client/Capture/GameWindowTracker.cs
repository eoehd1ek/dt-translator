using System.Diagnostics;
using System.Drawing;

namespace DeadlyTrickTranslator.Capture;

internal sealed record GameWindow(nint Handle, uint ProcessId);

internal sealed class GameWindowTracker
{
    public GameWindow? Find()
    {
        var processes = Process.GetProcessesByName("DeadlyTrick");
        try
        {
            var foreground = NativeWindow.GetForegroundWindow();
            GameWindow? found = null;
            foreach (var process in processes)
            {
                GameWindow candidate;
                try
                {
                    candidate = new GameWindow(process.MainWindowHandle, (uint)process.Id);
                }
                catch (InvalidOperationException)
                {
                    continue; // Process exited after enumeration.
                }
                if (!Exists(candidate))
                    continue;
                if (candidate.Handle == foreground)
                    return candidate;
                found ??= candidate;
            }
            return found;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    public bool Exists(GameWindow window) => window.Handle != 0
        && NativeWindow.GetWindowThreadProcessId(window.Handle, out var pid) != 0 && pid == window.ProcessId;

    public Rectangle? GetVisibleClientBounds(GameWindow window)
    {
        if (!Exists(window) || window.Handle != NativeWindow.GetForegroundWindow()
            || NativeWindow.IsIconic(window.Handle) || !NativeWindow.IsWindowVisible(window.Handle)
            || !NativeWindow.GetClientRect(window.Handle, out var rect))
            return null;

        var origin = new NativeWindow.Point { X = rect.Left, Y = rect.Top };
        if (!NativeWindow.ClientToScreen(window.Handle, ref origin))
            return null;

        return new Rectangle(origin.X, origin.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }
}
