using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.ViewModels;
using MusicBurner.App.Views;
using MusicBurner.Core.Metadata;
using MusicBurner.Core.Project;
using MusicBurner.Optical;

namespace MusicBurner.App;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;
    private bool _picking;
    private bool _busy;
    private bool _closeConfirmed;
    private bool _closeWhenIdle;
    private bool _confirmingStop;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.ActionBar.AddRequested -= OnAddRequested;
            _vm.ActionBar.RecRequested -= OnRecRequested;
            _vm.ActionBar.CancelRequested -= OnCancelRequested;
            _vm.ActionBar.ActionFailed -= OnActionFailed;
            if (_vm.Rip is { } oldRip)
            {
                oldRip.ConfirmOverwrite -= OnRipConfirmOverwrite;
                oldRip.PickRelease -= OnRipPickRelease;
                oldRip.PickCoverFile -= OnRipPickCover;
            }
        }

        _vm = DataContext as MainWindowViewModel;
        if (_vm is not null)
        {
            _vm.ActionBar.AddRequested += OnAddRequested;
            _vm.ActionBar.RecRequested += OnRecRequested;
            _vm.ActionBar.CancelRequested += OnCancelRequested;
            _vm.ActionBar.ActionFailed += OnActionFailed;
            if (_vm.Rip is { } rip)
            {
                // The rip's questions are modal dialogs over this window (CD rip design §5.1, §5.3).
                rip.ConfirmOverwrite += OnRipConfirmOverwrite;
                rip.PickRelease += OnRipPickRelease;
                rip.PickCoverFile += OnRipPickCover;
            }
        }

        base.OnDataContextChanged(e);
    }

    private async void OnActionFailed(object? sender, ActionFailedEventArgs e) =>
        await ShowFailureAsync(e.MessageKey, e.Detail);

    /// <summary>
    /// Tells the user that an action failed (message dialog with the cause); the error is also logged. Never throws.
    /// </summary>
    internal async Task ShowFailureAsync(string messageKey, string detail)
    {
        Trace.TraceError($"{messageKey}: {detail}");
        try
        {
            var loc = Localizer.Instance;
            await Dialogs.ShowMessageAsync(this, loc["ErrorTitle"], loc[messageKey], detail);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Error dialog failed: {ex}");
        }
    }

    /// <summary>"+ Add": pick audio files and append them to the table (spec §6.3).</summary>
    private async void OnAddRequested(object? sender, EventArgs e)
    {
        if (_vm?.Tracks is not { } tracks || tracks.IsImporting || tracks.IsLocked || _picking) return;
        _picking = true;
        try
        {
            var paths = await Dialogs.PickAudioFilesAsync(this);
            if (paths.Count == 0) return;
            // Null: another import is running or a burn started; nothing was added.
            var result = await tracks.ImportAsync(paths);
            if (result is not null) await Dialogs.ShowRejectedAsync(this, result);
        }
        catch (Exception ex)
        {
            await ShowFailureAsync("ImportFailed", ex.Message);
        }
        finally
        {
            _picking = false;
        }
    }

    /// <summary>
    /// REC (spec §9.3): the burn runs in the background; the window stays responsive. After the result dialog, a
    /// verified burn left in the drive offers "Listen now?" (design §5.3).
    /// </summary>
    private async void OnRecRequested(object? sender, EventArgs e)
    {
        if (_vm is null || _vm.IsBurning) return;
        try
        {
            var copies = _vm.Settings.Copies;
            var outcome = await _vm.RecAsync(new WindowBurnPrompts(this), o => Dialogs.ShowBurnOutcomeAsync(this, o, copies));
            if (outcome is not null && _vm.ShouldOfferListenNow(outcome))
            {
                var loc = Localizer.Instance;
                if (await Dialogs.ConfirmAsync(this, loc["ListenNowTitle"], loc["ListenNowText"])) await _vm.ListenNowAsync();
            }
        }
        catch (Exception ex)
        {
            await ShowFailureAsync("RecFailed", ex.Message);
        }
    }

    /// <summary>
    /// Stop: always asks first. While burning it warns that a CD-R being written becomes unusable; while verifying it
    /// says the disc is already written and only the check is skipped.
    /// </summary>
    private async void OnCancelRequested(object? sender, EventArgs e)
    {
        if (_vm is null || !_vm.IsBurning || _confirmingStop) return;
        _confirmingStop = true;
        try
        {
            var loc = Localizer.Instance;
            if (await Dialogs.ConfirmAsync(this, loc["CancelConfirmTitle"], loc[_vm.CancelConfirmTextKey])) _vm.CancelBurn();
        }
        finally
        {
            _confirmingStop = false;
        }
    }

    // ---- Rip mode (CD rip design §5) ---------------------------------------------------------------------

    /// <summary>"Replace files?" before a rip that would overwrite files (once per rip); false cancels the rip.</summary>
    private Task<bool> OnRipConfirmOverwrite(IReadOnlyList<string> files)
    {
        const int Shown = 10;
        var loc = Localizer.Instance;
        var names = string.Join(Environment.NewLine, files.Take(Shown).Select(Path.GetFileName));
        if (files.Count > Shown) names += Environment.NewLine + "…";
        return Dialogs.ConfirmAsync(this, loc["RipOverwriteTitle"], loc.Format("RipOverwriteText", files.Count, names));
    }

    /// <summary>The release picker; null is "None (type the names)".</summary>
    private Task<ReleasePick?> OnRipPickRelease(ReleasePickRequest request) => ReleasePickerDialog.PickAsync(this, request);

    /// <summary>Cover image file (JPEG or PNG); null when cancelled.</summary>
    private Task<string?> OnRipPickCover() => Dialogs.PickImageFileAsync(this, Localizer.Instance["RipCoverPickTitle"]);

    /// <summary>Opens Options (footer button or a click on the drive status line, spec §9.1).</summary>
    private async void OnOptions(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || vm.IsDriveInUse) return;
        using var options = vm.CreateOptions();
        options.AppearanceChanged += (_, _) => (Application.Current as App)?.ApplyAppearance(vm.Settings);
        await new OptionsWindow { DataContext = options }.ShowDialog(this);
    }

    // ---- Project file (spec §11.3) ------------------------------------------------------------------------

    private async void OnShortcut(object? sender, KeyEventArgs e)
    {
        // Play mode (design §5.2): Space, Ctrl+Left, Ctrl+Right; never while typing in a text box.
        if (_vm?.PlayShortcut(e.Key, e.KeyModifiers, FocusManager?.GetFocusedElement() is TextBox) is { } play)
        {
            e.Handled = true;
            if (play.CanExecute(null)) play.Execute(null);
            return;
        }

        if (e.KeyModifiers is not (KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift))) return;
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        Func<Task>? action = e.Key switch
        {
            Key.N when !shift => NewAsync,
            Key.O when !shift => OpenAsync,
            Key.S when !shift => () => SaveAsync(saveAs: false),
            Key.S when shift => () => SaveAsync(saveAs: true),
            _ => null,
        };
        if (action is null) return;
        e.Handled = true;
        await Guard(action);
    }

    private async void OnNew(object? sender, RoutedEventArgs e) => await Guard(NewAsync);

    private async void OnOpen(object? sender, RoutedEventArgs e) => await Guard(OpenAsync);

    private async void OnSave(object? sender, RoutedEventArgs e) => await Guard(() => SaveAsync(saveAs: false));

    private async void OnSaveAs(object? sender, RoutedEventArgs e) => await Guard(() => SaveAsync(saveAs: true));

    private async void OnSaveTags(object? sender, RoutedEventArgs e) => await Guard(SaveTagsAsync);

    /// <summary>
    /// Runs one file action at a time, never during a burn; an unexpected error is shown to the user (and logged),
    /// never thrown into the UI loop.
    /// </summary>
    private async Task Guard(Func<Task> action)
    {
        if (_busy || _vm is null || _vm.IsBurning || _vm.IsBusy) return;
        _busy = true;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            await ShowFailureAsync("ProjectActionFailed", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Asks to save unsaved changes; false when the user cancelled (or saving failed).</summary>
    private async Task<bool> ConfirmDiscardAsync()
    {
        if (_vm?.Session is not { IsDirty: true } session) return true;
        var answer = await Dialogs.AskSaveChangesAsync(this, session.DisplayName);
        if (answer is null) return false;
        return answer == false || await SaveAsync(saveAs: false);
    }

    private async Task NewAsync()
    {
        if (_vm?.Session is null || !await ConfirmDiscardAsync()) return;
        await _vm.NewProjectAsync();
    }

    private async Task OpenAsync()
    {
        if (_vm?.Session is null || !await ConfirmDiscardAsync()) return;
        var path = await Dialogs.PickProjectToOpenAsync(this);
        if (path is null) return;
        var loc = Localizer.Instance;
        try
        {
            try
            {
                if (!await _vm.OpenProjectAsync(path)) return;
            }
            catch (ProjectNetworkPathsException net)
            {
                // Nothing was accessed yet: connecting to those computers sends the Windows sign-in, so ask first.
                var question = loc.Format("ProjectNetworkConfirm", string.Join(Environment.NewLine, net.Hosts.Take(10)));
                if (!await Dialogs.ConfirmAsync(this, loc["ProjectOpenTitle"], question)) return;
                if (!await _vm.OpenProjectAsync(path, allowNetworkPaths: true)) return;
            }
        }
        catch (Exception ex) when (ex is ProjectFileException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync(this, loc["ProjectOpenTitle"], loc["ProjectOpenError"], ex.Message);
            return;
        }

        var missing = _vm.Project.MissingTracks;
        if (missing > 0) await Dialogs.ShowMessageAsync(this, loc["ProjectOpenTitle"], loc.Format("ProjectMissingNotice", missing));
    }

    /// <summary>Save (or Save as); true when saved.</summary>
    private async Task<bool> SaveAsync(bool saveAs)
    {
        if (_vm?.Session is not { } session) return false;
        var path = saveAs || session.FilePath is null
            ? await Dialogs.PickProjectToSaveAsync(this, session.FilePath is null ? SuggestedName() : session.DisplayName)
            : session.FilePath;
        if (path is null) return false;
        try
        {
            session.Save(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            var loc = Localizer.Instance;
            await Dialogs.ShowMessageAsync(this, loc["ProjectSaveTitle"], loc["ProjectSaveError"], ex.Message);
            return false;
        }
    }

    private string SuggestedName()
    {
        var album = _vm?.Project.Album;
        if (string.IsNullOrWhiteSpace(album)) return Localizer.Instance["ProjectUntitled"];
        var invalid = Path.GetInvalidFileNameChars();
        return new string(album.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
    }

    /// <summary>"Save tags to files" (spec §11.2): always asks first; never automatic.</summary>
    private async Task SaveTagsAsync()
    {
        if (_vm?.TagSaver is null || _vm.Tracks is not { } tracks || tracks.Project.Tracks.Count == 0) return;
        var loc = Localizer.Instance;
        var title = loc["TagsConfirmTitle"];
        // Only values that differ from what was imported are written; the dialog lists which kinds of fields.
        var plan = TagSaveService.Plan(tracks.Project);
        if (plan.IsEmpty)
        {
            await Dialogs.ShowMessageAsync(this, title, loc["TagsNothingToSave"]);
            return;
        }

        var question = loc.Format("TagsConfirmText", plan.FilesToWrite, TagSaveService.DescribeKinds(plan));
        if (!await Dialogs.ConfirmAsync(this, title, question)) return;
        // Busy for its whole length: REC, eject and editing wait for it.
        if (await _vm.SaveTagsAsync() is not { } result) return;

        var text = loc.Format("TagsDone", result.Saved);
        if (result.Failed.Count == 0)
        {
            await Dialogs.ShowMessageAsync(this, title, text);
            return;
        }

        var details = string.Join(Environment.NewLine, result.Failed.Select(f => $"{Path.GetFileName(f.Path)} — {f.Error}"));
        await Dialogs.ShowMessageAsync(this, title, text + Environment.NewLine + loc["TagsFailed"], details);
    }

    /// <summary>
    /// Closing: confirm cancelling a running burn or stopping a running rip, then offer to save unsaved changes.
    /// </summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || _vm is null) return;
        if (_vm.HasFileOperation)
        {
            // "Save tags" (or another file operation) is writing: close once it has finished, never in the middle.
            e.Cancel = true;
            if (_closeWhenIdle) return;
            _closeWhenIdle = true;
            try
            {
                await _vm.WhenFileOperationsDoneAsync();
            }
            finally
            {
                _closeWhenIdle = false;
            }

            Close(); // Runs this handler again, now with nothing running: the usual confirmations apply.
            return;
        }

        var dirty = _vm.Session?.IsDirty == true;
        if (_vm.CloseConfirmTextKey is null && !dirty) return;

        e.Cancel = true;
        if (_busy) return;
        _busy = true;
        try
        {
            if (_vm.IsBurning)
            {
                var loc = Localizer.Instance;
                if (!await Dialogs.ConfirmAsync(this, loc["CancelConfirmTitle"], loc[_vm.CloseBurningTextKey])) return;
                _vm.CancelBurn();
                // Wait for the run to wind down (the image is deleted, the tray unlocked) and its result dialog.
                if (_vm.CurrentRec is { } rec)
                {
                    try
                    {
                        await rec;
                    }
                    catch (Exception ex)
                    {
                        // A failing result dialog must not keep the window open.
                        Trace.TraceError($"REC ended with an error while closing: {ex}");
                    }
                }
            }
            else if (_vm.IsRipping)
            {
                // "Yes" stops the rip (the finished tracks are kept, the log is written) before the window closes.
                var loc = Localizer.Instance;
                if (!await Dialogs.ConfirmAsync(this, loc["RipStopConfirmTitle"], loc[_vm.CloseRippingTextKey])) return;
                await _vm.StopRipAsync();
            }

            _busy = false;
            if (!await ConfirmDiscardAsync()) return;
            _closeConfirmed = true;
            Close();
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Close failed: {ex}");
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Burn confirmations as modal dialogs over the main window.</summary>
    private sealed class WindowBurnPrompts(Window owner) : IBurnPrompts
    {
        public Task<bool> ConfirmEraseAsync(bool simulation, CancellationToken ct)
        {
            var loc = Localizer.Instance;
            return Dialogs.ConfirmAsync(owner, loc["EraseConfirmTitle"], loc[simulation ? "EraseConfirmTextSimulation" : "EraseConfirmText"]);
        }

        public Task<bool> ConfirmFirstSimulationAsync(CancellationToken ct)
        {
            var loc = Localizer.Instance;
            return Dialogs.ConfirmAsync(owner, loc["FirstSimulationTitle"], loc["FirstSimulationText"]);
        }

        public Task<bool> ConfirmBurnWithoutCdTextAsync(CancellationToken ct)
        {
            var loc = Localizer.Instance;
            return Dialogs.ConfirmAsync(owner, loc["NoCdTextTitle"], loc["NoCdTextText"]);
        }

        public Task<bool> ContinueAfterVerifyErrorAsync(VerifyReport? report, string? warning, int copy, int copies,
                                                        CancellationToken ct) =>
            Dialogs.ContinueAfterVerifyErrorAsync(owner, report, warning, copy, copies);
    }
}
