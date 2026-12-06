// QProbe: READ-ONLY probe deciding whether the program area of a closed CD-R was physically written.
// It never acquires exclusive access and only sends TEST UNIT READY (00h), READ DISC INFORMATION (51h),
// READ TOC/PMA/ATIP (43h), READ TRACK INFORMATION (52h), READ CD (BEh, main data off) and READ SUB-CHANNEL (42h).
// Any other opcode is refused by Run() before it reaches the transport.
//
// Usage: QProbe --drive F:
//        QProbe --read-bench [--drive F:] [--span 2000] [--budget 300]
//        QProbe --cdtext [--drive F:] [--reads 5]
//
// --read-bench measures READ CD throughput (speed command x C2 x zone, verifier pattern, transfer size); see ReadBench.
// It goes through ReadOnlyGuard, which additionally allows INQUIRY, GET CONFIGURATION, MODE SENSE, GET PERFORMANCE,
// SET CD SPEED, SET STREAMING (performance descriptor) and READ CD/READ CD MSF with user data, and nothing that writes.
//
// --cdtext reads CD-Text (READ TOC format 5) several times through ReadOnlyGuard and reports per read the packs with a
// bad CRC and the missing sequence numbers, then the merged fields and SIZE_INFO; see CdTextProbe.
//
// Idea: written CD-R program area carries Q sub-channel with ADR 1 and absolute MSF = LBA + 150. Unwritten groove
// has only ATIP wobble, so Q reads fail or return garbage.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using MusicBurner.Optical;
using MusicBurner.Optical.Mmc;
using MusicBurner.Platform.Windows;
using QProbe;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var options = ProbeArgs.Parse(args, out var argError);
if (options is null)
{
    Console.Error.WriteLine(argError);
    Console.Error.WriteLine(ProbeArgs.Usage);
    return 2;
}

var driveLetter = options.Drive;
var readBench = options.ReadBench;

using var watcher = new ImapiDriveWatcher();
DriveId? drive;
if (driveLetter is null)
{
    // --read-bench / --cdtext without --drive: only unambiguous with a single drive.
    if (watcher.Drives.Count != 1)
    {
        Console.Error.WriteLine($"{watcher.Drives.Count} drives present; pass --drive. Present: {string.Join(", ", watcher.Drives.Select(d => d.DisplayName))}");
        return 1;
    }

    drive = watcher.Drives[0];
}
else
{
    var tag = "(" + driveLetter.TrimEnd('\\', ':').ToUpperInvariant() + ":\\)";
    drive = watcher.Drives.FirstOrDefault(d => d.DisplayName.EndsWith(tag, StringComparison.Ordinal));
}

if (drive is null)
{
    Console.Error.WriteLine($"Drive {driveLetter} not found. Present: {string.Join(", ", watcher.Drives.Select(d => d.DisplayName))}");
    return 1;
}

using var transport = watcher.Open(drive);

if (readBench)
{
    return RunReadBench(transport, drive.DisplayName, options.Span, TimeSpan.FromSeconds(options.BudgetSeconds));
}

if (options.CdText)
{
    return RunCdText(transport, drive.DisplayName, options.Reads);
}

Console.WriteLine($"Drive: {drive.DisplayName}");
Console.WriteLine("Mode: read-only, no exclusive access.");
Console.WriteLine();

var probe = new Probe(transport);

// --- TEST UNIT READY ---
probe.Run("TEST UNIT READY", [0x00, 0, 0, 0, 0, 0], 0);

// --- READ DISC INFORMATION ---
var di = probe.Run("READ DISC INFORMATION", [0x51, 0, 0, 0, 0, 0, 0, 0x00, 0x22, 0], 34);
if (di is { Length: >= 7 })
{
    string[] discStatus = ["empty", "incomplete (appendable)", "complete (closed)", "other/random access"];
    string[] sessionState = ["empty", "incomplete", "reserved/damaged", "complete"];
    Console.WriteLine($"  erasable={(di[2] & 0x10) != 0} discStatus={discStatus[di[2] & 3]} lastSessionState={sessionState[(di[2] >> 2) & 3]}");
    Console.WriteLine($"  firstTrack={di[3]} sessions={di[4]} firstTrackLastSession={di[5]} lastTrackLastSession={di[6]}");
    if (di.Length >= 24)
    {
        Console.WriteLine($"  lastSessionLeadIn={di[17]:D2}:{di[18]:D2}:{di[19]:D2} lastPossibleLeadOut={di[21]:D2}:{di[22]:D2}:{di[23]:D2}");
    }
}

Console.WriteLine();

// --- READ TOC format 0 (LBA) ---
long? leadOutLba = null;
var toc0 = probe.Run("READ TOC format 0 (TOC, LBA)", Cdb.ReadToc(0, 0, msf: false, 0x0800), 0x0800);
if (toc0 is { Length: >= 4 })
{
    Console.WriteLine($"  firstTrack={toc0[2]} lastTrack={toc0[3]}");
    for (var o = 4; o + 8 <= toc0.Length; o += 8)
    {
        var lba = BinaryPrimitives.ReadInt32BigEndian(toc0.AsSpan(o + 4));
        var tno = toc0[o + 2];
        Console.WriteLine($"  track {(tno == 0xAA ? "AA" : tno.ToString())}: adr={toc0[o + 1] >> 4} ctl={toc0[o + 1] & 0xF:X1} start LBA {lba}");
        if (tno == 0xAA)
        {
            leadOutLba = lba;
        }
    }
}

Console.WriteLine();

// --- READ TOC format 1 (session info) ---
probe.Run("READ TOC format 1 (session info)", Cdb.ReadToc(1, 0, msf: false, 12), 12);
Console.WriteLine();

// --- READ TOC format 2 (full TOC, MSF) ---
var toc2 = probe.Run("READ TOC format 2 (full TOC, MSF)", Cdb.ReadToc(2, 1, msf: true, 0x0800), 0x0800);
if (toc2 is { Length: >= 4 })
{
    Console.WriteLine("  sess adr/ctl tno point min sec frm zero pmin psec pfrm");
    for (var o = 4; o + 11 <= toc2.Length; o += 11)
    {
        var d = toc2.AsSpan(o, 11);
        Console.WriteLine($"  {d[0],4} {d[1]:X2}      {d[2],3} {d[3]:X2}    {d[4],3} {d[5],3} {d[6],3} {d[7],4} {d[8],4} {d[9],4} {d[10],4}");
    }
}

Console.WriteLine();

// --- READ TOC format 4 (ATIP) ---
probe.Run("READ TOC format 4 (ATIP)", Cdb.ReadToc(4, 0, msf: true, 28), 28);
Console.WriteLine();

// --- READ TRACK INFORMATION, track 1 ---
var ti = probe.Run("READ TRACK INFORMATION (track 1)", [0x52, 0x01, 0, 0, 0, 1, 0, 0x00, 0x30, 0], 48);
if (ti is { Length: >= 28 })
{
    Console.WriteLine($"  track={ti[2]} session={ti[3]} damage={(ti[5] & 0x20) != 0} copy={(ti[5] & 0x10) != 0} trackMode={ti[5] & 0x0F:X1}");
    Console.WriteLine($"  RT={(ti[6] & 0x80) != 0} Blank={(ti[6] & 0x40) != 0} Packet={(ti[6] & 0x20) != 0} Fixed={(ti[6] & 0x10) != 0} dataMode={ti[6] & 0x0F:X1}");
    Console.WriteLine($"  LRA_V={(ti[7] & 0x02) != 0} NWA_V={(ti[7] & 0x01) != 0}");
    Console.WriteLine($"  trackStart={BinaryPrimitives.ReadInt32BigEndian(ti.AsSpan(8))} NWA={BinaryPrimitives.ReadInt32BigEndian(ti.AsSpan(12))} " +
                      $"freeBlocks={BinaryPrimitives.ReadInt32BigEndian(ti.AsSpan(16))} fixedPacketSize={BinaryPrimitives.ReadInt32BigEndian(ti.AsSpan(20))} " +
                      $"trackSize={BinaryPrimitives.ReadInt32BigEndian(ti.AsSpan(24))}");
}

Console.WriteLine();

// --- READ SUB-CHANNEL, current position ---
var sc = probe.Run("READ SUB-CHANNEL (current position, MSF)", [0x42, 0x02, 0x40, 0x01, 0, 0, 0, 0x00, 0x10, 0], 16);
if (sc is { Length: >= 16 })
{
    Console.WriteLine($"  audioStatus={sc[1]:X2} adr={sc[5] >> 4} ctl={sc[5] & 0xF:X1} track={sc[6]} index={sc[7]} " +
                      $"abs={sc[9]:D2}:{sc[10]:D2}:{sc[11]:D2} rel={sc[13]:D2}:{sc[14]:D2}:{sc[15]:D2}");
}

Console.WriteLine();

// --- Q probes ---
long[] lbas = [0, 300, 5000, 21329, 70000, 141000];
var verdicts = new List<(long Lba, bool Counted, bool Written, bool Garbage)>();
foreach (var lba in lbas)
{
    Console.WriteLine($"=== LBA {lba} (expected abs MSF {Msf3(lba + 150)}) ===");
    var counted = leadOutLba is null || lba < leadOutLba;
    if (!counted)
    {
        Console.WriteLine($"  note: LBA >= TOC lead-out ({leadOutLba}); probed but excluded from the verdict.");
    }

    var formattedOk = false;
    var anyData = false;

    // Formatted Q; when the frame is ADR 2/3 (MCN/ISRC), look at the next few sectors for a position frame.
    for (var k = 0; k < 4; k++)
    {
        var at = lba + k;
        var fq = probe.Run($"READ CD formatted Q @ {at}", ReadCdSub((int)at, 0x02), QSubchannel.FormattedLength);
        if (fq is null || fq.Length < 12)
        {
            break;
        }

        anyData |= !QSubchannel.AllZero(fq);
        var f = QSubchannel.Decode(fq);
        Console.WriteLine($"  raw={Convert.ToHexString(fq)}");
        Console.WriteLine($"  Q: {f}");
        Console.WriteLine($"  absMSF==LBA+150: {(f.MatchesLba(at) ? "YES" : "NO")}");
        if (f.Adr == 1 || !f.BcdValid)
        {
            formattedOk = f.MatchesLba(at);
            break;
        }
    }

    // Raw P-W; Q is bit 6 of each byte, CRC is checkable here.
    var rawOk = false;
    var rawCrcOk = false;
    var pw = probe.Run($"READ CD raw P-W @ {lba}", ReadCdSub((int)lba, 0x01), QSubchannel.RawLength);
    if (pw is { Length: >= QSubchannel.RawLength })
    {
        anyData |= !QSubchannel.AllZero(pw);
        var q = QSubchannel.ExtractQFromRaw(pw);
        var f = QSubchannel.Decode(q);
        rawCrcOk = f.CrcOk;
        rawOk = f.CrcOk && f.MatchesLba(lba);
        Console.WriteLine($"  Q(from P-W)={Convert.ToHexString(q)}");
        Console.WriteLine($"  Q: {f}");
        Console.WriteLine($"  CRC: {(f.CrcOk ? "OK" : "FAIL")}  absMSF==LBA+150: {(f.MatchesLba(lba) ? "YES" : "NO")}");
    }

    var written = formattedOk || rawOk;
    var garbage = !written && !rawCrcOk;
    Console.WriteLine($"  => {(written ? "VALID Q (written)" : anyData ? "no valid Q (garbage/mismatch)" : "no Q data (read failed or all zero)")}");
    Console.WriteLine();
    verdicts.Add((lba, counted, written, garbage));
}

var counted2 = verdicts.Where(v => v.Counted).ToList();
var writtenCount = counted2.Count(v => v.Written);
var badCount = counted2.Count(v => !v.Written && v.Garbage);
Console.WriteLine($"Summary: {writtenCount}/{counted2.Count} counted LBAs with valid Q; {badCount} failed/garbage.");
string verdict;
if (counted2.Count > 0 && writtenCount * 2 > counted2.Count)
{
    verdict = "PROGRAM AREA WRITTEN";
}
else if (counted2.Count > 0 && writtenCount == 0 && badCount == counted2.Count)
{
    verdict = "PROGRAM AREA NOT WRITTEN";
}
else
{
    verdict = "INCONCLUSIVE";
}

Console.WriteLine($"VERDICT: {verdict}");
return 0;

// READ CD (BEh): expected sector type any, 1 sector, byte 9 = 0 (no sync/header/user data/EDC, C2 none), byte 10 = sub-channel.
static byte[] ReadCdSub(int lba, byte subChannel)
{
    var c = new byte[12];
    c[0] = 0xBE;
    BinaryPrimitives.WriteInt32BigEndian(c.AsSpan(2), lba);
    c[8] = 1;
    c[9] = 0x00;
    c[10] = (byte)(subChannel & 0x07);
    return c;
}

// READ-ONLY read-speed benchmark; console + %TEMP%\QProbe\readbench-<timestamp>.log.
static int RunReadBench(IMmcTransport transport, string driveName, int span, TimeSpan budget)
{
    var dir = Path.Combine(Path.GetTempPath(), "QProbe");
    Directory.CreateDirectory(dir);
    var path = Path.Combine(dir, $"readbench-{DateTime.Now:yyyyMMdd-HHmmss}.log");
    using var file = new StreamWriter(path) { AutoFlush = true };
    void Log(string s)
    {
        Console.WriteLine(s);
        file.WriteLine(s);
    }

    using var cts = new CancellationTokenSource();
    ConsoleCancelEventHandler onCancel = (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };
    Console.CancelKeyPress += onCancel;
    try
    {
        Log($"QProbe read benchmark  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Log($"Drive: {driveName}");
        Log("Mode: READ-ONLY (no exclusive access; no write, blank, eject or MODE SELECT; only SET CD SPEED / SET STREAMING change the read speed).");
        int rc;
        try
        {
            rc = new ReadBench(transport, Log, span, budget, cts.Token).Run();
        }
        catch (OperationCanceledException)
        {
            Log("*** Cancelled (Ctrl+C). ***");
            rc = 130;
        }

        Log("");
        Log($"Log written to: {path}");
        return rc;
    }
    finally
    {
        Console.CancelKeyPress -= onCancel;
    }
}

// READ-ONLY CD-Text read-back diagnosis; console + %TEMP%\QProbe\cdtext-<timestamp>.log.
static int RunCdText(IMmcTransport transport, string driveName, int reads)
{
    var dir = Path.Combine(Path.GetTempPath(), "QProbe");
    Directory.CreateDirectory(dir);
    var path = Path.Combine(dir, $"cdtext-{DateTime.Now:yyyyMMdd-HHmmss}.log");
    using var file = new StreamWriter(path) { AutoFlush = true };
    void Log(string s)
    {
        Console.WriteLine(s);
        file.WriteLine(s);
    }

    Log($"QProbe CD-Text read-back  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
    Log($"Drive: {driveName}");
    Log($"Mode: READ-ONLY (no exclusive access; only READ TOC format 5 through the read-only guard), {reads} reads.");
    Log("");
    int rc;
    try
    {
        rc = new CdTextProbe(transport, Log, reads).Run();
    }
    catch (Exception ex) when (ex is OpticalException or InvalidOperationException)
    {
        Log($"*** {ex.GetType().Name}: {ex.Message} ***");
        rc = 1;
    }

    Log("");
    Log($"Log written to: {path}");
    return rc;
}

static string Msf3(long frames) => $"{frames / 4500:D2}:{frames / 75 % 60:D2}:{frames % 75:D2}";

namespace QProbe
{
    /// <summary>Runs whitelisted read-only commands with a 90 s timeout and prints status, duration and data.</summary>
    internal sealed class Probe(IMmcTransport transport)
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

        // TEST UNIT READY, READ SUB-CHANNEL, READ TOC/PMA/ATIP, READ DISC INFORMATION, READ TRACK INFORMATION, READ CD.
        private static readonly HashSet<byte> Allowed = [0x00, 0x42, 0x43, 0x51, 0x52, 0xBE];

        /// <summary>Returns the bytes transferred, or null on CHECK CONDITION / exception.</summary>
        public byte[]? Run(string name, byte[] cdb, int alloc)
        {
            if (!Allowed.Contains(cdb[0]))
            {
                throw new InvalidOperationException($"Opcode {cdb[0]:X2}h is not on the read-only whitelist.");
            }

            if (cdb[0] == 0xBE && (cdb[9] & 0xF8) != 0)
            {
                throw new InvalidOperationException("READ CD must have main data off.");
            }

            var data = new byte[alloc];
            var sw = Stopwatch.StartNew();
            MmcResult result;
            try
            {
                result = transport.Execute(cdb, data, ReadOnlySpan<byte>.Empty, Timeout);
            }
            catch (OpticalException ex)
            {
                Console.WriteLine($"{name}: EXCEPTION {ex.Message} ({sw.ElapsedMilliseconds} ms) cdb={Convert.ToHexString(cdb)}");
                return null;
            }

            sw.Stop();
            if (!result.Ok)
            {
                Console.WriteLine($"{name}: CHECK {result.Sense.Key:X2}/{result.Sense.Asc:X2}/{result.Sense.Ascq:X2} " +
                                  $"({sw.ElapsedMilliseconds} ms) cdb={Convert.ToHexString(cdb)}");
                return null;
            }

            var recovered = result.Sense == default ? string.Empty : $" recovered {result.Sense.Key:X2}/{result.Sense.Asc:X2}/{result.Sense.Ascq:X2}";
            Console.WriteLine($"{name}: OK {result.BytesTransferred} bytes{recovered} ({sw.ElapsedMilliseconds} ms)");
            var bytes = data[..result.BytesTransferred];
            if (bytes.Length > 0 && cdb[0] != 0xBE)
            {
                Console.WriteLine($"  data={Convert.ToHexString(bytes)}");
            }

            return bytes;
        }
    }
}
