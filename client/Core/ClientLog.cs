using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DeadlyTrickTranslator.Core;

internal static class ClientLog
{
    private static bool _consoleEnabled;

    public static void EnableConsole()
    {
        const uint attachParentProcess = uint.MaxValue;
        if (GetConsoleWindow() == 0 && !AttachConsole(attachParentProcess) && !AllocConsole())
            return;

        Console.OutputEncoding = Encoding.UTF8;
        _consoleEnabled = true;
    }

    public static void Write(string message)
    {
        var line = $"[{DateTimeOffset.Now:HH:mm:ss.fff}] {message}";
        Debug.WriteLine(line);
        if (_consoleEnabled)
            Console.WriteLine(line);
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetConsoleWindow();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllocConsole();
}
