// BurnSpike: hardware spike for plan task 18 (reworked). Builds the plan of a real album (layout, CD-Text, media),
// and on explicit request simulates (Test Write) or really burns it with SaoBurner over ImapiTransport, then verifies.
//
// Usage:
//   BurnSpike --album <folder> [--drive F:] [--speed 16] [--pause-sec 0] [--initial-silence-sec 3] [--no-cdtext]
//             [--metadata <file.json>] [--simulate | --burn --i-understand-this-writes-the-disc] [--verify | --verify-quick] [--plan-only] [--trace]
//
//   (no action)   plan only (same as --plan-only): no image is built and nothing is written.
//   --simulate    builds the PCM image, runs SaoBurner with TestWrite=true, then checks that the disc is still blank.
//   --burn        real burn (TestWrite=false). Needs --i-understand-this-writes-the-disc AND typing YES at the prompt.
//   --verify      after --burn: MediaRefresher + DiscVerifier. Alone: verifies an already burned disc against the album.
//   --verify-quick  same as --verify, but a quick (sampling) verification: per track 10 s head/tail + 5 s windows, at least 25 %.
//
//   --trace       logs every MMC command (opcode, LBA, length, duration, status, sense).
//
//   --metadata    UTF-8 JSON overriding CD-Text: { "albumTitle", "albumPerformer", "tracks": [ { "file", "title", "performer" } ] }.
//                 "file" is an exact file name in the album folder (case-insensitive). When "tracks" is present it must list
//                 every album file exactly once; a track without "performer" inherits the disc performer.
//
// Every MMC CHECK CONDITION (SK/ASC/ASCQ) and every exception is logged to the console and %TEMP%\BurnSpike\*.log.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BurnSpike;
using MusicBurner.Audio;
using MusicBurner.Audio.Native;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;
using MusicBurner.Optical;
using MusicBurner.Optical.Burn;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Verify;
using MusicBurner.Platform.Windows;
using MusicBurner.Tags;

const string ConfirmFlag = "--i-understand-this-writes-the-disc";
string[] supportedExtensions = [".mp3", ".flac", ".wav", ".wma"];
var inv = CultureInfo.InvariantCulture;

Console.OutputEncoding = Encoding.UTF8;

// ---------------------------------------------------------------- arguments
string? album = null;
string? driveLetter = null;
var speed = 16;
var pauseSec = 0.0;
var initialSilenceSec = 3.0;
var noCdText = false;
var simulate = false;
var burn = false;
var confirmed = false;
var verify = false;
var verifyQuick = false;
var planOnly = false;
var trace = false;
string? metadataPath = null;

for (var i = 0; i < args.Length; i++)
{
    var a = args[i];
    var hasValue = i + 1 < args.Length;
    switch (a)
    {
        case "--album" when hasValue: album = args[++i]; break;
        case "--drive" when hasValue: driveLetter = args[++i]; break;
        case "--speed" when hasValue && int.TryParse(args[i + 1], NumberStyles.Integer, inv, out var sp) && sp >= 0:
            speed = sp; i++; break;
        case "--pause-sec" when hasValue && double.TryParse(args[i + 1], NumberStyles.Float, inv, out var ps) && ps >= 0:
            pauseSec = ps; i++; break;
        case "--initial-silence-sec" when hasValue && double.TryParse(args[i + 1], NumberStyles.Float, inv, out var si) && si >= 0:
            initialSilenceSec = si; i++; break;
        case "--no-cdtext": noCdText = true; break;
        case "--simulate": simulate = true; break;
        case "--burn": burn = true; break;
        case ConfirmFlag: confirmed = true; break;
        case "--verify": verify = true; break;
        case "--verify-quick": verify = verifyQuick = true; break;
        case "--plan-only": planOnly = true; break;
        case "--trace": trace = true; break;
        case "--metadata" when hasValue: metadataPath = args[++i]; break;
        default:
            Console.Error.WriteLine($"Unknown or malformed argument: {a}");
            return Usage();
    }
}

if (album is null)
{
    return Usage();
}

if (simulate && burn)
{
    Console.Error.WriteLine("--simulate and --burn are mutually exclusive.");
    return 2;
}

if (burn && !confirmed)
{
    Console.Error.WriteLine($"--burn writes the disc for real and needs {ConfirmFlag}.");
    return 2;
}

if (planOnly && (simulate || burn || verify))
{
    Console.Error.WriteLine("--plan-only cannot be combined with --simulate, --burn or --verify.");
    return 2;
}

if (simulate && verify)
{
    Console.Error.WriteLine("--verify is meaningless after --simulate (the disc stays blank).");
    return 2;
}

var mode = simulate ? "SIMULATE (Test Write)" : burn ? "REAL BURN" : verify ? "VERIFY existing disc" : "PLAN ONLY";

using var cts = new CancellationTokenSource();
LoggingTransport? activeTransport = null;
DateTime? lastCtrlC = null;
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    if (cts.IsCancellationRequested)
    {
        return;
    }

    // Real burn already writing: cancelling ruins the CD-R, so require a second Ctrl+C within 5 s.
    if (burn && activeTransport is { WriteStarted: true })
    {
        var now = DateTime.UtcNow;
        if (lastCtrlC is not { } prev || now - prev > TimeSpan.FromSeconds(5))
        {
            lastCtrlC = now;
            Log.Error("Ctrl+C during a REAL BURN: cancelling now leaves the CD-R unusable. Press Ctrl+C again within 5 s to cancel anyway.");
            return;
        }
    }

    Log.Error("Ctrl+C: cancelling." + (burn ? " NOTE: a real burn cancelled mid-way leaves a CD-R unusable." : string.Empty));
    cts.Cancel();
};
var ct = cts.Token;

Log.Open();
Log.Line("Console: " + NativeMethods.DisableQuickEdit());
try
{
    return Run();
}
catch (OperationCanceledException)
{
    Log.Error("Cancelled.");
    return 130;
}
catch (Exception ex)
{
    Log.Exception("Unhandled failure", ex);
    return 1;
}
finally
{
    Log.Line($"Log file: {Log.FilePath}");
    Log.Close();
}

int Run()
{
    Log.Line($"BurnSpike  mode: {mode}");
    Log.Line($"Album folder: {Path.GetFullPath(album)}");
    Log.Line(string.Create(inv, $"Options: speed={SpeedText(speed)} pause={pauseSec}s initial-silence={initialSilenceSec}s cdtext={(noCdText ? "off" : "on")}"));
    if (metadataPath is not null)
    {
        Log.Line($"Metadata: {Path.GetFullPath(metadataPath)}");
    }

    Log.Line();

    // ---------------------------------------------------------------- tracks
    if (!Directory.Exists(album))
    {
        Log.Error($"Folder not found: {album}");
        return 2;
    }

    var files = Directory.EnumerateFiles(album)
        .Where(f => supportedExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
        .OrderBy(f => Path.GetFileName(f), NaturalComparer.Instance)
        .ToList();
    if (files.Count == 0)
    {
        Log.Error($"No supported audio files ({string.Join(", ", supportedExtensions)}) in {album}");
        return 2;
    }

    // ---------------------------------------------------------------- metadata (validated before any drive access)
    AlbumMetadata? metadata = null;
    var metadataByIndex = new Dictionary<int, MetadataTrack>();
    if (metadataPath is not null)
    {
        if (!File.Exists(metadataPath))
        {
            Log.Error($"Metadata file not found: {metadataPath}");
            return 2;
        }

        try
        {
            metadata = AlbumMetadata.Load(metadataPath);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Log.Error($"Metadata file unusable ({metadataPath}): {ex.Message}");
            return 2;
        }

        var (byIndex, mdErrors) = metadata.Match(files);
        if (mdErrors.Count > 0)
        {
            foreach (var e in mdErrors)
            {
                Log.Error("Metadata: " + e);
            }

            Log.Error("Metadata does not match the album folder: refusing to continue.");
            return 2;
        }

        metadataByIndex = byIndex;
    }

    Log.Line($"FFmpeg {FfmpegLoader.EnsureLoaded()}");

    var tags = new List<TrackTags>();
    var infos = new List<AudioInfo>();
    foreach (var f in files)
    {
        ct.ThrowIfCancellationRequested();
        TrackTags t;
        try
        {
            t = TagReader.Read(f);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error($"Tags unreadable for {Path.GetFileName(f)} ({ex.GetType().Name}: {ex.Message}); using no tags.");
            t = new TrackTags(new Dictionary<CdTextField, string>(), new Dictionary<string, string>(), null, null, null, null, null, null);
        }

        tags.Add(t);
        Log.Progress($"Probing {Path.GetFileName(f)}", toFile: false);
        infos.Add(AudioProbe.Probe(f, ct));
    }

    var project = new BurnProject
    {
        InitialSilenceSectors = (int)Math.Round(initialSilenceSec * 75),
        // Fixed seed: simulate and burn runs must produce a bit-identical image (compare the logged SHA-256).
        DitherSeed = 0,
    };
    foreach (var (k, v) in DiscDefaults.FromTracks(tags))
    {
        if (!string.IsNullOrWhiteSpace(v))
        {
            project.Disc.Values[k] = v;
        }
    }

    var titleFromFileName = new HashSet<int>();
    for (var i = 0; i < files.Count; i++)
    {
        var item = new TrackItem
        {
            SourcePath = files[i],
            SourceFrames = infos[i].Frames44k,
            PauseBeforeSectors = i == 0 ? 0 : (int)Math.Round(pauseSec * 75),
        };
        foreach (var (f, v) in tags[i].CdText)
        {
            if (InheritableValue.IsDiscOnly(f) || string.IsNullOrWhiteSpace(v))
            {
                continue;
            }

            // Inherit (leave unset) when equal to the disc value.
            if (!InheritableValue.IsTrackOnly(f) && project.Disc.Values.TryGetValue(f, out var dv) && string.Equals(dv, v, StringComparison.Ordinal))
            {
                continue;
            }

            item.Own[f] = v;
        }

        if (project.Effective(item, CdTextField.Title) is null)
        {
            item.Own[CdTextField.Title] = Path.GetFileNameWithoutExtension(files[i]);
            titleFromFileName.Add(i);
        }

        project.Tracks.Add(item);
    }

    // ---------------------------------------------------------------- metadata overrides
    var discFromMetadata = new HashSet<CdTextField>();
    var titleFromMetadata = new HashSet<int>();
    var performerFromMetadata = new HashSet<int>();
    if (metadata is not null)
    {
        if (!string.IsNullOrWhiteSpace(metadata.AlbumTitle))
        {
            project.Disc.Values[CdTextField.Title] = metadata.AlbumTitle;
            discFromMetadata.Add(CdTextField.Title);
        }

        if (!string.IsNullOrWhiteSpace(metadata.AlbumPerformer))
        {
            project.Disc.Values[CdTextField.Performer] = metadata.AlbumPerformer;
            discFromMetadata.Add(CdTextField.Performer);
        }

        foreach (var (i, mt) in metadataByIndex)
        {
            var item = project.Tracks[i];
            if (!string.IsNullOrWhiteSpace(mt.Title))
            {
                item.Own[CdTextField.Title] = mt.Title;
                titleFromMetadata.Add(i);
                titleFromFileName.Remove(i);
            }

            // Performer absent from the entry: inherit the disc performer.
            item.Own.Remove(CdTextField.Performer);
            if (!string.IsNullOrWhiteSpace(mt.Performer))
            {
                item.Own[CdTextField.Performer] = mt.Performer;
                performerFromMetadata.Add(i);
            }
        }
    }

    var layout = DiscLayoutBuilder.Build(project);

    // ---------------------------------------------------------------- drive and media
    using var watcher = new ImapiDriveWatcher();
    DriveId? drive = SelectDrive(watcher);
    LoggingTransport? transport = null;
    MediaInfo? media = null;
    if (drive is not null)
    {
        // In --simulate the transport refuses SEND CUE SHEET / WRITE unless page 05h was selected with Test Write.
        transport = new LoggingTransport(watcher.Open(drive)) { RequireTestWrite = simulate, Trace = trace };
        activeTransport = transport;
        try
        {
            media = new MediaInfoProvider().Query(transport);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Exception("MediaInfoProvider.Query failed", ex);
        }
    }

    using var transportScope = transport;

    // ---------------------------------------------------------------- CD-Text
    var cdOptions = new CdTextOptions();
    var cdUsage = CdTextUsage.Percent(project, cdOptions);
    CdTextBlock? cdText = null;
    string? cdError = null;
    if (!noCdText)
    {
        try
        {
            var block = CdTextEncoder.Encode(project, cdOptions);
            cdText = block.Packs.IsEmpty ? null : block;
        }
        catch (InvalidOperationException ex)
        {
            cdError = ex.Message;
        }
    }

    // ---------------------------------------------------------------- validation
    var capacity = media is { LastLeadOutLba: > 0 } ? media.LastLeadOutLba : 0;
    var issues = LayoutValidation.Validate(layout, capacity > 0 ? capacity : long.MaxValue);

    // ---------------------------------------------------------------- plan
    PrintPlan(project, layout, infos, titleFromFileName, files, discFromMetadata, titleFromMetadata, performerFromMetadata);
    Log.Line();
    Log.Line("== CD-Text ==");
    if (noCdText)
    {
        Log.Line("  disabled (--no-cdtext)");
    }
    else
    {
        Log.Line(string.Create(inv, $"  usage: {cdUsage:0.0}% of {CdTextEncoder.MaxTextPacks} text packs (language 0x{cdOptions.LanguageCode:X2}, ISO-8859-1)"));
        if (cdError is not null)
        {
            Log.Error("  " + cdError);
        }
        else if (cdText is null)
        {
            Log.Line("  no CD-Text in this album (nothing to write)");
        }
        else
        {
            Log.Line($"  block: {cdText.Packs.Length / CdTextEncoder.PackSize} packs, lead-in cycle {CdTextEncoder.ToLeadInSectors(cdText).Length / SaoBurner.LeadInSectorBytes} sectors");
        }
    }

    Log.Line();
    Log.Line("== Fingerprints (compare between simulate and burn runs) ==");
    var layoutJson = JsonSerializer.Serialize(layout);
    Log.Line($"  layout SHA-256: {Sha(Encoding.UTF8.GetBytes(layoutJson))}");
    Log.Line($"  layout JSON: {layoutJson}");
    if (cdText is not null)
    {
        Log.Line($"  CD-Text packs SHA-256: {Sha(cdText.Packs.Span)} ({cdText.Packs.Length} bytes)");
        Log.Line($"  CD-Text lead-in SHA-256: {Sha(CdTextEncoder.ToLeadInSectors(cdText))}");
    }
    else
    {
        Log.Line("  CD-Text: none");
    }

    Log.Line(metadata is not null ? $"  metadata SHA-256: {metadata.Sha256}" : "  metadata: none");

    Log.Line();
    Log.Line("== Drive / media ==");
    if (drive is null)
    {
        Log.Line("  no drive");
    }
    else
    {
        Log.Line($"  drive: {drive.DisplayName}");
        Log.Line($"  MaxTransferBytes: {transport!.MaxTransferBytes}");
        if (media is null)
        {
            Log.Line("  media: query failed (see above)");
        }
        else
        {
            Log.Line($"  kind: {media.Kind}   state: {media.State}");
            Log.Line($"  lead-in start LBA: {media.LeadInStartLba}   last lead-out LBA: {media.LastLeadOutLba}" +
                     (media.LastLeadOutLba > 0 ? $" ({Msf(media.LastLeadOutLba)})" : string.Empty));
            Log.Line($"  write speeds: {(media.WriteSpeedsX.Count == 0 ? "(none reported)" : string.Join(", ", media.WriteSpeedsX.Select(s => s + "x")))}");
            Log.Line($"  CdTextCapable: {media.CdTextCapable}   TestWriteCapable: {media.TestWriteCapable}   BufeCapable: {media.BufeCapable}");
        }
    }

    Log.Line();
    Log.Line("== Capacity / validation ==");
    Log.Line($"  program length: {layout.LeadOutLba} sectors ({Msf(layout.LeadOutLba)})");
    if (capacity > 0)
    {
        Log.Line(string.Create(inv, $"  capacity: {capacity} sectors ({Msf(capacity)}), used {100.0 * layout.LeadOutLba / capacity:0.0}%, free {Msf(Math.Max(0, capacity - layout.LeadOutLba))}"));
    }
    else
    {
        Log.Line("  capacity: unknown (no blank CD in the drive) — capacity check skipped");
    }

    if (issues.Count == 0)
    {
        Log.Line("  layout: OK (<= 99 tracks, every track >= 4 s, fits)");
    }
    else
    {
        foreach (var issue in issues)
        {
            Log.Error($"  layout issue: {issue.Kind}{(issue.Track is { } n ? $" (track {n})" : string.Empty)}");
        }
    }

    var damaged = infos.Select((x, i) => (x, i)).Where(p => p.x.DamagedFrames > 0).ToList();
    foreach (var (x, i) in damaged)
    {
        Log.Error($"  warning: track {i + 1} has {x.DamagedFrames} damaged frames (skipped by the decoder)");
    }

    if (media is not null && media.WriteSpeedsX.Count > 0 && speed > 0 && !media.WriteSpeedsX.Contains(speed))
    {
        Log.Error($"  warning: {speed}x is not a reported write speed; the drive will pick the nearest one");
    }

    if (!simulate && !burn && !verify)
    {
        Log.Line();
        Log.Line("Plan only: no image built, nothing written.");
        return issues.Count == 0 && cdError is null ? 0 : 3;
    }

    // ---------------------------------------------------------------- preconditions for drive actions
    if (transport is null || media is null)
    {
        Log.Error("No usable drive/media: cannot continue.");
        return 1;
    }

    if (issues.Count > 0 || cdError is not null)
    {
        Log.Error("Plan has errors: refusing to continue.");
        return 3;
    }

    if (simulate || burn)
    {
        if (media.Kind is not (MediaKind.CdR or MediaKind.CdRw) || media.State != MediaState.Blank)
        {
            Log.Error($"Need a blank CD-R/RW; found {media.Kind} / {media.State}.");
            return 1;
        }

        if (capacity <= 0)
        {
            Log.Error("Disc capacity unknown: refusing to write.");
            return 1;
        }

        if (cdText is not null && !media.CdTextCapable)
        {
            Log.Error("Drive/media did not pass the CD-Text (SAO + R-W + page 05h) probe. Re-run with --no-cdtext to write without CD-Text.");
            return 1;
        }

        if (simulate && !media.TestWriteCapable)
        {
            Log.Error("Drive does not report Test Write for this media: simulation is not possible.");
            return 1;
        }
    }
    else if (media.State is MediaState.Blank or MediaState.None)
    {
        Log.Error($"--verify needs a burned disc; found {media.Kind} / {media.State}.");
        return 1;
    }

    if (burn)
    {
        Log.Line();
        Log.Line("!!! REAL BURN: this writes the CD-R permanently (it cannot be erased). !!!");
        Log.Line(string.Create(inv, $"!!! {project.Tracks.Count} tracks, {Msf(layout.LeadOutLba)}, {SpeedText(speed)},CD-Text {(cdText is null ? "off" : "on")} on {drive!.DisplayName}"));
        if (Console.IsInputRedirected)
        {
            Log.Error("stdin is redirected: the YES confirmation must be typed interactively. Aborting.");
            return 2;
        }

        Log.Drain();
        Console.Write("Type YES (uppercase) to burn, anything else aborts: ");
        var answer = Console.ReadLine();
        if (!string.Equals(answer?.Trim(), "YES", StringComparison.Ordinal))
        {
            Log.Line("Not confirmed. Nothing written.");
            return 2;
        }

        Log.Line("Confirmed by user.");
    }

    // Keep the system awake for the whole image/burn/verify run (same thread sets and clears the state).
    Log.Line(NativeMethods.KeepAwake() ? "System sleep blocked (SetThreadExecutionState)." : "!! SetThreadExecutionState failed: disable sleep manually.");
    try
    {
        return Act(transport, media, project, layout, cdText);
    }
    finally
    {
        NativeMethods.AllowSleep();
    }
}

int Act(LoggingTransport transport, MediaInfo media, BurnProject project, DiscLayout layout, CdTextBlock? cdText)
{
    // ---------------------------------------------------------------- image
    var tempDir = Path.Combine(Path.GetTempPath(), "BurnSpike");
    Log.Line();
    Log.Line($"== Building PCM image in {tempDir} ({PcmImageBuilder.RequiredBytes(layout) / (1024.0 * 1024.0):0.0} MiB) ==");
    using var image = PcmImageBuilder.Build(project, layout, new PipelineOptions(), tempDir, new FractionProgress("image"), ct);
    Log.Line("Image ready.");
    Log.Line($"  PCM image SHA-256: {ImageSha(image)} ({image.TotalFrames} frames)");

    if (simulate || burn)
    {
        var opts = new BurnOptions(speed, TestWrite: simulate, Bufe: media.BufeCapable);
        Log.Line();
        Log.Line($"== {(simulate ? "Simulation (TestWrite=true)" : "Burn (TestWrite=false)")}: speed {SpeedText(opts.SpeedX)}, BUFE {opts.Bufe}, CD-Text {(cdText is null ? "off" : "on")} ==");
        // Diagnostics: page 05h as read back after MODE SELECT and the write speed the drive reports in page 2Ah.
        var burner = new SaoBurner(CdTextEncoder.ToLeadInSectors, line => Log.Line($"  {line}"));
        var started = DateTime.Now;
        try
        {
            burner.Burn(transport, layout, image, cdText, opts, new PhaseProgress(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            transport.Flush();
            Log.Exception(simulate ? "Simulation failed" : "Burn failed", ex);
            return 1;
        }

        transport.Flush();
        Log.Line($"SaoBurner.Burn returned OK after {(DateTime.Now - started).TotalSeconds:0}s.");
        if (transport.ReleaseFailure is { } rel)
        {
            Log.Error($"WARNING: ReleaseExclusive failed after the {(simulate ? "simulation" : "burn")} ({rel.GetType().Name}: {rel.Message}). " +
                      "The write itself completed; continuing.");
        }

        if (simulate)
        {
            // GU90N: right after a simulation the drive reports a phantom CLOSED disc (full TOC, garbage on READ CD)
            // until the disc is ejected and reinserted. The disc state is only read after that reload.
            Log.Line("Simulation finished. The drive's view of the disc is not trustworthy until it is reloaded.");
            if (!ReloadDisc(transport, "Remove the disc and put it back in (close the tray) to check the simulation"))
            {
                Log.Error("RESULT: simulation finished but its blank check is INCONCLUSIVE (the disc was not reloaded). " +
                          "Do NOT burn yet: eject, reinsert, run --plan-only and confirm 'state: Blank' first.");
                return 1;
            }

            // Independent blank check: raw READ DISC INFORMATION plus a fresh MediaInfo (no cache).
            int status;
            MediaInfo after;
            try
            {
                var di = new MmcDevice(transport).ReadDiscInformation();
                status = di.Length > 2 ? di[2] & 0x03 : -1;
                after = new MediaInfoProvider(probeCdText: false).Query(transport);
            }
            catch (OpticalException ex)
            {
                transport.Flush();
                Log.Exception("Post-simulation blank check could not read the disc state", ex);
                Log.Error("RESULT: simulation finished but its blank check is INCONCLUSIVE. Do NOT burn yet: eject, reinsert, " +
                          "run --plan-only and confirm 'state: Blank' first.");
                return 1;
            }

            Log.Line($"READ DISC INFORMATION disc status = {status} ({(status == 0 ? "blank" : status == 1 ? "appendable" : status < 0 ? "short reply" : "complete")})");
            Log.Line($"MediaInfo after simulation and reload: {after.Kind} / {after.State}, lead-in {after.LeadInStartLba}, " +
                     $"last lead-out {after.LastLeadOutLba} (before: {media.Kind}, {media.LeadInStartLba}, {media.LastLeadOutLba})");
            if (status < 0 || after.Kind is not (MediaKind.CdR or MediaKind.CdRw) || after.State == MediaState.None)
            {
                Log.Error("RESULT: simulation finished but its blank check is INCONCLUSIVE (no readable CD after the reload). " +
                          "Do NOT burn yet: reinsert the disc, run --plan-only and confirm 'state: Blank' first.");
                return 1;
            }

            // Values a disc does not report (0) are not compared, so an unknown ATIP never hides a real burn.
            static bool Same(long a, long b) => a == 0 || b == 0 || a == b;
            if (after.Kind != media.Kind || !Same(after.LeadInStartLba, media.LeadInStartLba) ||
                !Same(after.LastLeadOutLba, media.LastLeadOutLba))
            {
                Log.Error("RESULT: INCONCLUSIVE: a DIFFERENT disc was reinserted (ATIP / capacity differ). " +
                          "Insert the simulated disc and run --plan-only to confirm 'state: Blank'.");
                return 1;
            }

            if (status == 0 && after.State == MediaState.Blank)
            {
                Log.Line("RESULT: simulation completed and the reloaded disc is still BLANK.");
                Log.Line("NEXT: run this tool with --plan-only and confirm 'state: Blank' " +
                         "(and the same layout / CD-Text SHA-256) before running --burn.");
                return 0;
            }

            Log.Error("RESULT: SIMULATION NOT HONORED: the disc is still written after it was ejected and reinserted. " +
                      "The drive burned it for real.");
            Log.Line("Verifying it like a real burn.");
            RunVerify(transport, layout, image, cdText);
            return 1;
        }

        Log.Line("RESULT: real burn completed without drive errors.");
        if (!verify)
        {
            return 0;
        }
    }

    return RunVerify(transport, layout, image, cdText) ? 0 : 1;
}

bool RunVerify(LoggingTransport transport, DiscLayout layout, MusicBurner.Core.Audio.IPcmImage image, CdTextBlock? cdText)
{
    Log.Line();
    Log.Line("== Verify ==");
    var dev = new MmcDevice(transport);
    VerifyReport report;
    var verifyClock = System.Diagnostics.Stopwatch.StartNew();
    for (var attempt = 0; ; attempt++)
    {
        // The drive (or Windows) may eject the disc right after a burn: refresh before verifying, and ask for the
        // disc when there is no TOC or no medium.
        Log.Line("Refreshing media (waiting for a TOC, up to 90 s)...");
        var refresh = MediaRefresher.Refresh(dev, TimeSpan.FromSeconds(90));
        if (refresh == RefreshResult.NeedsReload)
        {
            if (!ReloadDisc(transport, "No TOC yet. Close the tray (reinsert the disc)"))
            {
                Log.Error("The disc was not reloaded: cannot verify. Re-run later with --verify only.");
                return false;
            }

            refresh = MediaRefresher.Refresh(dev, TimeSpan.FromSeconds(90));
            if (refresh == RefreshResult.NeedsReload)
            {
                Log.Error("Still no TOC after reload: cannot verify. Re-run later with --verify only.");
                return false;
            }
        }

        transport.Flush();
        Log.Line("TOC present.");
        try
        {
            report = new DiscVerifier { Diagnostics = line => Log.Line($"  {line}") }.Verify(transport, layout, image, cdText, new PhaseProgress(),
                verifyQuick ? MusicBurner.Core.Model.VerifyMode.Quick : MusicBurner.Core.Model.VerifyMode.Full, ct);
            break;
        }
        catch (MediumLostException ex) when (attempt == 0)
        {
            // NoMedium / MediumChanged: the disc went away. Ask for it and verify once more.
            transport.Flush();
            Log.Exception($"Verification interrupted ({ex.Code})", ex);
            if (!ReloadDisc(transport, "Reinsert the disc (close the tray) to verify it"))
            {
                Log.Error("The disc was not reloaded: cannot verify. Re-run later with --verify only.");
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            transport.Flush();
            Log.Exception("Verification failed", ex);
            return false;
        }
    }

    transport.Flush();
    Log.Line($"TOC: {(report.TocOk ? "OK" : "MISMATCH")}");
    Log.Line($"CD-Text: {report.CdText}");
    Log.Line($"Read offset (write+read, samples): {report.ReadOffsetSamples}");
    Log.Line(string.Create(inv, $"Mode: {report.Mode} ({report.SampledSectors} of {report.TotalSectors} track sectors compared, {report.Coverage:P1})"));
    Log.Line(" #   result  differing  C2-sectors  CRC32");
    foreach (var t in report.Tracks)
    {
        Log.Line(string.Create(inv, $"{t.Number,2}   {(t.Ok ? "OK  " : "FAIL")}    {t.DifferingSectors,9}  {t.C2Errors,10}  {t.Crc32:X8}"));
    }

    Log.Line(string.Create(inv, $"Verify time: {verifyClock.Elapsed.TotalSeconds:0} s"));
    Log.Line($"RESULT: verify {(report.Ok ? "OK" : "FAILED")}");
    return report.Ok;
}

// Ejects (best effort), asks the user to take the disc out and put it back, and waits until the drive is ready with a
// disc again. False when the user gives up (types q) or stdin is not interactive.
bool ReloadDisc(LoggingTransport transport, string prompt)
{
    var dev = new MmcDevice(transport);
    transport.ReleaseExclusive();
    if (Console.IsInputRedirected)
    {
        Log.Error("stdin is redirected: cannot ask for the disc to be reloaded.");
        return false;
    }

    // The disc must be SEEN absent (TEST UNIT READY 02/3A) before the reinserted one is trusted: only an unload clears
    // the drive's state. A drive that acknowledges the eject without unloading is asked again.
    while (true)
    {
        try
        {
            dev.StartStop(eject: true);
            Log.Line("Eject command accepted.");
        }
        catch (OpticalException ex)
        {
            Log.Exception("Eject failed (take the disc out by hand)", ex);
        }

        transport.Flush();
        if (SawNoMedium(dev, TimeSpan.FromSeconds(30)))
        {
            Log.Line("The drive reports no disc (unloaded).");
            break;
        }

        transport.Flush();
        Log.Drain();
        Console.Write("The drive has not reported the disc as removed. Take the disc OUT, then press Enter (q gives up): ");
        if (string.Equals(Console.ReadLine()?.Trim(), "q", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
    }

    while (true)
    {
        Log.Drain();
        Console.Write($"{prompt}, then press Enter (q gives up): ");
        if (string.Equals(Console.ReadLine()?.Trim(), "q", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            if (ReadyWaiter.Wait(dev, Thread.Sleep, ct) == ReadyState.Ready)
            {
                transport.Flush();
                Log.Line("Disc loaded and drive ready.");
                return true;
            }

            Log.Line("The drive reports no disc.");
        }
        catch (OpticalException ex)
        {
            Log.Exception("The drive is not ready", ex);
        }

        transport.Flush();
    }
}

// Polls TEST UNIT READY until it reports no medium (02/3A) or the limit passes.
bool SawNoMedium(MmcDevice dev, TimeSpan limit)
{
    var clock = System.Diagnostics.Stopwatch.StartNew();
    while (true)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            dev.TestUnitReady();
        }
        catch (OpticalException ex) when (ex.Sense is { Asc: 0x3A })
        {
            return true;
        }
        catch (OpticalException)
        {
            // Not ready / unit attention: keep polling.
        }

        if (clock.Elapsed >= limit)
        {
            return false;
        }

        Thread.Sleep(500);
    }
}

void PrintPlan(BurnProject project, DiscLayout layout, List<AudioInfo> infos, HashSet<int> titleFromFileName, List<string> files,
    HashSet<CdTextField> discFromMetadata, HashSet<int> titleFromMetadata, HashSet<int> performerFromMetadata)
{
    Log.Line();
    Log.Line("== Disc ==");
    foreach (var f in new[] { CdTextField.Title, CdTextField.Performer, CdTextField.Songwriter, CdTextField.Composer, CdTextField.Genre, CdTextField.UpcEan })
    {
        if (project.Disc.Values.TryGetValue(f, out var v) && v is not null)
        {
            Log.Line($"  {f,-10}: {v}{(discFromMetadata.Contains(f) ? " [metadata]" : string.Empty)}");
        }
    }

    Log.Line($"  MCN       : {layout.Mcn ?? "(none)"}");
    Log.Line(string.Create(inv, $"  initial silence: {project.InitialSilenceSectors} sectors; pause between tracks: {(project.Tracks.Count > 1 ? project.Tracks[1].PauseBeforeSectors : 0)} sectors"));
    Log.Line();
    Log.Line("== Tracks ==");
    for (var i = 0; i < project.Tracks.Count; i++)
    {
        var t = project.Tracks[i];
        var l = layout.Tracks[i];
        var info = infos[i];
        var title = project.Effective(t, CdTextField.Title) + (titleFromFileName.Contains(i) ? " [title from file name]" : string.Empty) +
                    (titleFromMetadata.Contains(i) ? " [metadata]" : string.Empty);
        var performer = project.Effective(t, CdTextField.Performer) ?? "-";
        var inherited = (t.Own.ContainsKey(CdTextField.Performer) ? string.Empty : " (disc)") +
                        (performerFromMetadata.Contains(i) || (!t.Own.ContainsKey(CdTextField.Performer) && discFromMetadata.Contains(CdTextField.Performer)) ? " [metadata]" : string.Empty);
        Log.Line(string.Create(inv, $"{l.Number,2}. {title}"));
        Log.Line(string.Create(inv, $"    performer: {performer}{inherited}") +
                 (project.Effective(t, CdTextField.Songwriter) is { } sw ? $"   songwriter: {sw}" : string.Empty) +
                 (project.Effective(t, CdTextField.Composer) is { } co ? $"   composer: {co}" : string.Empty) +
                 (t.Own.TryGetValue(CdTextField.Isrc, out var isrc) && isrc is not null ? $"   ISRC: {isrc}" : string.Empty));
        Log.Line(string.Create(inv,
            $"    audio {Dur(info.Frames44k)} ({info.Codec}, {info.SampleRate} Hz, {info.Bits} bit, {info.Channels} ch{(info.HasGaplessInfo ? string.Empty : ", no gapless info")})" +
            $"   index0 {l.Index0Lba} index1 {l.Index1Lba} end {l.EndLba} ({Msf(l.EndLba - l.Index1Lba)})"));
        Log.Line($"    file: {Path.GetFileName(files[i])}");
    }

    Log.Line();
    Log.Line($"Total: {project.Tracks.Count} tracks, {Msf(layout.LeadOutLba)} ({layout.LeadOutLba} sectors incl. initial silence/pauses)");
}

DriveId? SelectDrive(ImapiDriveWatcher watcher)
{
    if (watcher.Drives.Count == 0)
    {
        Log.Error("No optical drive found.");
        return null;
    }

    if (driveLetter is null)
    {
        if (watcher.Drives.Count > 1 && (simulate || burn))
        {
            Log.Error($"Several drives present: --drive is required with --simulate/--burn. Present: {string.Join(", ", watcher.Drives.Select(d => d.DisplayName))}");
            return null;
        }

        if (watcher.Drives.Count > 1)
        {
            Log.Line($"Several drives; using the first. Present: {string.Join(", ", watcher.Drives.Select(d => d.DisplayName))}");
        }

        return watcher.Drives[0];
    }

    var tag = "(" + driveLetter.TrimEnd('\\', ':').ToUpperInvariant() + ":\\)";
    var match = watcher.Drives.FirstOrDefault(d => d.DisplayName.EndsWith(tag, StringComparison.Ordinal));
    if (match is null)
    {
        Log.Error($"Drive {driveLetter} not found. Present: {string.Join(", ", watcher.Drives.Select(d => d.DisplayName))}");
    }

    return match;
}

static string SpeedText(int x) => x <= 0 ? "max" : x.ToString(CultureInfo.InvariantCulture) + "x";

static string Sha(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data));

static string ImageSha(MusicBurner.Core.Audio.IPcmImage image)
{
    using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    var buf = new byte[1 << 20];
    long frame = 0;
    int n;
    while ((n = image.Read(frame, buf)) > 0)
    {
        h.AppendData(buf, 0, n);
        frame += n / 4;
    }

    return Convert.ToHexString(h.GetHashAndReset());
}

static string Msf(long sectors)
{
    var neg = sectors < 0;
    var s = Math.Abs(sectors);
    return string.Create(CultureInfo.InvariantCulture, $"{(neg ? "-" : string.Empty)}{s / 4500:00}:{s / 75 % 60:00}:{s % 75:00}");
}

static string Dur(long frames44k)
{
    var sec = frames44k / 44100.0;
    return string.Create(CultureInfo.InvariantCulture, $"{(int)(sec / 60):00}:{sec % 60:00.000}");
}

static int Usage()
{
    Console.Error.WriteLine(
        "Usage: BurnSpike --album <folder> [--drive F:] [--speed 16] [--pause-sec 0] [--initial-silence-sec 3] [--no-cdtext]\n" +
        "                 [--metadata <file.json>] [--simulate | --burn " + ConfirmFlag + "] [--verify | --verify-quick] [--plan-only] [--trace]");
    return 2;
}
