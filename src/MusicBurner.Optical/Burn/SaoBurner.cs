using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Burn;

/// <summary>
/// Session-at-once audio burner with optional CD-Text in the lead-in (spec §9.3, §9.4 steps 1–10). The CD-Text
/// lead-in encoder is injected: it returns n·96 bytes of R-W packed sub-channel, one 96-byte block per sector.
/// <paramref name="diagnostics"/>, when given, receives one-line notes on what the drive reports (page 05h read back,
/// current write speed); with null those extra queries are skipped where they only serve diagnostics.
/// A simulation returns normally with a final <see cref="BurnPhase.SimulationNeedsReload"/> report: whether the disc
/// stayed blank can only be read after the caller has ejected and reloaded it.
/// </summary>
public sealed class SaoBurner(Func<CdTextBlock, byte[]> leadInEncoder, Action<string>? diagnostics = null) : IDiscBurner
{
    /// <summary>Audio sector size.</summary>
    public const int SectorBytes = 2352;

    /// <summary>Lead-in sub-channel sector size (R-W packed).</summary>
    public const int LeadInSectorBytes = 96;

    /// <summary>SYNCHRONIZE CACHE timeout (the drive writes the lead-out meanwhile).</summary>
    public static readonly TimeSpan SyncTimeout = TimeSpan.FromMinutes(15);

    /// <summary>SYNCHRONIZE CACHE timeout when aborting a burn: bounded so cancel/failure never hangs for long.</summary>
    public static readonly TimeSpan AbortFlushTimeout = TimeSpan.FromSeconds(120);

    private const int BufferPollEveryWrites = 16;
    private const double MinFreeBufferFraction = 0.20;
    private const int MaxBufferWaits = 600;
    private const int MaxNotReadyRetries = 600;
    private static readonly TimeSpan PollDelay = TimeSpan.FromMilliseconds(50);

    private readonly Func<CdTextBlock, byte[]> _leadInEncoder =
        leadInEncoder ?? throw new ArgumentNullException(nameof(leadInEncoder));

    /// <summary>Wait primitive used for pacing; replaceable in tests.</summary>
    public Action<TimeSpan> Delay { get; init; } = Thread.Sleep;

    /// <inheritdoc />
    public void Burn(IMmcTransport t, DiscLayout layout, IPcmImage image, CdTextBlock? cdText,
                     BurnOptions o, IProgress<BurnProgress> p, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(t);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(o);
        ArgumentNullException.ThrowIfNull(p);

        var expectedFrames = (layout.LeadOutLba + 150) * DiscLayoutBuilder.FramesPerSector;
        if (image.TotalFrames != expectedFrames)
        {
            throw new ArgumentException(
                $"PCM image has {image.TotalFrames} frames; layout needs {expectedFrames}", nameof(image));
        }

        // Validate the cue sheet and CD-Text before touching the drive.
        var cue = CueSheetBuilder.Build(layout, cdText is not null);
        var leadIn = cdText is null ? null : _leadInEncoder(cdText);
        if (leadIn is not null && (leadIn.Length == 0 || leadIn.Length % LeadInSectorBytes != 0))
        {
            throw new ArgumentException("CD-Text lead-in must be a non-empty multiple of 96 bytes", nameof(cdText));
        }

        ct.ThrowIfCancellationRequested();
        p.Report(new BurnProgress(BurnPhase.Preparing, 0));

        var dev = new MmcDevice(t);
        var session = new Session(dev, Delay, ct);
        var locked = false;
        var finished = false;
        try
        {
            t.AcquireExclusive("MusicBurner");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new BurnException("ExclusiveAccessDenied", ex.Message, (ex as OpticalException)?.Sense, ex);
        }

        try
        {
            // 1. Ready (bounded wait for "becoming ready" / unit attention) and blank.
            if (ReadyWaiter.Wait(dev, Delay, ct) == ReadyState.NoMedium)
            {
                throw new BurnException("NoDisc");
            }

            var di = dev.ReadDiscInformation();
            if (di.Length <= 2 || (di[2] & 0x03) != 0)
            {
                throw new BurnException("DiscNotBlank");
            }

            // 2. ATIP: lead-in start (bytes 8–10) and last possible lead-out start (12–14), MSF. Always read, because
            //    it feeds the OverCapacity guard; mandatory only for CD-Text, whose lead-in the host writes from the
            //    ATIP lead-in start. Without CD-Text a failure is tolerated (disc information 21–23 is the fallback).
            byte[]? atip = null;
            try
            {
                atip = dev.ReadAtip();
            }
            catch (OpticalException) when (leadIn is null)
            {
                // Without CD-Text the drive writes the lead-in itself.
            }
            catch (OpticalException ex)
            {
                throw new BurnException("NoAtip", ex.Message, ex.Sense, ex);
            }

            var leadInStart = atip is { Length: >= 11 } ? (int)Msf.ToLba(atip[8], atip[9], atip[10]) : 0;
            if (leadIn is not null && leadInStart >= -150)
            {
                throw new BurnException("NoAtip", $"lead-in start {leadInStart}");
            }

            // A zero or FFh address means "unknown"; then the guard is skipped.
            long lastLeadOut = atip is { Length: >= 15 } && (atip[12] | atip[13] | atip[14]) != 0
                ? Msf.ToLba(atip[12], atip[13], atip[14], leadInWrap: false)
                : di.Length >= 24 && di[21] != 0xFF && (di[21] | di[22] | di[23]) != 0
                    ? Msf.ToLba(di[21], di[22], di[23], leadInWrap: false)
                    : 0;
            if (lastLeadOut > 0 && layout.LeadOutLba > lastLeadOut)
            {
                throw new BurnException("OverCapacity", $"lead-out {layout.LeadOutLba} > {lastLeadOut}");
            }

            // 3. Speed.
            var writeKBs = o.SpeedX <= 0 ? 0xFFFF : (int)Math.Round(o.SpeedX * MediaInfoProvider.KBpsPerX);
            dev.SetCdSpeed(0xFFFF, writeKBs);
            ReportWriteSpeed(dev);

            // 4. Write parameters page 05h: SAO, Test Write, BUFE. Read back before anything is written: a drive that
            //    silently ignores Test Write would otherwise burn the disc for real.
            dev.ModeSelect(WriteParametersPage(dev.ModeSense(0x05), o));
            CheckWriteParameters(dev.ModeSense(0x05), o);

            // OPC once the write parameters are set; skipped in simulation so the PCA is not consumed.
            if (!o.TestWrite)
            {
                try
                {
                    dev.SendOpc();
                }
                catch (OpticalException ex) when (ex.Sense is { Key: 5 })
                {
                    // ILLEGAL REQUEST: the drive does not support host-requested OPC; it calibrates on its own.
                }
            }

            // 5. Cue sheet.
            dev.SendCueSheet(cue);

            dev.PreventRemoval(true);
            locked = true;

            // 6. CD-Text lead-in, cycling the encoded sectors from the ATIP lead-in start up to LBA −151.
            if (leadIn is not null)
            {
                WriteLeadIn(session, leadIn, leadInStart, p);
            }

            // 7–8. Track 1 pregap (−150..−1) then program area (0..lead-out), from the PCM image.
            WriteProgram(session, image, layout.LeadOutLba, p);

            // 9. Lead-out.
            ct.ThrowIfCancellationRequested();
            p.Report(new BurnProgress(BurnPhase.Finalizing, 0));
            finished = true;
            dev.SynchronizeCache(SyncTimeout);

            // 10. Release the tray (exclusive access is released in finally).
            dev.PreventRemoval(false);
            locked = false;
            p.Report(new BurnProgress(BurnPhase.Finalizing, 1));

            // §9.3: a simulation must leave the disc blank, but the drive's state right after it cannot be trusted
            // (GU90N: phantom CLOSED disc with a full TOC and garbage on READ CD until it is ejected and reinserted).
            // The caller reloads the disc and checks it then; the burner never judges a simulation by itself.
            p.Report(o.TestWrite
                ? new BurnProgress(BurnPhase.SimulationNeedsReload, 1)
                : new BurnProgress(BurnPhase.Done, 1));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (BurnException)
        {
            throw;
        }
        catch (OpticalException ex)
        {
            throw new BurnException("DriveError", ex.Message, ex.Sense, ex);
        }
        catch (Exception ex) when (ex is not ArgumentException)
        {
            throw new BurnException("TransportError", ex.Message, null, ex);
        }
        finally
        {
            // Aborted after writing started: flush so the drive leaves write mode (it closes what it can).
            if (session.Started && !finished)
            {
                BestEffort(() => dev.SynchronizeCache(AbortFlushTimeout));
            }

            if (locked)
            {
                BestEffort(() => dev.PreventRemoval(false));
            }

            t.ReleaseExclusive();
        }
    }

    // Cleanup after a failure: the drive may be gone, and the original error matters more.
    private static void BestEffort(Action action)
    {
        try
        {
            action();
        }
        catch (Exception)
        {
            // Swallowed on purpose.
        }
    }

    /// <summary>
    /// Returns the page 05h to send: Write Type = SAO, Test Write and BUFE per <paramref name="o"/>. Built by the same
    /// helper the CD-Text capability probe uses, so both send an identical page.
    /// </summary>
    public static byte[] WriteParametersPage(ReadOnlySpan<byte> current, BurnOptions o)
    {
        ArgumentNullException.ThrowIfNull(o);
        return Mmc.WriteParametersPage.Sao(current, o.TestWrite, o.Bufe)
               ?? throw new BurnException("WriteParametersUnavailable");
    }

    /// <summary>
    /// Throws <c>WriteParametersNotHonored</c> unless the page 05h read back after MODE SELECT has Write Type = SAO,
    /// Test Write as requested and data block type 0.
    /// </summary>
    private void CheckWriteParameters(byte[] page, BurnOptions o)
    {
        var hex = Convert.ToHexString(page);
        diagnostics?.Invoke($"Write parameters page 05h read back: {hex}");
        var honoured = page.Length >= 5
                       && (page[0] & 0x3F) == 0x05
                       && (page[2] & 0x0F) == 0x02
                       && ((page[2] & 0x10) != 0) == o.TestWrite
                       && (page[4] & 0x0F) == 0x00;
        if (!honoured)
        {
            throw new BurnException("WriteParametersNotHonored",
                $"page 05h read back {hex}; expected SAO, Test Write {(o.TestWrite ? 1 : 0)}, data block type 0");
        }
    }

    // Page 2Ah bytes 28–29: current write speed selected (kB/s). Diagnostics only; never fails the burn.
    private void ReportWriteSpeed(MmcDevice dev)
    {
        if (diagnostics is null)
        {
            return;
        }

        try
        {
            var p = dev.ModeSense(0x2A);
            if (p.Length < 30)
            {
                diagnostics($"Current write speed: page 2Ah too short ({p.Length} bytes)");
                return;
            }

            var kbs = (p[28] << 8) | p[29];
            diagnostics($"Current write speed (page 2Ah): {kbs} kB/s ({kbs / MediaInfoProvider.KBpsPerX:0.#}x)");
        }
        catch (OpticalException ex)
        {
            diagnostics($"Current write speed: MODE SENSE page 2Ah failed ({ex.Message})");
        }
    }

    private static void WriteLeadIn(Session s, byte[] leadIn, int start, IProgress<BurnProgress> p)
    {
        var total = -150 - start;
        if (total <= 0)
        {
            return;
        }

        var cycle = leadIn.Length / LeadInSectorBytes;
        var perWrite = Math.Max(1, Math.Min(s.Device.Transport.MaxTransferBytes / LeadInSectorBytes, 0xFFFF));
        var buf = new byte[perWrite * LeadInSectorBytes];
        p.Report(new BurnProgress(BurnPhase.LeadIn, 0));
        for (var done = 0; done < total;)
        {
            var n = Math.Min(perWrite, total - done);
            for (var i = 0; i < n; i++)
            {
                leadIn.AsSpan((done + i) % cycle * LeadInSectorBytes, LeadInSectorBytes)
                      .CopyTo(buf.AsSpan(i * LeadInSectorBytes));
            }

            s.Write(start + done, n, buf.AsSpan(0, n * LeadInSectorBytes));
            done += n;
            p.Report(new BurnProgress(BurnPhase.LeadIn, (double)done / total));
        }
    }

    private static void WriteProgram(Session s, IPcmImage image, long leadOut, IProgress<BurnProgress> p)
    {
        var total = leadOut + 150;
        var perWrite = Math.Max(1, s.Device.Transport.MaxTransferBytes / SectorBytes);
        var buf = new byte[perWrite * SectorBytes];
        long done = 0;
        var lastReported = -1.0;
        p.Report(new BurnProgress(BurnPhase.Program, 0));

        // The pregap (−150..−1) is written separately so that the program area starts with its own WRITE at LBA 0.
        foreach (var (from, to) in new[] { (-150L, 0L), (0L, leadOut) })
        {
            for (var lba = from; lba < to;)
            {
                var n = (int)Math.Min(perWrite, to - lba);
                var bytes = n * SectorBytes;
                var chunk = buf.AsSpan(0, bytes);
                var read = image.Read((lba + 150) * DiscLayoutBuilder.FramesPerSector, chunk);
                chunk[Math.Max(0, read)..].Clear();

                s.Write((int)lba, n, chunk);
                lba += n;
                done += n;

                var fraction = (double)done / total;
                if (fraction - lastReported >= 0.001 || done == total)
                {
                    p.Report(new BurnProgress(BurnPhase.Program, fraction));
                    lastReported = fraction;
                }
            }
        }
    }

    /// <summary>Per-burn write state: cancellation, buffer pacing and "long write in progress" retries.</summary>
    private sealed class Session(MmcDevice device, Action<TimeSpan> delay, CancellationToken ct)
    {
        private int _writes;

        public MmcDevice Device { get; } = device;

        /// <summary>True once the first WRITE has been issued.</summary>
        public bool Started { get; private set; }

        public void Write(int lba, int sectors, ReadOnlySpan<byte> data)
        {
            ct.ThrowIfCancellationRequested();
            Started = true;
            if (_writes > 0 && _writes % BufferPollEveryWrites == 0)
            {
                Pace();
            }

            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    Device.Write10(lba, sectors, data);
                    break;
                }
                catch (OpticalException ex) when (ex.Sense is { Key: 2, Asc: 0x04, Ascq: 0x08 } && attempt < MaxNotReadyRetries)
                {
                    // NOT READY, LONG WRITE IN PROGRESS: the drive buffer is full; retry the same WRITE.
                    ct.ThrowIfCancellationRequested();
                    delay(PollDelay);
                }
            }

            _writes++;
        }

        // READ BUFFER CAPACITY: wait while less than 20 % of the drive buffer is free.
        private void Pace()
        {
            for (var i = 0; i < MaxBufferWaits; i++)
            {
                ct.ThrowIfCancellationRequested();
                var cap = Device.ReadBufferCapacity();
                if (cap.Length <= 0 || cap.Blank >= cap.Length * MinFreeBufferFraction)
                {
                    return;
                }

                delay(PollDelay);
            }
        }
    }
}
