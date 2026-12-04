using System.Globalization;
using System.Text;
using MusicBurner.Optical;
using MusicBurner.Optical.Burn;
using MusicBurner.Optical.Mmc;

namespace BurnSpike;

/// <summary>Writes every line to the console and to a log file in %TEMP%\BurnSpike.</summary>
internal static class Log
{
    private static readonly Lock Gate = new();
    private static StreamWriter? _file;
    private static bool _inProgressLine;

    public static string? FilePath { get; private set; }

    public static void Open()
    {
        var dir = Path.Combine(Path.GetTempPath(), "BurnSpike");
        Directory.CreateDirectory(dir);
        FilePath = Path.Combine(dir, "burnspike-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log");
        _file = new StreamWriter(FilePath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
    }

    public static void Close()
    {
        lock (Gate)
        {
            _file?.Dispose();
            _file = null;
        }
    }

    public static void Line(string text = "")
    {
        lock (Gate)
        {
            EndProgressLine();
            Console.WriteLine(text);
            _file?.WriteLine(Stamp() + text);
        }
    }

    public static void Error(string text)
    {
        lock (Gate)
        {
            EndProgressLine();
            // stdout, so errors stay in order with the rest of the output when it is captured.
            Console.WriteLine("!! " + text);
            _file?.WriteLine(Stamp() + "ERROR " + text);
        }
    }

    /// <summary>Overwrites the current console line (progress); the log file gets the line too.</summary>
    public static void Progress(string text, bool toFile)
    {
        lock (Gate)
        {
            if (Console.IsOutputRedirected)
            {
                // No carriage-return animation in captured output: only the milestone lines.
                if (toFile)
                {
                    Console.WriteLine(text);
                }
            }
            else
            {
                Console.Write("\r" + text.PadRight(70));
                _inProgressLine = true;
            }

            if (toFile)
            {
                _file?.WriteLine(Stamp() + text);
            }
        }
    }

    /// <summary>Logs an exception with its sense data, burn code and full chain.</summary>
    public static void Exception(string context, Exception ex)
    {
        Error($"{context}: {ex.GetType().Name}: {ex.Message}");
        if (ex is BurnException be)
        {
            Error($"  BurnException.Code = {be.Code}");
        }

        if (ex is OpticalException { Sense: { } s })
        {
            Error($"  Sense SK/ASC/ASCQ = {s.Key:X2}/{s.Asc:X2}/{s.Ascq:X2}  {SenseText.Describe(s, CultureInfo.InvariantCulture)}");
        }

        Error("  Full exception:");
        foreach (var line in ex.ToString().Split('\n'))
        {
            Error("    " + line.TrimEnd('\r'));
        }

        if (ex is BurnException { Cause: { } cause } && !ReferenceEquals(cause, ex.InnerException))
        {
            Error("  Cause:");
            foreach (var line in cause.ToString().Split('\n'))
            {
                Error("    " + line.TrimEnd('\r'));
            }
        }
    }

    private static void EndProgressLine()
    {
        if (_inProgressLine)
        {
            Console.WriteLine();
            _inProgressLine = false;
        }
    }

    private static string Stamp() => DateTime.Now.ToString("HH:mm:ss.fff ", CultureInfo.InvariantCulture);
}
