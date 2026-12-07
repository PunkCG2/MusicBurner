using System.Diagnostics;
using System.Text;

namespace MusicBurner.App.Services;

/// <summary>
/// Opt-in diagnostic log: with <c>--diag</c> on the command line or <c>MUSICBURNER_DIAG=1</c> in the environment,
/// every <see cref="Trace"/> message is appended to <c>%LOCALAPPDATA%\MusicBurner\logs\diag-yyyyMMdd.log</c>.
/// Files rotate: a new file each day and whenever one reaches <see cref="MaxFileBytes"/> (5 MB,
/// <c>diag-yyyyMMdd-2.log</c>, ...), and files older than <see cref="KeepDays"/> (7) days are deleted when the log
/// starts. Off by default; nothing is written otherwise. The log may contain file paths (audio files, projects).
/// </summary>
public static class DiagnosticLog
{
    /// <summary>Command-line switch that enables the log.</summary>
    public const string Switch = "--diag";

    /// <summary>Environment variable that enables the log when set to <c>1</c>.</summary>
    public const string EnvironmentVariable = "MUSICBURNER_DIAG";

    /// <summary>Largest size of one log file before the next one is started.</summary>
    public const long MaxFileBytes = 5 * 1024 * 1024;

    /// <summary>Log files older than this many days are deleted.</summary>
    public const int KeepDays = 7;

    /// <summary>Help text of <see cref="Switch"/> (shown by <c>--help</c>).</summary>
    public const string Help =
        "--diag   Writes a diagnostic log to %LOCALAPPDATA%\\MusicBurner\\logs (also MUSICBURNER_DIAG=1).\n" +
        "         The log may contain file paths (audio files and projects) and drive details;\n" +
        "         review it before sharing. Kept for 7 days, at most 5 MB per file.";

    /// <summary>Path of the current log file, or null while disabled.</summary>
    public static string? Path => _writer?.CurrentPath;

    private static RollingLogWriter? _writer;

    /// <summary>True when <paramref name="args"/> or the environment ask for the log.</summary>
    public static bool IsRequested(IEnumerable<string> args) =>
        args.Contains(Switch, StringComparer.OrdinalIgnoreCase)
        || Environment.GetEnvironmentVariable(EnvironmentVariable) == "1";

    /// <summary>Starts writing trace messages to the log file (idempotent). Failures leave the log disabled.</summary>
    public static void Enable()
    {
        if (_writer is not null) return;
        TextWriterTraceListener? listener = null;
        try
        {
            var dir = AppDataPaths.Logs;
            Directory.CreateDirectory(dir);
            Prune(dir, DateTime.Now);
            var writer = new RollingLogWriter(dir, () => DateTime.Now, MaxFileBytes);
            listener = new TextWriterTraceListener(writer)
            {
                TraceOutputOptions = TraceOptions.DateTime | TraceOptions.ThreadId,
            };
            Trace.Listeners.Add(listener);
            Trace.AutoFlush = true;
            _writer = writer;
            Trace.TraceInformation($"MusicBurner diagnostic log started (pid {Environment.ProcessId}). It may contain file paths.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (listener is not null) Trace.Listeners.Remove(listener); // A half-set-up listener must not stay.
            _writer = null;
        }
    }

    /// <summary>Deletes <c>diag-*.log</c> files in <paramref name="dir"/> last written more than <see cref="KeepDays"/> days ago.</summary>
    public static void Prune(string dir, DateTime now)
    {
        foreach (var file in Directory.EnumerateFiles(dir, "diag-*.log"))
        {
            try
            {
                if (File.GetLastWriteTime(file) < now.AddDays(-KeepDays)) File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use or protected: try again next time.
            }
        }
    }
}

/// <summary>
/// Text writer over <c>diag-yyyyMMdd[-n].log</c> files in a folder: appends to the day's file and moves to the next
/// one when the day changes or the file would exceed the size cap.
/// </summary>
public sealed class RollingLogWriter : TextWriter
{
    private readonly string _dir;
    private readonly Func<DateTime> _clock;
    private readonly long _maxBytes;
    private readonly Lock _lock = new();
    private StreamWriter? _current;
    private DateTime _day;
    private long _length;

    /// <summary>Creates the writer; the first file is opened on the first write.</summary>
    public RollingLogWriter(string dir, Func<DateTime> clock, long maxBytes)
    {
        _dir = dir;
        _clock = clock;
        _maxBytes = maxBytes;
    }

    /// <inheritdoc />
    public override Encoding Encoding => Encoding.UTF8;

    /// <summary>Path of the file being written, or null before the first write.</summary>
    public string? CurrentPath { get; private set; }

    /// <inheritdoc />
    public override void Write(char value) => Write(value.ToString());

    /// <inheritdoc />
    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

    /// <inheritdoc />
    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        lock (_lock)
        {
            var bytes = Encoding.UTF8.GetByteCount(value);
            var now = _clock();
            try
            {
                if (_current is null || now.Date != _day || (_length > 0 && _length + bytes > _maxBytes)) Open(now, bytes);
                _current!.Write(value);
                _current.Flush();
                _length += bytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // Trace does not catch listener errors: a log write must never throw into the app (disk full, folder
                // gone). The line is dropped and the next write opens the file again.
                DropCurrent();
            }
        }
    }

    /// <inheritdoc />
    public override void Flush()
    {
        lock (_lock)
        {
            try
            {
                _current?.Flush();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                DropCurrent();
            }
        }
    }

    // Under _lock: forgets the current file; disposing a writer whose stream already failed may throw again.
    private void DropCurrent()
    {
        var current = _current;
        _current = null;
        try
        {
            current?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_lock)
            {
                DropCurrent();
            }
        }

        base.Dispose(disposing);
    }

    // Shared for reading and writing: a second instance with --diag appends to the same day's file instead of failing.
    private void Open(DateTime now, long nextBytes)
    {
        DropCurrent();
        var stem = $"diag-{now:yyyyMMdd}";
        for (var n = 1; ; n++)
        {
            var path = System.IO.Path.Combine(_dir, n == 1 ? stem + ".log" : $"{stem}-{n}.log");
            var length = File.Exists(path) ? new FileInfo(path).Length : 0;
            if (length > 0 && length + nextBytes > _maxBytes) continue;
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            _current = new StreamWriter(stream, new UTF8Encoding(false));
            _day = now.Date;
            _length = length;
            CurrentPath = path;
            return;
        }
    }
}
