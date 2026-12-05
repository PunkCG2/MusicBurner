using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using MusicBurner.Optical;
using MusicBurner.Optical.Mmc;

namespace QProbe;

/// <summary>Pure helpers of the read benchmark (speed, percentiles, disc zones).</summary>
public static class BenchMath
{
    /// <summary>CD-DA bytes per sector.</summary>
    public const int AudioBytes = 2352;

    /// <summary>C2 error pointer bytes per sector.</summary>
    public const int C2Bytes = 294;

    /// <summary>1x CD-DA = 75 sectors/s = 176 400 bytes/s.</summary>
    public const double BytesPerSecondAt1X = 176_400;

    /// <summary>X speed of <paramref name="sectors"/> audio sectors read in <paramref name="ms"/> milliseconds:
    /// (sectors·2352 B / s) / 176 400. 0 when no time elapsed.</summary>
    public static double XSpeed(long sectors, double ms) =>
        ms <= 0 ? 0 : sectors * (double)AudioBytes / (ms / 1000.0) / BytesPerSecondAt1X;

    /// <summary>Nearest-rank percentile (0–100) of <paramref name="values"/>; 0 for an empty list.</summary>
    public static double Percentile(IReadOnlyList<double> values, double p)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToArray();
        var rank = (int)Math.Ceiling(p / 100.0 * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }

    /// <summary>Largest sector count per READ CD that fits <paramref name="maxTransferBytes"/>.</summary>
    public static int MaxChunk(int maxTransferBytes, bool c2) =>
        Math.Max(1, maxTransferBytes / (AudioBytes + (c2 ? C2Bytes : 0)));

    /// <summary>
    /// Start LBAs of the start, middle and end zones for spans of <paramref name="span"/> sectors on a disc whose
    /// lead-out starts at <paramref name="leadOut"/>; the span is shrunk to a third of the disc when needed.
    /// </summary>
    public static (int Span, int Start, int Middle, int End) Zones(int leadOut, int span)
    {
        span = Math.Max(1, Math.Min(span, leadOut / 3));
        var middle = Math.Max(0, leadOut / 2 - span / 2);
        var end = Math.Max(0, leadOut - span - 1);
        return (span, 0, middle, end);
    }
}

/// <summary>
/// READ-ONLY read-speed benchmark (<c>QProbe --read-bench</c>). All commands go through <see cref="ReadOnlyGuard"/>;
/// the only state it changes is the drive's read speed (SET CD SPEED, SET STREAMING), as the verifier does.
/// </summary>
public sealed class ReadBench
{
    private static readonly TimeSpan RunCap = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LongRunCap = TimeSpan.FromSeconds(40);
    private const int MaxErrorsPerRun = 5;

    private readonly MmcDevice _dev;
    private readonly Action<string> _log;
    private readonly CancellationToken _ct;
    private readonly Stopwatch _total = Stopwatch.StartNew();
    private readonly TimeSpan _budget;
    private readonly int _requestedSpan;
    private readonly List<string> _summary = [];
    private readonly byte[] _buf;
    private int _leadOut;
    private CdCapabilities? _caps;

    public ReadBench(IMmcTransport transport, Action<string> log, int span, TimeSpan budget, CancellationToken ct)
    {
        _dev = new MmcDevice(new ReadOnlyGuard(transport));
        _log = log;
        _requestedSpan = span;
        _budget = budget;
        _ct = ct;
        _buf = new byte[Math.Max(transport.MaxTransferBytes, BenchMath.AudioBytes + BenchMath.C2Bytes)];
    }

    /// <summary>Runs every step; returns 0 when done (also when cut short by Ctrl+C or the time budget).</summary>
    public int Run()
    {
        var maxXfer = _dev.Transport.MaxTransferBytes;
        var chunkC2 = BenchMath.MaxChunk(maxXfer, c2: true);
        var chunkPlain = BenchMath.MaxChunk(maxXfer, c2: false);
        Log($"Transport MaxTransferBytes = {maxXfer} -> max {chunkC2} sectors/READ CD with C2, {chunkPlain} without.");
        if (maxXfer <= 65536)
        {
            Log("  (ImapiTransport caps transfers at 64 KiB: transfers larger than that cannot be tested.)");
        }

        Log("");
        if (!WaitReady())
        {
            return 1;
        }

        Identity();
        if (!ReadTocSummary())
        {
            return 1;
        }

        _caps = Page2A("initial", full: true);
        ReadPerformance();

        var (span, zStart, zMid, zEnd) = BenchMath.Zones(_leadOut, _requestedSpan);
        (string Name, int Lba)[] zones = [("start", zStart), ("middle", zMid), ("end", zEnd)];
        Log($"Span per run: {span} sectors ({span / 75.0:0.#} s of audio). Zones: start LBA {zStart}, middle {zMid}, end {zEnd}.");
        Log($"Time budget {_budget.TotalSeconds:0} s; per-run cap {RunCap.TotalSeconds:0} s. Ctrl+C stops after the current command.");
        Log("X = (sectors*2352 B/s)/176400. 'steady' excludes the first command (seek/spin-up). Latencies exclude the first command.");
        Log("");

        try
        {
            // --- A: speed command x C2 x zone, at the verifier's chunk size ---
            Section("A) Speed setting x C2 x zone (chunk = max that fits the transfer limit)");
            Log("  NOTE: 'as-is' must run first; a later SET cannot be undone by this tool (the drive keeps the last speed request).");
            foreach (var mode in new[] { "as-is", "CDSPEED-FFFF", "CDSPEED-max2A", "STREAMING-max" })
            {
                if (!ApplySpeed(mode))
                {
                    continue;
                }

                foreach (var c2 in new[] { true, false })
                {
                    foreach (var (zoneName, lba) in zones)
                    {
                        Measure($"A {mode,-13} C2={(c2 ? "on " : "off")} {zoneName,-6}", lba, span,
                                c2 ? chunkC2 : chunkPlain, c2, msf: false, gapMs: 0, RunCap);
                    }
                }

                Page2A($"after {mode} runs", full: false);
            }

            // --- C: the verifier's access pattern ---
            Section("C) Verifier pattern (SET CD SPEED FFFFh, READ CD with C2, chunk " + chunkC2 + ", sequential)");
            ApplySpeed("CDSPEED-FFFF");
            foreach (var gap in new[] { 0, 5, 20 })
            {
                Measure($"C gap={gap,2}ms between cmds middle", zMid, span, chunkC2, c2: true, msf: false, gap, RunCap);
            }

            Measure("C READ CD MSF (B9h) C2=on middle", zMid, span, chunkC2, c2: true, msf: true, gapMs: 0, RunCap);
            var longSpan = Math.Min(15000, _leadOut);
            Measure($"C long sequential from LBA 0 ({longSpan} sectors)", 0, longSpan, chunkC2, c2: true, msf: false,
                    gapMs: 0, LongRunCap, windowSectors: 1500);

            // --- B: transfer size ---
            Section("B) Transfer size (SET CD SPEED FFFFh, middle zone)");
            ApplySpeed("CDSPEED-FFFF");
            foreach (var c2 in new[] { true, false })
            {
                var max = c2 ? chunkC2 : chunkPlain;
                foreach (var n in new[] { 1, 8, 16, max }.Where(n => n <= max).Distinct())
                {
                    Measure($"B chunk={n,2} C2={(c2 ? "on " : "off")} middle", zMid, span, n, c2, msf: false, gapMs: 0, RunCap);
                }
            }

            Page2A("final", full: false);
        }
        catch (OperationCanceledException)
        {
            Log("");
            Log("*** Cancelled (Ctrl+C). Partial results below. ***");
        }

        Log("");
        Section("SUMMARY");
        foreach (var line in _summary)
        {
            Log(line);
        }

        Log($"Total runtime {_total.Elapsed.TotalSeconds:0.0} s.");
        return 0;
    }

    private void Log(string s) => _log(s);

    private void Section(string title)
    {
        Log("");
        Log("=== " + title + " ===");
        _summary.Add("--- " + title);
    }

    private bool WaitReady()
    {
        for (var i = 0; i < 15; i++)
        {
            _ct.ThrowIfCancellationRequested();
            try
            {
                _dev.TestUnitReady();
                Log("TEST UNIT READY: ready");
                return true;
            }
            catch (OpticalException ex)
            {
                if (i == 0 || i == 14)
                {
                    Log($"TEST UNIT READY: {ex.Message}");
                }

                if (ex.Sense is { Key: 2, Asc: 0x3A })
                {
                    Log("No disc in the drive. Insert the burned audio CD and run again.");
                    return false;
                }
            }

            Thread.Sleep(1000);
        }

        Log("Drive not ready after 15 s.");
        return false;
    }

    private void Identity()
    {
        Section("Drive");
        try
        {
            var q = _dev.Inquiry();
            static string Ascii(byte[] b, int from, int to) =>
                b.Length >= to ? Encoding.ASCII.GetString(b, from, to - from).Trim() : "?";
            Log($"INQUIRY: vendor '{Ascii(q, 8, 16)}' product '{Ascii(q, 16, 32)}' revision '{Ascii(q, 32, 36)}'");
        }
        catch (OpticalException ex)
        {
            Log($"INQUIRY failed: {ex.Message}");
        }

        try
        {
            var h = _dev.GetConfiguration(0x0000, 2, 16);
            if (h.Length >= 8)
            {
                Log($"Current profile: {BinaryPrimitives.ReadUInt16BigEndian(h.AsSpan(6)):X4}h (0008h = CD-ROM, 0009h = CD-R, 000Ah = CD-RW)");
            }
        }
        catch (OpticalException ex)
        {
            Log($"GET CONFIGURATION (profile) failed: {ex.Message}");
        }

        Feature(0x001E, "CD Read", f => $"CD-Text={(f & 0x01) != 0} C2={(f & 0x02) != 0} DAP={(f & 0x80) != 0}");
        Feature(0x0107, "Real Time Streaming",
                f => $"SW={(f & 0x01) != 0} WSPD={(f & 0x02) != 0} MP2A={(f & 0x04) != 0} SCS(SET CD SPEED)={(f & 0x08) != 0} RBCB={(f & 0x10) != 0}");
    }

    private void Feature(ushort code, string name, Func<byte, string> describe)
    {
        try
        {
            var r = _dev.GetConfiguration(code, 2, 32);
            if (r.Length >= 13 && BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(8)) == code)
            {
                Log($"Feature {code:X4}h {name}: current={(r[10] & 0x01) != 0} {describe(r[12])}");
            }
            else
            {
                Log($"Feature {code:X4}h {name}: not reported");
            }
        }
        catch (OpticalException ex)
        {
            Log($"Feature {code:X4}h {name}: GET CONFIGURATION failed: {ex.Message}");
        }
    }

    private bool ReadTocSummary()
    {
        Section("TOC");
        byte[] toc;
        try
        {
            toc = _dev.ReadToc(0, 1);
        }
        catch (OpticalException ex)
        {
            Log($"READ TOC failed: {ex.Message}");
            return false;
        }

        if (toc.Length < 4)
        {
            Log("READ TOC: short response");
            return false;
        }

        var tracks = 0;
        var data = 0;
        for (var o = 4; o + 8 <= toc.Length; o += 8)
        {
            var tno = toc[o + 2];
            var lba = BinaryPrimitives.ReadInt32BigEndian(toc.AsSpan(o + 4));
            if (tno == 0xAA)
            {
                _leadOut = lba;
            }
            else
            {
                tracks++;
                if ((toc[o + 1] & 0x04) != 0)
                {
                    data++;
                }
            }
        }

        Log($"Tracks {toc[2]}-{toc[3]} ({tracks} entries, {data} data), lead-out LBA {_leadOut} " +
            $"({_leadOut / 4500}:{_leadOut / 75 % 60:D2} of audio)");
        if (data > 0)
        {
            Log("  WARNING: data tracks present; READ CD of those sectors may be slower or fail. Use an audio CD.");
        }

        if (_leadOut <= 300)
        {
            Log("Disc too short to benchmark.");
            return false;
        }

        return true;
    }

    private CdCapabilities? Page2A(string when, bool full)
    {
        try
        {
            var c = _dev.ReadCdCapabilities();
            Log(string.Create(CultureInfo.InvariantCulture,
                $"Page 2Ah ({when}): current read {c.CurrentReadKBs} kB/s ({c.CurrentReadKBs / MediaInfoProvider.KBpsPerX:0.#}x), " +
                $"max read {c.MaxReadKBs} kB/s ({c.MaxReadKBs / MediaInfoProvider.KBpsPerX:0.#}x), " +
                $"current write {c.CurrentWriteKBs} kB/s, rotation={RotationName(c.RotationControl)}"));
            if (full)
            {
                Log($"  CD-DA={c.CdDaSupported} accurate-stream={c.CdDaAccurate} C2={c.C2PointersSupported} buffer={c.BufferKB} KiB " +
                    $"max write {c.MaxWriteKBs} kB/s");
                Log($"  write speed descriptors: {(c.WriteSpeeds.Count == 0 ? "none" : string.Join(", ", c.WriteSpeeds.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s} ({s / MediaInfoProvider.KBpsPerX:0.#}x)"))))}");
            }

            _summary.Add(string.Create(CultureInfo.InvariantCulture,
                $"  page 2Ah {when}: current read {c.CurrentReadKBs} kB/s ({c.CurrentReadKBs / MediaInfoProvider.KBpsPerX:0.#}x)"));
            return c;
        }
        catch (Exception ex) when (ex is OpticalException or ArgumentException)
        {
            Log($"Page 2Ah ({when}): MODE SENSE failed: {ex.Message}");
            return null;
        }
    }

    private static string RotationName(int r) => r switch
    {
        -1 => "n/a",
        0 => "CLV/PCAV",
        1 => "CAV",
        _ => r.ToString(CultureInfo.InvariantCulture),
    };

    private void ReadPerformance()
    {
        try
        {
            var ext = _dev.GetReadPerformance(0);
            if (ext.Count == 0)
            {
                Log("GET PERFORMANCE (type 0, read, nominal): no descriptors");
            }

            foreach (var e in ext)
            {
                Log(string.Create(CultureInfo.InvariantCulture,
                    $"GET PERFORMANCE read: LBA {e.StartLba} @ {e.StartKBs} kB/s ({e.StartKBs / MediaInfoProvider.KBpsPerX:0.#}x) -> " +
                    $"LBA {e.EndLba} @ {e.EndKBs} kB/s ({e.EndKBs / MediaInfoProvider.KBpsPerX:0.#}x)"));
            }
        }
        catch (OpticalException ex)
        {
            Log($"GET PERFORMANCE (type 0, read) failed: {ex.Message}");
        }
    }

    private bool ApplySpeed(string mode)
    {
        Log("");
        Log($"--- speed mode: {mode} ---");
        switch (mode)
        {
            case "as-is":
                Log("No speed command sent.");
                break;
            case "CDSPEED-FFFF":
                if (!Try("SET CD SPEED read=FFFFh write=FFFFh", () => _dev.SetCdSpeed(0xFFFF, 0xFFFF)))
                {
                    return false;
                }

                break;
            case "CDSPEED-max2A":
                var max = _caps?.MaxReadKBs ?? 0;
                if (max <= 0)
                {
                    Log("Skipped: page 2Ah reports no maximum read speed.");
                    return false;
                }

                if (!Try($"SET CD SPEED read={max} kB/s write=FFFFh", () => _dev.SetCdSpeed(max, 0xFFFF)))
                {
                    return false;
                }

                break;
            case "STREAMING-max":
                var end = Math.Max(0, _leadOut - 1);
                var fallback = (uint)(_caps?.MaxReadKBs is > 0 ? _caps.MaxReadKBs : 7056);
                var ok = Try("SET STREAMING read=1000000 kB/1000 ms (Exact=0, RDD=0)",
                             () => _dev.SetStreaming(StreamingPerformance.Descriptor(0, end, 1_000_000, 1000, 1_000_000, 1000)))
                         || Try($"SET STREAMING read={fallback} kB/1000 ms (Exact=0, RDD=0)",
                                () => _dev.SetStreaming(StreamingPerformance.Descriptor(0, end, fallback, 1000, fallback, 1000)));
                if (!ok)
                {
                    return false;
                }

                break;
        }

        Page2A($"after {mode}", full: false);
        return true;
    }

    private bool Try(string what, Action a)
    {
        _ct.ThrowIfCancellationRequested();
        var sw = Stopwatch.StartNew();
        try
        {
            a();
            var rec = _dev.LastRecovered is { } r ? $" (recovered {r.Key:X1}/{r.Asc:X2}/{r.Ascq:X2})" : string.Empty;
            Log($"{what}: OK{rec} ({sw.ElapsedMilliseconds} ms)");
            _summary.Add($"  {what}: OK{rec}");
            return true;
        }
        catch (OpticalException ex)
        {
            var sense = ex.Sense is { } s ? $" sense {s.Key:X1}/{s.Asc:X2}/{s.Ascq:X2}" : string.Empty;
            Log($"{what}: FAILED{sense}: {ex.Message} ({sw.ElapsedMilliseconds} ms)");
            _summary.Add($"  {what}: FAILED{sense}");
            return false;
        }
    }

    private void Measure(string label, int startLba, int sectors, int chunk, bool c2, bool msf, int gapMs, TimeSpan cap,
                         int windowSectors = 0)
    {
        _ct.ThrowIfCancellationRequested();
        if (_total.Elapsed > _budget)
        {
            Log($"{label}: SKIPPED (time budget of {_budget.TotalSeconds:0} s used)");
            _summary.Add($"{label}: skipped (time budget)");
            return;
        }

        var size = BenchMath.AudioBytes + (c2 ? BenchMath.C2Bytes : 0);
        chunk = Math.Max(1, Math.Min(chunk, _buf.Length / size));
        var endLba = Math.Min(startLba + sectors, _leadOut);
        var lat = new List<double>();
        double firstMs = 0;
        var firstSectors = 0;
        var read = 0;
        var errors = 0;
        string? firstError = null;
        var truncated = false;
        var freq = (double)Stopwatch.Frequency;
        var t0 = Stopwatch.GetTimestamp();
        var winStart = t0;
        var winSectors = 0;
        var windows = new List<string>();

        for (var lba = startLba; lba < endLba; lba += chunk)
        {
            if (_ct.IsCancellationRequested)
            {
                truncated = true;
                break;
            }

            if (Stopwatch.GetTimestamp() - t0 > cap.TotalSeconds * freq)
            {
                truncated = true;
                break;
            }

            if (gapMs > 0 && lba != startLba)
            {
                // Spin (not Sleep: ~15 ms timer granularity) to imitate the verifier's per-chunk compare work.
                var until = Stopwatch.GetTimestamp() + (long)(gapMs / 1000.0 * freq);
                while (Stopwatch.GetTimestamp() < until)
                {
                    Thread.SpinWait(50);
                }
            }

            var n = Math.Min(chunk, endLba - lba);
            var c0 = Stopwatch.GetTimestamp();
            try
            {
                var got = msf
                    ? _dev.ReadCdMsf(lba, n, c2, _buf)
                    : _dev.ReadCd(lba, n, c2, _buf);
                var ms = (Stopwatch.GetTimestamp() - c0) * 1000.0 / freq;
                var ok = Math.Min(got / size, n);
                read += ok;
                winSectors += ok;
                if (lba == startLba)
                {
                    firstMs = ms;
                    firstSectors = ok;
                }
                else
                {
                    lat.Add(ms);
                }

                if (got < n * size)
                {
                    errors++;
                    firstError ??= $"short transfer {got}/{n * size} bytes at LBA {lba}";
                }
            }
            catch (OpticalException ex)
            {
                errors++;
                firstError ??= $"LBA {lba}: {ex.Message}";
                if (lba == startLba)
                {
                    firstMs = (Stopwatch.GetTimestamp() - c0) * 1000.0 / freq;
                }

                if (errors >= MaxErrorsPerRun)
                {
                    break;
                }
            }

            if (windowSectors > 0 && winSectors >= windowSectors)
            {
                var now = Stopwatch.GetTimestamp();
                windows.Add(string.Create(CultureInfo.InvariantCulture,
                    $"    LBA {lba + n - winSectors,6}-{lba + n - 1,6}: {BenchMath.XSpeed(winSectors, (now - winStart) * 1000.0 / freq),5:0.0}x"));
                winStart = now;
                winSectors = 0;
            }
        }

        var wallMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / freq;
        var x = BenchMath.XSpeed(read, wallMs);
        var steady = BenchMath.XSpeed(read - firstSectors, wallMs - firstMs);
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{label}: lba {startLba} {read}/{endLba - startLba} sec chunk {chunk} in {wallMs / 1000:0.00} s => {x:0.0}x " +
            $"(steady {steady:0.0}x) | first {firstMs:0} ms | lat avg {(lat.Count > 0 ? lat.Average() : 0):0.0} " +
            $"p50 {BenchMath.Percentile(lat, 50):0.0} p95 {BenchMath.Percentile(lat, 95):0.0} " +
            $"max {(lat.Count > 0 ? lat.Max() : 0):0.0} ms | cmds {lat.Count + 1} err {errors}{(truncated ? " (time cap)" : string.Empty)}");
        Log(line);
        foreach (var w in windows)
        {
            Log(w);
        }

        if (firstError is not null)
        {
            Log($"    first error: {firstError}");
        }

        _summary.Add(line);
        _ct.ThrowIfCancellationRequested();
    }
}
