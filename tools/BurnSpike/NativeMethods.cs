using System.Runtime.InteropServices;

namespace BurnSpike;

/// <summary>Console QuickEdit and sleep prevention (kernel32).</summary>
internal static class NativeMethods
{
    private const int StdInputHandle = -10;
    private const uint EnableQuickEditMode = 0x0040;
    private const uint EnableExtendedFlags = 0x0080;

    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    /// <summary>
    /// Clears ENABLE_QUICK_EDIT_MODE (keeping ENABLE_EXTENDED_FLAGS set, which makes the change effective): a click in
    /// the window would otherwise start a selection that freezes console output, and with it any thread writing.
    /// Returns a description of the outcome.
    /// </summary>
    public static string DisableQuickEdit()
    {
        var h = GetStdHandle(StdInputHandle);
        if (h == IntPtr.Zero || h == new IntPtr(-1))
        {
            return "no console input handle";
        }

        if (!GetConsoleMode(h, out var mode))
        {
            return $"GetConsoleMode failed ({Marshal.GetLastPInvokeError()}); stdin is probably not a console";
        }

        var newMode = (mode & ~EnableQuickEditMode) | EnableExtendedFlags;
        return SetConsoleMode(h, newMode)
            ? $"QuickEdit disabled (mode 0x{mode:X} -> 0x{newMode:X})"
            : $"SetConsoleMode failed ({Marshal.GetLastPInvokeError()})";
    }

    /// <summary>Keeps the system awake (ES_CONTINUOUS | ES_SYSTEM_REQUIRED) until <see cref="AllowSleep"/>.</summary>
    public static bool KeepAwake() => SetThreadExecutionState(EsContinuous | EsSystemRequired) != 0;

    /// <summary>Clears the keep-awake request of this thread.</summary>
    public static void AllowSleep() => SetThreadExecutionState(EsContinuous);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
