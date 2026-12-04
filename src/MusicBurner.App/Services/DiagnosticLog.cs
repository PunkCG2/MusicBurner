using System.Diagnostics;

namespace MusicBurner.App.Services;

/// <summary>
/// Opt-in diagnostic log: with <c>--diag</c> on the command line or <c>MUSICBURNER_DIAG=1</c> in the environment,
/// every <see cref="Trace"/> message is appended to <c>%LOCALAPPDATA%\MusicBurner\logs\diag-yyyyMMdd.log</c>.
/// Off by default; nothing is written otherwise.
/// </summary>
public static class DiagnosticLog
{
    /// <summary>Command-line switch that enables the log.</summary>
    public const string Switch = "--diag";

    /// <summary>Environment variable that enables the log when set to <c>1</c>.</summary>
    public const string EnvironmentVariable = "MUSICBURNER_DIAG";

    /// <summary>Path of the log file, or null while disabled.</summary>
    public static string? Path { get; private set; }

    /// <summary>True when <paramref name="args"/> or the environment ask for the log.</summary>
    public static bool IsRequested(IEnumerable<string> args) =>
        args.Contains(Switch, StringComparer.OrdinalIgnoreCase)
        || Environment.GetEnvironmentVariable(EnvironmentVariable) == "1";

    /// <summary>Starts writing trace messages to the log file (idempotent). Failures leave the log disabled.</summary>
    public static void Enable()
    {
        if (Path is not null) return;
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicBurner", "logs");
            Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, $"diag-{DateTime.Now:yyyyMMdd}.log");
            var writer = new StreamWriter(path, append: true) { AutoFlush = true };
            Trace.Listeners.Add(new TextWriterTraceListener(writer)
            {
                TraceOutputOptions = TraceOptions.DateTime | TraceOptions.ThreadId,
            });
            Trace.AutoFlush = true;
            Path = path;
            Trace.TraceInformation($"MusicBurner diagnostic log started (pid {Environment.ProcessId}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Path = null;
        }
    }
}
