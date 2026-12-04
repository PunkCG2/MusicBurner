using Avalonia;

namespace MusicBurner.App;

internal static class Program
{
    /// <summary>Command-line switch that runs the UI against the simulated drive stack (<c>Fakes/</c>).</summary>
    public const string DemoSwitch = "--demo";

    [STAThread]
    public static void Main(string[] args)
    {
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
}
