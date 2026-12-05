using System.Runtime.InteropServices;
using Avalonia;

namespace MusicBurner.App;

internal static class Program
{
    /// <summary>Command-line switch that runs the UI against the simulated drive stack (<c>Fakes/</c>).</summary>
    public const string DemoSwitch = "--demo";

    /// <summary>Command-line help (<c>--help</c>, <c>-h</c>, <c>/?</c>).</summary>
    public static readonly string HelpText =
        "Usage: MusicBurner [--demo] [--diag]\n" +
        "--demo   Runs with a simulated recorder (nothing is written to any disc).\n" +
        Services.DiagnosticLog.Help + "\n";

    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Any(a => a is "--help" or "-h" or "/?"))
        {
            // A WinExe has no console of its own: print into the terminal that started it, if any.
            if (OperatingSystem.IsWindows()) AttachConsole(AttachParentProcess);
            Console.Out.Write(HelpText.Replace("\n", Environment.NewLine, StringComparison.Ordinal));
            return;
        }

        var demo = args.Contains(DemoSwitch, StringComparer.OrdinalIgnoreCase);
        if (Services.DiagnosticLog.IsRequested(args)) Services.DiagnosticLog.Enable();
        BuildAvaloniaApp(demo).StartWithClassicDesktopLifetime(args);
    }

    // Parameterless overload is used by the Avalonia visual designer.
    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(demo: true);

    public static AppBuilder BuildAvaloniaApp(bool demo) =>
        AppBuilder.Configure(() => new App { DemoMode = demo })
            .UsePlatformDetect()
            .LogToTrace();

    private const int AttachParentProcess = -1;

    // Plain blittable signature (int result): no marshalling code, no unsafe blocks needed.
    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int AttachConsole(int processId);
}
