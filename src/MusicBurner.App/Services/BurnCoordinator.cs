using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;
using MusicBurner.Optical;
using MusicBurner.Optical.Burn;
using MusicBurner.Optical.Verify;

namespace MusicBurner.App.Services;

/// <summary>What a <see cref="LcdUpdate"/> shows.</summary>
public enum LcdUpdateKind
{
    /// <summary>Building the temporary image: <c>PREPARING nn%</c>.</summary>
    Preparing,

    /// <summary>Quick-erasing a CD-RW.</summary>
    Erasing,

    /// <summary><c>REC nn% · 16x</c>.</summary>
    Rec,

    /// <summary><c>VERIFY nn%</c>.</summary>
    Verify,

    /// <summary><c>VERIFY OK</c> / <c>VERIFY ERR n</c>.</summary>
    VerifyResult,

    /// <summary><c>INSERT DISC n/N</c> between copies.</summary>
    InsertDisc,

    /// <summary><c>CLOSE THE TRAY</c> (reload before verifying).</summary>
    CloseTray,

    /// <summary><c>REMOVE AND REINSERT THE DISC TO CHECK THE SIMULATION</c>.</summary>
    ReloadForSimulationCheck,

    /// <summary>Copy <c>n</c> of <c>N</c> starts (<c>COPY n/N</c> on the LCD).</summary>
    Copy,
}

/// <summary>LCD state pushed by <see cref="BurnCoordinator"/> while it runs (spec §6.2).</summary>
public sealed record LcdUpdate(LcdUpdateKind Kind, double Fraction = 0, int SpeedX = 0, int N = 0, int Total = 0,
                               int Errors = 0, bool CdTextNotVerifiable = false, bool Sampled = false)
{
    /// <summary>Shows this update on <paramref name="lcd"/>.</summary>
    public void ApplyTo(LcdViewModel lcd)
    {
        ArgumentNullException.ThrowIfNull(lcd);
        switch (Kind)
        {
            case LcdUpdateKind.Preparing: lcd.ShowPreparing(Fraction); break;
            case LcdUpdateKind.Erasing: lcd.ShowErasing(); break;
            case LcdUpdateKind.Rec: lcd.ShowRec(Fraction, SpeedX); break;
            case LcdUpdateKind.Verify: lcd.ShowVerify(Fraction); break;
            case LcdUpdateKind.VerifyResult: lcd.ShowVerifyResult(Errors, CdTextNotVerifiable, Sampled); break;
            case LcdUpdateKind.InsertDisc: lcd.ShowInsertDisc(N, Total); break;
            case LcdUpdateKind.CloseTray: lcd.ShowCloseTray(); break;
            case LcdUpdateKind.ReloadForSimulationCheck: lcd.ShowReloadForSimulationCheck(); break;
            case LcdUpdateKind.Copy: lcd.ShowCopy(N, Total); break;
        }
    }
}

/// <summary>Overall result of a REC run.</summary>
public enum BurnResult
{
    /// <summary>Every copy was written (verification results are in <see cref="BurnOutcome.Reports"/>).</summary>
    Success,

    /// <summary>Nothing was written: a check failed before touching the disc.</summary>
    Blocked,

    /// <summary>The user cancelled or declined a confirmation.</summary>
    Cancelled,

    /// <summary>The image, erase or burn failed.</summary>
    Failed,
}

/// <summary>Result of <see cref="BurnCoordinator.RunAsync"/>. <see cref="Code"/> keys the localized message (<see cref="BurnMessages"/>).</summary>
public sealed record BurnOutcome(BurnResult Result, string? Code = null, string? Detail = null)
{
    /// <summary>One verification report per verified copy.</summary>
    public IReadOnlyList<VerifyReport> Reports { get; init; } = [];

    /// <summary>Warning codes (e.g. <c>UnlockFailed</c>): the burn succeeded but something deserves a note.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Copies completely written.</summary>
    public int CopiesDone { get; init; }

    /// <summary>One entry per copy that was started (written or not), with its verification (burn report).</summary>
    public IReadOnlyList<CopyResult> Copies { get; init; } = [];

    /// <summary>The run was a simulation (Test Write) and the disc stayed blank (checked after reloading it).</summary>
    public bool Simulated { get; init; }

    /// <summary>
    /// The drive ignored the simulation and burned the disc for real (<c>TestWriteNotHonored</c>): the user must not
    /// miss it. The disc was verified like a real burn.
    /// </summary>
    public bool BurnedDespiteSimulation => Code == "TestWriteNotHonored";

    /// <summary>True when every verification report is OK (or nothing was verified).</summary>
    public bool VerifyOk => Reports.All(r => r.Ok);
}

/// <summary>
/// Copy <paramref name="Number"/> of <paramref name="Total"/> of a REC run: whether it was completely written, its
/// verification report, and the warning of a verification that could not finish (<c>VerifyFailed:...</c>,
/// <c>VerifyNoToc</c>).
/// </summary>
public sealed record CopyResult(int Number, int Total, bool Written, VerifyReport? Report = null, string? VerifyWarning = null);

/// <summary>Questions the coordinator asks the user while it runs (always called on the caller's context).</summary>
public interface IBurnPrompts
{
    /// <summary>The CD-RW has data: erase it (quick blank) and burn? With <paramref name="simulation"/> the text must say
    /// that the erase is real even though the burn is simulated.</summary>
    Task<bool> ConfirmEraseAsync(bool simulation, CancellationToken ct);

    /// <summary>The drive/disc cannot write CD-Text: burn without it?</summary>
    Task<bool> ConfirmBurnWithoutCdTextAsync(CancellationToken ct);

    /// <summary>First simulation on a drive not yet confirmed: some drives ignore it and burn for real. Continue? (default No)</summary>
    Task<bool> ConfirmFirstSimulationAsync(CancellationToken ct);

    /// <summary>
    /// Copy <paramref name="copy"/> of <paramref name="copies"/> failed its verification (a failed
    /// <paramref name="report"/>, or a verification that could not finish: <paramref name="warning"/> code such as
    /// <c>VerifyFailed:...</c> / <c>VerifyNoToc</c>). Asked right away, only when more copies remain. True = go on with
    /// the next copy (default), false = stop the run (<c>StoppedAfterVerifyError</c>).
    /// </summary>
    Task<bool> ContinueAfterVerifyErrorAsync(VerifyReport? report, string? warning, int copy, int copies, CancellationToken ct);
}

/// <summary>
/// REC orchestration (spec §6.2, §8, §9.3, §9.5): validate, check the temp free space, build the image, erase if
/// needed, burn, refresh and verify, repeat for every copy, and always dispose the image. Blocking drive and decoder
/// work runs on worker threads (the transport marshals to its <c>DriveWorker</c>); the UI only receives
/// <see cref="LcdUpdate"/>s through its <see cref="IProgress{T}"/>, and prompts and settings writes are marshalled to
/// the caller's context. The medium is read again at the press of REC: the window's medium can be stale.
/// </summary>
public sealed class BurnCoordinator
{
    /// <summary>LCD weight of the lead-in phase.</summary>
    public const double LeadInWeight = 0.05;

    /// <summary>LCD weight of the program area.</summary>
    public const double ProgramWeight = 0.90;

    private readonly DriveMediaSource _media;
    private readonly IDiscBurner _burner;
    private readonly IDiscEraser _eraser;
    private readonly IDiscVerifier _verifier;
    private readonly IPcmImageFactory _images;
    private readonly IDiscHandling _handling;
    private readonly DriveFlags _flags;
    private readonly DriveMonitor? _monitor;

    /// <summary>Creates the coordinator.</summary>
    public BurnCoordinator(DriveMediaSource media, IDiscBurner burner, IDiscEraser eraser, IDiscVerifier verifier,
                           IPcmImageFactory images, IDiscHandling handling, DriveFlags flags,
                           DriveMonitor? monitor = null)
    {
        _media = media;
        _burner = burner;
        _eraser = eraser;
        _verifier = verifier;
        _images = images;
        _handling = handling;
        _flags = flags;
        _monitor = monitor;
    }

    /// <summary>File existence check (tests replace it).</summary>
    public Func<string, bool> FileExists { get; init; } = File.Exists;

    /// <summary>Wait between medium polls while waiting for a disc.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    /// <summary>Period of the medium polls while waiting for a disc.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// After a simulation and an acknowledged eject: how long the drive may take to report the disc as absent before
    /// the user is asked again (a drive may acknowledge START STOP without unloading).
    /// </summary>
    public TimeSpan UnloadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Overall REC fraction of a burner report: lead-in 5 %, program 90 %, finalizing 5 %.</summary>
    public static double RecFraction(BurnProgress p)
    {
        ArgumentNullException.ThrowIfNull(p);
        var f = Math.Clamp(p.Fraction, 0, 1);
        return p.Phase switch
        {
            BurnPhase.Preparing => 0,
            BurnPhase.LeadIn => LeadInWeight * f,
            BurnPhase.Program => LeadInWeight + ProgramWeight * f,
            BurnPhase.Finalizing => LeadInWeight + ProgramWeight + (1 - LeadInWeight - ProgramWeight) * f,
            _ => 1,
        };
    }

    /// <summary>Runs REC for <paramref name="p"/> with the burn options of <paramref name="s"/>.</summary>
    /// <param name="p">Project; its <see cref="BurnProject.InitialSilenceSectors"/> is used as is.</param>
    /// <param name="s">Settings: drive choice, test write, copies, verify, ReplayGain, CD-Text options.</param>
    /// <param name="ui">LCD updates (create the <see cref="Progress{T}"/> on the UI thread).</param>
    /// <param name="ct">Cancels the run; a CD-R cancelled while writing is unusable.</param>
    /// <param name="prompts">Confirmations, called on the caller's context; without them every question is declined.</param>
    /// <param name="speedX">Write speed picked in the action bar; defaults to <see cref="AppSettings.SpeedX"/>.</param>
    public async Task<BurnOutcome> RunAsync(BurnProject p, AppSettings s, IProgress<LcdUpdate> ui, CancellationToken ct,
                                            IBurnPrompts? prompts = null, int? speedX = null)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(ui);

        var context = SynchronizationContext.Current;
        var drive = _media.Select(s);
        if (drive is null) return Blocked("NoDrive");

        // The drive belongs to this run: no medium polls (MODE SELECT) while it erases, writes or verifies.
        using var suspended = _monitor is null ? null : await _monitor.SuspendAsync().ConfigureAwait(false);
        var run = new Run(this, p, s, drive, ui, prompts, speedX ?? s.SpeedX, context, ct);
        try
        {
            return await run.ExecuteAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new BurnOutcome(BurnResult.Cancelled)
            {
                CopiesDone = run.CopiesDone, Reports = run.Reports, Warnings = run.Warnings, Copies = run.Copies,
            };
        }
    }

    private static BurnOutcome Blocked(string code, string? detail = null) => new(BurnResult.Blocked, code, detail);

    /// <summary>Null when <paramref name="m"/> is a blank CD that holds <paramref name="layout"/>, else the blocking code.</summary>
    private static string? CheckBlank(MediaInfo? m, DiscLayout layout)
    {
        if (m is null || m.Kind == MediaKind.None) return "NoDisc";
        if (!LcdViewModel.IsUsableBlank(m)) return "DiscNotUsable";
        return CheckCapacity(m, layout);
    }

    /// <summary>Null when the capacity of <paramref name="m"/> is known and holds <paramref name="layout"/>.</summary>
    private static string? CheckCapacity(MediaInfo m, DiscLayout layout)
    {
        if (m.LastLeadOutLba <= 0) return "CapacityUnknown";
        return layout.LeadOutLba > m.LastLeadOutLba ? "OverCapacity" : null;
    }

    /// <summary>
    /// Null when a used CD-RW can be erased for <paramref name="layout"/>: everything that can be checked before the
    /// erase is checked first (capacity from the ATIP, Test Write support), so a disc is never erased for a burn that
    /// is then refused.
    /// </summary>
    private static string? CheckBeforeErase(MediaInfo m, DiscLayout layout, bool testWrite) =>
        CheckCapacity(m, layout) ?? (testWrite && !m.TestWriteCapable ? "TestWriteUnsupported" : null);

    private static bool NeedsErase(MediaInfo m) => LcdViewModel.IsErasableRw(m);

    /// <summary>Result of one burn attempt.</summary>
    private enum BurnStep
    {
        Written,
        Failed,
    }

    /// <summary>State of the disc after a simulation, read once it has been reloaded.</summary>
    private enum SimulationCheck
    {
        /// <summary>Not a simulation.</summary>
        NotApplicable,

        /// <summary>Blank after the reload: the drive honoured Test Write.</summary>
        Blank,

        /// <summary>Written after the reload: the drive ignored Test Write (<c>TestWriteNotHonored</c>).</summary>
        Written,

        /// <summary>The reloaded disc could not be read as a CD: no verdict.</summary>
        Unchecked,

        /// <summary>The reloaded disc is not the simulated one (ATIP / capacity differ): no verdict.</summary>
        OtherDisc,
    }

    /// <summary>One REC run (keeps the state shared by its steps).</summary>
    private sealed class Run(BurnCoordinator c, BurnProject p, AppSettings s, DriveId drive, IProgress<LcdUpdate> ui,
                             IBurnPrompts? prompts, int speedX, SynchronizationContext? context, CancellationToken ct)
    {
        private readonly List<VerifyReport> _reports = [];
        private readonly List<string> _warnings = [];
        private readonly List<CopyResult> _copies = [];
        private CdTextBlock? _cdText;
        private bool _cdTextResolved;
        private BurnOutcome? _failure;
        private readonly bool _testWrite = s.TestWrite;
        private readonly VerifyMode _verifyMode = s.VerifyMode;

        public int CopiesDone { get; private set; }

        public IReadOnlyList<VerifyReport> Reports => _reports;

        public IReadOnlyList<string> Warnings => _warnings;

        public IReadOnlyList<CopyResult> Copies => _copies.ToList();

        /// <summary>Updates the entry of the copy in progress (the last one started).</summary>
        private void UpdateCopy(Func<CopyResult, CopyResult> change)
        {
            if (_copies.Count > 0) _copies[^1] = change(_copies[^1]);
        }

        private BurnOutcome Outcome(BurnResult r, string? code = null, string? detail = null) =>
            new(r, code, detail)
            {
                Reports = _reports.ToList(),
                Warnings = _warnings.ToList(),
                CopiesDone = CopiesDone,
                Copies = _copies.ToList(),
                Simulated = _testWrite && code is not ("TestWriteNotHonored" or "SimulationUnchecked" or "SimulationOtherDisc"),
            };

        public async Task<BurnOutcome> ExecuteAsync()
        {
            // 1. Validate, against the medium read now (Review Focus 2).
            var media = await Task.Run(() => c._media.Query(drive), ct).ConfigureAwait(false);
            if (media is null || media.Kind == MediaKind.None) return Blocked("NoDisc");
            if (p.Tracks.Count == 0) return Blocked("NoTracks");

            var missing = p.Tracks.Where(t => t.IsMissing || !c.FileExists(t.SourcePath)).ToList();
            if (missing.Count > 0)
            {
                foreach (var t in missing) t.IsMissing = true;
                return Blocked("MissingFiles", string.Join(", ", missing.Select(t => Path.GetFileName(t.SourcePath))));
            }

            var layout = DiscLayoutBuilder.Build(p);
            foreach (var issue in LayoutValidation.Validate(layout, long.MaxValue))
            {
                return Blocked(issue.Kind.ToString(), issue.Track?.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            var cdOptions = new CdTextOptions(s.CdTextLanguage, s.AsciiOnly, s.CdTextCompat);
            if (CdTextUsage.Percent(p, cdOptions) > 100) return Blocked("CdTextOver");
            var block = CdTextEncoder.Encode(p, cdOptions);
            _cdText = block.Packs.IsEmpty ? null : block;

            if (_testWrite)
            {
                if (!c._flags.TestWriteAvailable(drive)) return Blocked("TestWriteUnsupported");

                // Some drives ignore Test Write and burn for real: warn before the first simulation on this drive.
                if (!c._flags.TestWriteConfirmed(drive) && !await Ask(x => x.ConfirmFirstSimulationAsync(ct)).ConfigureAwait(false))
                {
                    return Outcome(BurnResult.Cancelled, "SimulationDeclined");
                }
            }

            var erase = NeedsErase(media);
            if ((erase ? CheckBeforeErase(media, layout, _testWrite) : CheckBlank(media, layout)) is { } code)
            {
                return Blocked(code);
            }

            if (erase && !await Ask(x => x.ConfirmEraseAsync(_testWrite, ct)).ConfigureAwait(false))
            {
                return Outcome(BurnResult.Cancelled, "EraseDeclined");
            }

            if (!erase && await ResolveCapabilities(media).ConfigureAwait(false) is { } refused) return refused;

            // 2. Free space for the image (Review Focus 5): nothing is built or written without room.
            var required = c._images.RequiredBytes(layout);
            if (c._images.AvailableBytes() is { } available && available < required)
            {
                return Blocked("InsufficientTempSpace", FreeSpaceDetail(required, available));
            }

            // 3. Image.
            ui.Report(new LcdUpdate(LcdUpdateKind.Preparing));
            IDisposablePcmImage image;
            try
            {
                var progress = new Forward<double>(f => ui.Report(new LcdUpdate(LcdUpdateKind.Preparing, f)));
                image = await Task.Run(() => c._images.Build(p, layout, new PipelineOptions(s.ReplayGain), progress, ct), ct)
                                  .ConfigureAwait(false);
            }
            catch (UnsupportedAudioException ex)
            {
                return Outcome(BurnResult.Failed, "Audio" + ex.Reason, Path.GetFileName(ex.Path));
            }
            catch (InsufficientDiskSpaceException ex)
            {
                return Blocked("InsufficientTempSpace", FreeSpaceDetail(ex.RequiredBytes, ex.AvailableBytes));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MusicBurner.Audio.Native.AudioBackendException)
            {
                return Outcome(BurnResult.Failed, "ImageFailed", ex.Message);
            }

            // 8. The image is always disposed (deleted), whatever happens below (Review Focus 3).
            using (image)
            {
                var copies = _testWrite ? 1 : Math.Max(1, s.Copies);
                for (var copy = 1; copy <= copies; copy++)
                {
                    ui.Report(new LcdUpdate(LcdUpdateKind.Copy, N: copy, Total: copies));
                    _copies.Add(new CopyResult(copy, copies, Written: false));
                    if (copy > 1)
                    {
                        // 7. Next copy: eject, then wait for a blank disc.
                        await Task.Run(() => Eject(), ct).ConfigureAwait(false);
                        media = await WaitForDiscAsync(layout, copy, copies).ConfigureAwait(false);
                        erase = NeedsErase(media);
                        if (erase && !await Ask(x => x.ConfirmEraseAsync(_testWrite, ct)).ConfigureAwait(false))
                        {
                            return Outcome(BurnResult.Cancelled, "EraseDeclined");
                        }
                    }

                    // 4. Erase (real even in a simulation).
                    if (erase)
                    {
                        ui.Report(new LcdUpdate(LcdUpdateKind.Erasing));
                        if (await Task.Run(() => DoErase(), ct).ConfigureAwait(false) is { } failed) return failed;
                        media = await Task.Run(() => c._media.Query(drive), ct).ConfigureAwait(false);
                        if (CheckBlank(media, layout) is { } afterErase) return Outcome(BurnResult.Failed, afterErase);
                        if (await ResolveCapabilities(media!).ConfigureAwait(false) is { } refusedAfterErase) return refusedAfterErase;
                    }

                    // 5. Burn.
                    var step = await Task.Run(() => Burn(layout, image, media!), ct).ConfigureAwait(false);
                    if (step == BurnStep.Failed) return _failure!;

                    // A simulation is judged only after a reload: right after it the drive may report a phantom
                    // closed disc (GU90N) that is blank again once ejected and reinserted.
                    var simulation = _testWrite ? await CheckSimulationAsync(media!).ConfigureAwait(false) : SimulationCheck.NotApplicable;
                    if (simulation == SimulationCheck.Written)
                    {
                        // The drive burned the disc for real: remember it for this drive, then verify it like a real burn.
                        await OnContext(() =>
                        {
                            c._flags.MarkTestWriteNotHonored(drive);
                            return Task.FromResult(true);
                        }, cancellable: false).ConfigureAwait(false);
                        CopiesDone++;
                        UpdateCopy(x => x with { Written = true });
                        try
                        {
                            await VerifyAsync(layout, image).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            // Cancelling the verification must not hide that the disc was burned for real.
                            _warnings.Add("VerifyCancelled");
                        }

                        return Outcome(BurnResult.Failed, "TestWriteNotHonored");
                    }

                    CopiesDone++;
                    UpdateCopy(x => x with { Written = true });
                    if (simulation is SimulationCheck.Unchecked or SimulationCheck.OtherDisc)
                    {
                        // The reloaded disc could not be read, or is another disc: neither confirm nor flag the drive,
                        // and never claim that the disc stayed blank.
                        return Outcome(BurnResult.Failed,
                                       simulation == SimulationCheck.OtherDisc ? "SimulationOtherDisc" : "SimulationUnchecked");
                    }

                    if (simulation == SimulationCheck.Blank)
                    {
                        // The reloaded disc is blank: this drive honours the simulation.
                        await OnContext(() =>
                        {
                            c._flags.MarkTestWriteConfirmed(drive);
                            return Task.FromResult(true);
                        }, cancellable: false).ConfigureAwait(false);
                        continue;
                    }

                    // 6. Refresh and verify.
                    if (!s.Verify) continue;
                    var (report, warning) = await VerifyAsync(layout, image).ConfigureAwait(false);
                    if (copy < copies && (report is { Ok: false } || warning is not null))
                    {
                        // A failed copy is reported at once, before the next disc: the user decides whether to go on.
                        if (report is null)
                        {
                            // The verification could not finish: the LCD says so (VERIFY ERR) while the question is open.
                            ui.Report(new LcdUpdate(LcdUpdateKind.VerifyResult, 1, Errors: 1));
                        }

                        if (!await AskContinue(report, warning, copy, copies).ConfigureAwait(false))
                        {
                            await EjectWhenDoneAsync().ConfigureAwait(false);
                            return Outcome(BurnResult.Cancelled, "StoppedAfterVerifyError",
                                           copy.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        }
                    }
                }
            }

            await EjectWhenDoneAsync().ConfigureAwait(false);
            return Outcome(BurnResult.Success);
        }

        /// <summary>
        /// "Eject CD when done" (best effort, after the verification of the last copy). A simulation keeps its own
        /// reload flow: the disc was already ejected and reinserted to check it.
        /// </summary>
        private async Task EjectWhenDoneAsync()
        {
            if (s.EjectWhenDone && !_testWrite) await Task.Run(() => Eject(), CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>Asks whether to go on after a failed verification; no prompts means "continue" (unattended run).</summary>
        private Task<bool> AskContinue(VerifyReport? report, string? warning, int copy, int copies) =>
            prompts is null
                ? Task.FromResult(true)
                : OnContext(() => prompts.ContinueAfterVerifyErrorAsync(report, warning, copy, copies, ct));

        private BurnOutcome Blocked(string code, string? detail = null) => Outcome(BurnResult.Blocked, code, detail);

        private static string FreeSpaceDetail(long required, long available) =>
            string.Create(System.Globalization.CultureInfo.InvariantCulture,
                          $"{required / (1024.0 * 1024):0} MB / {available / (1024.0 * 1024):0} MB");

        /// <summary>Asks on the caller's context; no prompts means "no".</summary>
        private Task<bool> Ask(Func<IBurnPrompts, Task<bool>> question) =>
            prompts is null ? Task.FromResult(false) : OnContext(() => question(prompts));

        /// <summary>Runs <paramref name="f"/> on the caller's (UI) context and awaits its result from any thread.</summary>
        /// <param name="cancellable">False for state that must be recorded even after a cancel (drive flags).</param>
        private Task<T> OnContext<T>(Func<Task<T>> f, bool cancellable = true)
        {
            var token = cancellable ? ct : CancellationToken.None;
            if (context is null || SynchronizationContext.Current == context) return f();
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            // Cancelling the run completes the wait at once, even if a prompt is still open.
            var registration = token.Register(() => tcs.TrySetCanceled(token));
            context.Post(async _ =>
            {
                try
                {
                    if (token.IsCancellationRequested)
                    {
                        tcs.TrySetCanceled(token);
                        return;
                    }

                    tcs.TrySetResult(await f().ConfigureAwait(true));
                }
                catch (OperationCanceledException)
                {
                    tcs.TrySetCanceled(token);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
                finally
                {
                    registration.Dispose();
                }
            }, null);
            return tcs.Task;
        }

        /// <summary>CD-Text and Test Write against the (blank) medium; asked once per run.</summary>
        private async Task<BurnOutcome?> ResolveCapabilities(MediaInfo media)
        {
            if (_testWrite && !media.TestWriteCapable) return Blocked("TestWriteUnsupported");
            if (_cdTextResolved) return null;
            _cdTextResolved = true;
            if (_cdText is not null && !media.CdTextCapable)
            {
                if (!await Ask(x => x.ConfirmBurnWithoutCdTextAsync(ct)).ConfigureAwait(false))
                {
                    return Outcome(BurnResult.Cancelled, "CdTextDeclined");
                }

                _cdText = null;
            }

            return null;
        }

        /// <summary>Opens the tray; false when the drive refused (the user can still take the disc out by hand).</summary>
        private bool Eject()
        {
            try
            {
                using var t = c._media.Drives.Open(drive);
                c._handling.Eject(t);
                return true;
            }
            catch (OpticalException ex)
            {
                // The user can still swap the disc by hand.
                System.Diagnostics.Trace.TraceWarning($"Eject failed: {ex.Message}");
                return false;
            }
        }

        private BurnOutcome? DoErase()
        {
            try
            {
                using var t = c._media.Drives.Open(drive);
                c._eraser.QuickErase(t, ct);
                return null;
            }
            catch (BurnException ex)
            {
                return Outcome(BurnResult.Failed, ex.Code, Detail(ex));
            }
            catch (OpticalException ex)
            {
                return Outcome(BurnResult.Failed, "EraseFailed", ex.Message);
            }
        }

        private BurnStep Fail(string code, string? detail)
        {
            _failure = Outcome(BurnResult.Failed, code, detail);
            return BurnStep.Failed;
        }

        private BurnStep Burn(DiscLayout layout, IDisposablePcmImage image, MediaInfo media)
        {
            GuardedTransport t;
            try
            {
                t = new GuardedTransport(c._media.Drives.Open(drive));
            }
            catch (OpticalException ex)
            {
                return Fail("DriveError", ex.Message);
            }

            using (t)
            {
                var last = -1;
                var progress = new Forward<BurnProgress>(bp =>
                {
                    var f = RecFraction(bp);
                    var pct = (int)Math.Floor(f * 100);
                    if (pct == last) return;
                    last = pct;
                    ui.Report(new LcdUpdate(LcdUpdateKind.Rec, f, speedX));
                });
                var options = new BurnOptions(speedX, _testWrite, media.BufeCapable);
                ui.Report(new LcdUpdate(LcdUpdateKind.Rec, 0, speedX));
                try
                {
                    // A simulation returns normally; whether the disc stayed blank is checked after a reload.
                    c._burner.Burn(t, layout, image, _cdText, options, progress, ct);
                }
                catch (BurnException ex) when (ex.Code == "DriveError" && t.OnlyUnlockFailedAfterClose)
                {
                    // The disc was closed; only PREVENT ALLOW MEDIUM REMOVAL failed afterwards: a warning, not a failure.
                    _warnings.Add("UnlockFailed");
                }
                catch (BurnException ex)
                {
                    return Fail(ex.Code, Detail(ex));
                }
                catch (OpticalException ex)
                {
                    return Fail("DriveError", ex.Message);
                }

                if (t.ReleaseFailure is not null && !_warnings.Contains("UnlockFailed")) _warnings.Add("UnlockFailed");
                ui.Report(new LcdUpdate(LcdUpdateKind.Rec, 1, speedX));
                return BurnStep.Written;
            }
        }

        /// <summary>
        /// After a simulation: eject, ask the user to take the disc out and put it back, wait for it, then read its
        /// state (READ DISC INFORMATION through the medium query). Only then is the drive judged: the state right after
        /// a simulation can be a phantom closed disc that is blank again after the reload (GU90N).
        /// </summary>
        private async Task<SimulationCheck> CheckSimulationAsync(MediaInfo before)
        {
            // The disc must be SEEN absent (the drive reports no medium) before the reinserted one is judged: only an
            // unload clears the phantom state. A drive that acknowledged the eject but kept the disc is asked again
            // after UnloadTimeout; with a failed eject the user takes the disc out by hand (no time limit).
            while (true)
            {
                var ejected = await Task.Run(() => Eject(), ct).ConfigureAwait(false);
                ui.Report(new LcdUpdate(LcdUpdateKind.ReloadForSimulationCheck));
                if (await WaitForNoMediumAsync(ejected ? c.UnloadTimeout : null).ConfigureAwait(false)) break;
            }

            var m = await WaitForMediumAsync().ConfigureAwait(false);
            // A closed audio disc reported with the CD-ROM profile (finalized CD-R on the GU90N) is a written disc.
            if (m.Kind is not (MediaKind.CdR or MediaKind.CdRw or MediaKind.CdRom)) return SimulationCheck.Unchecked;
            if (!SameDisc(before, m)) return SimulationCheck.OtherDisc;
            return m.State switch
            {
                MediaState.Blank => SimulationCheck.Blank,
                MediaState.Appendable or MediaState.Closed => SimulationCheck.Written,
                _ => SimulationCheck.Unchecked,
            };
        }

        /// <summary>
        /// Same disc as before the simulation, as far as the ATIP / disc information tell (kind, lead-in start, last
        /// possible lead-out start). Values a disc does not report (0: e.g. a closed disc without readable ATIP) are
        /// not compared, so an unknown value never hides a disc burned for real. A CD-ROM profile after the reload
        /// matches a CD-R/RW before it: a finalized CD-R may be reported as CD-ROM (no ATIP, lead-in/out unknown).
        /// </summary>
        private static bool SameDisc(MediaInfo before, MediaInfo after) =>
            (before.Kind == after.Kind || after.Kind == MediaKind.CdRom)
            && Same(before.LeadInStartLba, after.LeadInStartLba)
            && Same(before.LastLeadOutLba, after.LastLeadOutLba);

        private static bool Same(long a, long b) => a == 0 || b == 0 || a == b;

        /// <summary>
        /// Refresh and verify one written disc. Any failure here (drive, image file, decoder backend) is a
        /// <c>VerifyFailed</c> warning: the burn itself succeeded and keeps its copies and earlier reports. A disc lost
        /// during the verification (ejected right after the burn, or changed) is asked for again and verified once more.
        /// Returns the report added to the run, or the warning code added instead.
        /// </summary>
        private async Task<(VerifyReport? Report, string? Warning)> VerifyAsync(DiscLayout layout, IDisposablePcmImage image)
        {
            ui.Report(new LcdUpdate(LcdUpdateKind.Verify));
            try
            {
                using var t = await Task.Run(() => c._media.Drives.Open(drive), ct).ConfigureAwait(false);
                for (var attempt = 0; ; attempt++)
                {
                    if (!await RefreshAsync(t).ConfigureAwait(false))
                    {
                        _warnings.Add("VerifyNoToc");
                        UpdateCopy(x => x with { VerifyWarning = "VerifyNoToc" });
                        return (null, "VerifyNoToc");
                    }

                    var last = -1;
                    var progress = new Forward<BurnProgress>(bp =>
                    {
                        var pct = (int)Math.Floor(Math.Clamp(bp.Fraction, 0, 1) * 100);
                        if (bp.Phase != BurnPhase.Verifying || pct == last) return;
                        last = pct;
                        ui.Report(new LcdUpdate(LcdUpdateKind.Verify, bp.Fraction));
                    });
                    VerifyReport report;
                    try
                    {
                        report = await Task.Run(() => c._verifier.Verify(t, layout, image, _cdText, progress, _verifyMode, ct), ct)
                                           .ConfigureAwait(false);
                    }
                    catch (MediumLostException) when (attempt == 0)
                    {
                        // NoMedium / MediumChanged: ask for the disc, then verify once more.
                        await ReloadAsync(t).ConfigureAwait(false);
                        continue;
                    }

                    _reports.Add(report);
                    UpdateCopy(x => x with { Report = report });
                    ui.Report(new LcdUpdate(LcdUpdateKind.VerifyResult, 1, Errors: ErrorCount(report),
                                            CdTextNotVerifiable: report.CdText == CdTextVerify.NotVerifiable,
                                            Sampled: report.Sampled));
                    return (report, null);
                }
            }
            catch (Exception ex) when (ex is OpticalException or IOException or UnauthorizedAccessException
                                           or MusicBurner.Audio.Native.AudioBackendException)
            {
                var warning = "VerifyFailed:" + ex.Message;
                _warnings.Add(warning);
                UpdateCopy(x => x with { VerifyWarning = warning });
                return (null, warning);
            }
        }

        /// <summary>Waits (polling) for a blank disc that holds the layout, or a CD-RW to erase.</summary>
        private async Task<MediaInfo> WaitForDiscAsync(DiscLayout layout, int copy, int copies)
        {
            ui.Report(new LcdUpdate(LcdUpdateKind.InsertDisc, N: copy, Total: copies));
            while (true)
            {
                await c.Delay(c.PollInterval, ct).ConfigureAwait(false);
                var m = await Task.Run(() => c._media.Query(drive), ct).ConfigureAwait(false);
                if (m is null || m.Kind == MediaKind.None) continue;
                if (NeedsErase(m) ? CheckBeforeErase(m, layout, _testWrite) is null : CheckBlank(m, layout) is null) return m;
            }
        }

        /// <summary>
        /// Waits for a TOC (<see cref="IDiscHandling.Refresh"/>); when the drive does not show one (still blank, or no
        /// disc at all), ejects, asks to close the tray and tries once more. False when there is still no TOC.
        /// </summary>
        private async Task<bool> RefreshAsync(IMmcTransport t)
        {
            if (await Task.Run(() => c._handling.Refresh(t, ct), ct).ConfigureAwait(false) == RefreshResult.TocReady)
            {
                return true;
            }

            await ReloadAsync(t).ConfigureAwait(false);
            return await Task.Run(() => c._handling.Refresh(t, ct), ct).ConfigureAwait(false) == RefreshResult.TocReady;
        }

        /// <summary>Ejects (best effort), shows <c>CLOSE THE TRAY</c> and waits until a disc is loaded again.</summary>
        private async Task ReloadAsync(IMmcTransport t)
        {
            await Task.Run(() =>
            {
                try
                {
                    c._handling.Eject(t);
                }
                catch (OpticalException)
                {
                    // Slim/USB drives may need the user to open the tray too.
                }
            }, ct).ConfigureAwait(false);
            ui.Report(new LcdUpdate(LcdUpdateKind.CloseTray));
            await WaitForMediumAsync().ConfigureAwait(false);
            ui.Report(new LcdUpdate(LcdUpdateKind.Verify));
        }

        /// <summary>Waits (polling) until a disc is loaded again; returns its medium.</summary>
        private async Task<MediaInfo> WaitForMediumAsync()
        {
            while (true)
            {
                await c.Delay(c.PollInterval, ct).ConfigureAwait(false);
                var m = await Task.Run(() => c._media.Query(drive), ct).ConfigureAwait(false);
                if (m is not null && m.Kind != MediaKind.None) return m;
            }
        }

        /// <summary>
        /// Polls (first at once) until the drive reports no disc; false when <paramref name="limit"/> passes first
        /// (null: no limit).
        /// </summary>
        private async Task<bool> WaitForNoMediumAsync(TimeSpan? limit)
        {
            var polls = limit is { } l ? (long)Math.Ceiling(l / c.PollInterval) + 1 : long.MaxValue;
            for (long i = 0; i < polls; i++)
            {
                if (i > 0) await c.Delay(c.PollInterval, ct).ConfigureAwait(false);
                var m = await Task.Run(() => c._media.Query(drive), ct).ConfigureAwait(false);
                // Only an explicit "no medium" counts: a failed query (null) proves nothing.
                if (m is { Kind: MediaKind.None }) return true;
            }

            return false;
        }
    }

    /// <summary>Error count shown as <c>VERIFY ERR n</c>: differing sectors, at least 1 when the report failed.</summary>
    public static int ErrorCount(VerifyReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Ok) return 0;
        var n = r.Tracks.Sum(t => t.DifferingSectors);
        return Math.Max(1, n + (r.TocOk ? 0 : 1) + (r.CdText == CdTextVerify.Mismatch ? 1 : 0));
    }

    /// <summary>The drive's own message of a <see cref="BurnException"/> (without the "Code: " prefix).</summary>
    private static string Detail(BurnException ex)
    {
        var prefix = ex.Code + ": ";
        return ex.Message.StartsWith(prefix, StringComparison.Ordinal) ? ex.Message[prefix.Length..] : ex.Message;
    }

    /// <summary>Synchronous <see cref="IProgress{T}"/> (the UI-side progress marshals).</summary>
    private sealed class Forward<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }
}
