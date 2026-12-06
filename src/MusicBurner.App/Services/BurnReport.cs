using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using MusicBurner.App.Localization;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.Model;

namespace MusicBurner.App.Services;

/// <summary>What a burn report says about the run besides its <see cref="BurnOutcome"/>: project, drive and settings.</summary>
public sealed record BurnReportInfo
{
    /// <summary>Version of the app (informational version).</summary>
    public string AppVersion { get; init; } = CurrentAppVersion;

    /// <summary>Full path of the project file; null when it was never saved.</summary>
    public string? ProjectPath { get; init; }

    /// <summary>Album title (CD-Text of the disc).</summary>
    public string? AlbumTitle { get; init; }

    /// <summary>Album performer (CD-Text of the disc).</summary>
    public string? AlbumPerformer { get; init; }

    /// <summary>Display name of the drive.</summary>
    public string? DriveName { get; init; }

    /// <summary>Write speed picked for the run.</summary>
    public int SpeedX { get; init; }

    /// <summary>Copies requested.</summary>
    public int Copies { get; init; } = 1;

    /// <summary>Simulation (Test Write).</summary>
    public bool TestWrite { get; init; }

    /// <summary>Verification on.</summary>
    public bool Verify { get; init; }

    /// <summary>Verification mode (Full / Quick).</summary>
    public VerifyMode VerifyMode { get; init; }

    /// <summary>ReplayGain mode.</summary>
    public ReplayGainMode ReplayGain { get; init; }

    /// <summary>CD-Text block language code (EBU Tech 3264).</summary>
    public byte CdTextLanguage { get; init; }

    /// <summary>CD-Text limited to ASCII.</summary>
    public bool AsciiOnly { get; init; }

    /// <summary>CD-Text car player compatibility.</summary>
    public bool CdTextCompat { get; init; }

    /// <summary>Informational version of the app assembly.</summary>
    public static string CurrentAppVersion =>
        typeof(BurnReportInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(BurnReportInfo).Assembly.GetName().Version?.ToString() ?? "?";

    /// <summary>Settings part taken from <paramref name="s"/>; <paramref name="speedX"/> is the speed of the run.</summary>
    public static BurnReportInfo From(AppSettings s, int speedX)
    {
        ArgumentNullException.ThrowIfNull(s);
        return new BurnReportInfo
        {
            SpeedX = speedX,
            Copies = s.TestWrite ? 1 : Math.Max(1, s.Copies),
            TestWrite = s.TestWrite,
            Verify = s.Verify,
            VerifyMode = s.VerifyMode,
            ReplayGain = s.ReplayGain,
            CdTextLanguage = s.CdTextLanguage,
            AsciiOnly = s.AsciiOnly,
            CdTextCompat = s.CdTextCompat,
        };
    }
}

/// <summary>
/// Burn reports: one UTF-8 text file per REC run (<c>burn-yyyyMMdd-HHmmss[-FAIL].txt</c>, local time) in
/// <see cref="Folder"/> (<see cref="AppDataPaths.Reports"/> in the app), localized in the UI language. Its first line is
/// the machine-readable <c>Status: OK</c> / <c>Status: FAIL</c>. <see cref="Cleanup"/> deletes reports without failures
/// older than <see cref="KeepDays"/> days; reports with failures are kept forever. Never throws on IO errors.
/// </summary>
public sealed class BurnReportStore(string folder, Func<DateTime> clock)
{
    /// <summary>Reports without failures older than this many days are deleted by <see cref="Cleanup"/>.</summary>
    public const int KeepDays = 30;

    /// <summary>First line of a report without failures.</summary>
    public const string StatusOk = "Status: OK";

    /// <summary>First line of a report with a failure.</summary>
    public const string StatusFail = "Status: FAIL";

    private const string FailSuffix = "-FAIL";

    /// <summary>Folder of the reports.</summary>
    public string Folder { get; } = folder ?? throw new ArgumentNullException(nameof(folder));

    /// <summary>
    /// True when the run deserves a report: anything but a run blocked or declined before any copy was started
    /// (validation, no disc, declined confirmation). Failures before the first copy (image) are reported.
    /// </summary>
    public static bool ShouldWrite(BurnOutcome o)
    {
        ArgumentNullException.ThrowIfNull(o);
        return !(o.Result is BurnResult.Blocked or BurnResult.Cancelled && o.Copies.Count == 0 && o.CopiesDone == 0
                 && o.Reports.Count == 0);
    }

    /// <summary>
    /// A failure: a result other than success (a user cancel alone is not one), a failed verification report, or a
    /// verification that could not finish (<c>VerifyFailed</c>, <c>VerifyNoToc</c>).
    /// </summary>
    public static bool HasFailure(BurnOutcome o)
    {
        ArgumentNullException.ThrowIfNull(o);
        return o.Result is BurnResult.Failed or BurnResult.Blocked
               || o.Reports.Any(r => !r.Ok)
               || o.Copies.Any(c => c.Report is { Ok: false } || c.VerifyWarning is not null)
               || o.Warnings.Any(IsVerifyWarning);
    }

    private static bool IsVerifyWarning(string w) =>
        w == "VerifyNoToc" || w == "VerifyFailed" || w.StartsWith("VerifyFailed:", StringComparison.Ordinal);

    /// <summary>File name of a report written at <paramref name="time"/>.</summary>
    public static string FileName(DateTime time, bool failure) =>
        "burn-" + time.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + (failure ? FailSuffix : "") + ".txt";

    /// <summary>
    /// Writes the report of <paramref name="o"/> (when <see cref="ShouldWrite"/>); returns its path, or null when
    /// skipped or the file could not be written (traced).
    /// </summary>
    public string? Write(BurnOutcome o, BurnReportInfo info, Localizer? loc = null)
    {
        ArgumentNullException.ThrowIfNull(o);
        ArgumentNullException.ThrowIfNull(info);
        if (!ShouldWrite(o)) return null;
        try
        {
            var now = clock();
            var failure = HasFailure(o);
            var text = BuildText(o, info, now, loc);
            Directory.CreateDirectory(Folder);
            var baseName = Path.GetFileNameWithoutExtension(FileName(now, failure));
            for (var n = 1; ; n++)
            {
                // Two runs in the same second: burn-...-2.txt, never overwrite a report.
                var path = Path.Combine(Folder, (n == 1 ? baseName : baseName + "-" + n.ToString(CultureInfo.InvariantCulture)) + ".txt");
                try
                {
                    using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                    using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                    writer.Write(text);
                    return path;
                }
                catch (IOException) when (File.Exists(path) && n < 100)
                {
                    // Taken: try the next suffix.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or System.Security.SecurityException)
        {
            Trace.TraceWarning($"Writing the burn report failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Deletes the reports (<c>burn-*.txt</c>) last written more than <see cref="KeepDays"/> days ago that have no failure
    /// (first line <see cref="StatusOk"/> and no <c>-FAIL</c> in the name); anything else is kept. Best effort: IO
    /// errors are ignored. Returns the number of deleted files.
    /// </summary>
    public int Cleanup()
    {
        var deleted = 0;
        try
        {
            if (!Directory.Exists(Folder)) return 0;
            var limit = clock().AddDays(-KeepDays);
            foreach (var file in Directory.EnumerateFiles(Folder, "burn-*.txt"))
            {
                try
                {
                    var name = Path.GetFileName(file);
                    if (!name.StartsWith("burn-", StringComparison.OrdinalIgnoreCase)
                        || !name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                        || name.Contains(FailSuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (File.GetLastWriteTime(file) >= limit || !IsOkReport(file)) continue;
                    File.Delete(file);
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // In use or protected: try again next time.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Trace.TraceWarning($"Cleaning up burn reports failed: {ex.Message}");
        }

        return deleted;
    }

    /// <summary>True when the first line of <paramref name="path"/> is <see cref="StatusOk"/>.</summary>
    private static bool IsOkReport(string path)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadLine()?.Trim() == StatusOk;
    }

    /// <summary>Opens <see cref="Folder"/> in Explorer (created if missing). Failures are traced.</summary>
    public static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = false });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
                                       or InvalidOperationException or PlatformNotSupportedException)
        {
            Trace.TraceWarning($"Opening the reports folder failed: {ex.Message}");
        }
    }

    /// <summary>Text of the report (status line first), localized with <paramref name="loc"/>.</summary>
    public static string BuildText(BurnOutcome o, BurnReportInfo info, DateTime time, Localizer? loc = null)
    {
        ArgumentNullException.ThrowIfNull(o);
        ArgumentNullException.ThrowIfNull(info);
        loc ??= Localizer.Instance;
        var inv = CultureInfo.InvariantCulture;
        string YesNo(bool b) => b ? loc["DialogYes"] : loc["DialogNo"];
        static string Or(string? s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s;

        var sb = new StringBuilder();
        sb.AppendLine(HasFailure(o) ? StatusFail : StatusOk);
        sb.AppendLine(loc["ReportTitle"]);
        sb.AppendLine(loc.Format("ReportDate", time.ToString("yyyy-MM-dd HH:mm:ss", inv)));
        sb.AppendLine(loc.Format("ReportVersion", info.AppVersion));
        sb.AppendLine(loc.Format("ReportProject", Or(info.ProjectPath, loc["ReportProjectUnsaved"])));
        sb.AppendLine(loc.Format("ReportAlbum", Or(info.AlbumTitle, "-"), Or(info.AlbumPerformer, "-")));
        sb.AppendLine(loc.Format("ReportDrive", Or(info.DriveName, "-")));
        sb.AppendLine();

        sb.AppendLine(loc["ReportSettings"]);
        sb.AppendLine("  " + loc.Format("ReportSpeed", info.SpeedX));
        sb.AppendLine("  " + loc.Format("ReportCopies", info.Copies));
        sb.AppendLine("  " + loc.Format("ReportTestWrite", YesNo(info.TestWrite)));
        sb.AppendLine("  " + loc.Format("ReportVerify", info.Verify ? loc["VerifyMode" + info.VerifyMode] : loc["DialogNo"]));
        sb.AppendLine("  " + loc.Format("ReportReplayGain", loc["ReplayGain" + info.ReplayGain]));
        var langKey = OptionsViewModel.CdTextLanguages.FirstOrDefault(l => l.Code == info.CdTextLanguage).Key;
        var langCode = "0x" + info.CdTextLanguage.ToString("X2", inv);
        sb.AppendLine("  " + loc.Format("ReportCdTextLanguage", langKey is null ? langCode : $"{loc[langKey]} ({langCode})"));
        sb.AppendLine("  " + loc.Format("ReportAsciiOnly", YesNo(info.AsciiOnly)));
        sb.AppendLine("  " + loc.Format("ReportCdTextCompat", YesNo(info.CdTextCompat)));
        sb.AppendLine();

        sb.AppendLine(loc.Format("ReportResult", loc["ReportResult_" + o.Result]));
        if (o.Code is not null) sb.AppendLine(loc.Format("ReportCode", o.Code));
        if (o.Detail is not null) sb.AppendLine(loc.Format("ReportDetail", o.Detail));
        sb.AppendLine(BurnMessages.OutcomeText(o, info.Copies, loc));
        if (o.Warnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(loc["ReportWarnings"]);
            foreach (var w in o.Warnings) sb.AppendLine("  " + w + " — " + BurnMessages.WarningText(w, loc));
        }

        foreach (var c in o.Copies)
        {
            sb.AppendLine();
            sb.AppendLine(loc.Format("ReportCopy", c.Number, c.Total,
                                     c.Written ? loc["ReportCopyWritten"] : loc["ReportCopyNotWritten"]));
            if (c.VerifyWarning is not null) sb.AppendLine(BurnMessages.WarningText(c.VerifyWarning, loc));
            if (c.Report is not null) sb.AppendLine(BurnMessages.VerifyReportText(c.Report, loc));
            else if (c.Written && c.VerifyWarning is null) sb.AppendLine(loc["ReportCopyNotVerified"]);
        }

        // Reports not tied to a copy entry (outcomes built without per-copy records).
        if (o.Copies.Count == 0 && o.Reports.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(BurnMessages.VerifyReportText(o, loc));
        }

        return sb.ToString();
    }
}
