using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using MusicBurner.Optical;
using MusicBurner.Optical.Burn;
using MusicBurner.Optical.Mmc;

namespace BurnSpike;

/// <summary>
/// Writes every line to the console and to a log file in %TEMP%\BurnSpike. All console and file I/O happens on one
/// background writer thread fed by a queue, so the burn's WRITE loop never blocks on Console.Write (e.g. a console in
/// selection mode). Call <see cref="Drain"/> before interactive prompts and before exit.
/// </summary>
internal static class Log
{
    private static readonly BlockingCollection<Action> Queue = new();
    private static StreamWriter? _file;
    private static bool _inProgressLine;
    private static Thread? _writer;

    public static string? FilePath { get; private set; }

    public static void Open()
    {
        var dir = Path.Combine(Path.GetTempPath(), "BurnSpike");
        Directory.CreateDirectory(dir);
        FilePath = Path.Combine(dir, "burnspike-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log");
        _file = new StreamWriter(FilePath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
        _writer = new Thread(() =>
        {
            foreach (var a in Queue.GetConsumingEnumerable())
            {
                try
                {
                    a();
                }
                catch (IOException)
                {
                    // Console or log file gone: nothing sensible to do.
                }
            }
        })
        {
            IsBackground = true,
            Name = "BurnSpike log writer",
        };
        _writer.Start();
    }

    /// <summary>Blocks until everything queued so far is written.</summary>
    public static void Drain()
    {
        if (_writer is null)
        {
            return;
        }

        using var done = new ManualResetEventSlim();
        Queue.Add(done.Set);
        done.Wait(TimeSpan.FromSeconds(10));
    }

    public static void Close()
    {
        Drain();
        Queue.Add(() =>
        {
            EndProgressLine();
            _file?.Dispose();
            _file = null;
        });
        Queue.CompleteAdding();
        _writer?.Join(TimeSpan.FromSeconds(10));
    }

    public static void Line(string text = "") => Enqueue(text, text, progress: false, toFile: true);

    public static void Error(string text) => Enqueue("!! " + text, "ERROR " + text, progress: false, toFile: true);

    /// <summary>Progress line: overwritten in place on an interactive console; milestones also go to the file.</summary>
    public static void Progress(string text, bool toFile) => Enqueue(text, text, progress: true, toFile);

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

    private static void Enqueue(string console, string file, bool progress, bool toFile)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss.fff ", CultureInfo.InvariantCulture);
        void Write()
        {
            if (!progress)
            {
                EndProgressLine();
                Console.WriteLine(console);
            }
            else if (Console.IsOutputRedirected)
            {
                // No carriage-return animation in captured output: only the milestone lines.
                if (toFile)
                {
                    Console.WriteLine(console);
                }
            }
            else
            {
                Console.Write("\r" + console.PadRight(70));
                _inProgressLine = true;
            }

            if (toFile)
            {
                _file?.WriteLine(stamp + file);
            }
        }

        if (_writer is null || Queue.IsAddingCompleted)
        {
            Write();
            return;
        }

        try
        {
            Queue.Add(Write);
        }
        catch (InvalidOperationException)
        {
            Write();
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
}
