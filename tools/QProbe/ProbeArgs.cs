namespace QProbe;

/// <summary>Command line of QProbe.</summary>
/// <param name="Drive">Drive letter (e.g. <c>F:</c>); null = the only drive present (read bench and CD-Text only).</param>
/// <param name="ReadBench">--read-bench: READ CD throughput benchmark (<see cref="QProbe.ReadBench"/>).</param>
/// <param name="Span">--span: sectors per zone of the read bench.</param>
/// <param name="BudgetSeconds">--budget: time budget of the read bench.</param>
/// <param name="CdText">--cdtext: CD-Text read-back diagnosis (<see cref="CdTextProbe"/>).</param>
/// <param name="Reads">--reads: READ TOC format 5 count of --cdtext.</param>
public sealed record ProbeArgs(string? Drive, bool ReadBench, int Span, int BudgetSeconds, bool CdText, int Reads)
{
    /// <summary>Default --reads of --cdtext.</summary>
    public const int DefaultReads = 5;

    /// <summary>Largest --reads accepted.</summary>
    public const int MaxReads = 100;

    /// <summary>Usage text.</summary>
    public const string Usage =
        "Usage: QProbe --drive <letter>:\n" +
        "       QProbe --read-bench [--drive <letter>:] [--span <sectors>] [--budget <seconds>]\n" +
        "       QProbe --cdtext [--drive <letter>:] [--reads <n>]   (default 5 reads, at most 100)";

    /// <summary>Parses <paramref name="args"/>; null with <paramref name="error"/> set when they are invalid.</summary>
    public static ProbeArgs? Parse(IReadOnlyList<string> args, out string? error)
    {
        string? drive = null;
        var readBench = false;
        var cdText = false;
        var span = 2000;
        var budget = 300;
        var reads = DefaultReads;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--drive" when i + 1 < args.Count:
                    drive = args[++i];
                    break;
                case "--read-bench":
                    readBench = true;
                    break;
                case "--cdtext":
                    cdText = true;
                    break;
                case "--span" when i + 1 < args.Count && int.TryParse(args[i + 1], out var s) && s > 0:
                    span = s;
                    i++;
                    break;
                case "--budget" when i + 1 < args.Count && int.TryParse(args[i + 1], out var b) && b > 0:
                    budget = b;
                    i++;
                    break;
                case "--reads" when i + 1 < args.Count && int.TryParse(args[i + 1], out var r) && r is > 0 and <= MaxReads:
                    reads = r;
                    i++;
                    break;
                default:
                    error = $"Unknown or invalid argument: {args[i]}";
                    return null;
            }
        }

        if (readBench && cdText)
        {
            error = "--read-bench and --cdtext cannot be combined.";
            return null;
        }

        if (drive is null && !readBench && !cdText)
        {
            error = "Missing --drive.";
            return null;
        }

        error = null;
        return new ProbeArgs(drive, readBench, span, budget, cdText, reads);
    }
}
