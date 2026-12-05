using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MusicBurner.App.Settings;

namespace MusicBurner.App.ViewModels;

/// <summary>A user action that failed: <see cref="MessageKey"/> is the localized text, <see cref="Detail"/> the cause.</summary>
public sealed class ActionFailedEventArgs(string messageKey, string detail) : EventArgs
{
    /// <summary>Resource key of the message (e.g. <c>EjectFailed</c>).</summary>
    public string MessageKey { get; } = messageKey;

    /// <summary>Error detail (exception message).</summary>
    public string Detail { get; } = detail;
}

/// <summary>
/// Action bar (spec §6.1 point 4): <c>+ Add</c>, eject, the Extra and "eject when done" toggles, the speed dropdown
/// and REC.
/// Adding tracks and burning are owned by other components; this model raises <see cref="AddRequested"/>
/// and <see cref="RecRequested"/>.
/// </summary>
public sealed partial class ActionBarViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly IDriveCommands? _drive;

    /// <summary>Creates the bar. Without <paramref name="drive"/> commands, eject stays disabled.</summary>
    public ActionBarViewModel(AppSettings settings, IDriveCommands? drive = null)
    {
        _settings = settings;
        _drive = drive;
        ExtraVisible = settings.ExtraDefault;
        EjectWhenDone = settings.EjectWhenDone;
        SetDriveSpeeds([]);
    }

    /// <summary>Raised by <c>+ Add</c>.</summary>
    public event EventHandler? AddRequested;

    /// <summary>Raised by REC.</summary>
    public event EventHandler? RecRequested;

    /// <summary>Raised by the stop button while a burn runs (the view confirms before cancelling).</summary>
    public event EventHandler? CancelRequested;

    /// <summary>Raised when a direct drive action (eject) failed; the view shows a message.</summary>
    public event EventHandler<ActionFailedEventArgs>? ActionFailed;

    /// <summary>Speeds the drive reports for the loaded disc, labeled (spec §6.4).</summary>
    public ObservableCollection<SpeedChoice> Speeds { get; } = [];

    /// <summary>
    /// Selected speed entry. A user pick is remembered and kept when the list is rebuilt if still offered;
    /// null pushed by the view while the list is being replaced is ignored.
    /// </summary>
    public SpeedChoice? SelectedSpeed
    {
        get => _selectedSpeed;
        set
        {
            if (value is null && _replacing) return;
            if (!SetProperty(ref _selectedSpeed, value)) return;
            if (!_replacing) _userSpeedX = value?.Value.X;
            OnPropertyChanged(nameof(SelectedSpeedX));
        }
    }

    private SpeedChoice? _selectedSpeed;
    private int? _userSpeedX;
    private bool _replacing;

    /// <summary>A burn/verify is running: editing, eject and REC are locked.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EjectCommand), nameof(RecCommand), nameof(AddCommand), nameof(CancelBurnCommand))]
    private bool isBurning;

    /// <summary>A project/file operation runs (open, new, save tags, locate, import): REC, eject and add wait for it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EjectCommand), nameof(RecCommand), nameof(AddCommand))]
    private bool isBusy;

    /// <summary>The LCD state allows recording (usable blank disc, everything fits).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecCommand))]
    private bool canRecord;

    /// <summary>A recorder is present.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EjectCommand))]
    private bool hasDrive;

    /// <summary>"Extra" columns toggle (spec §6.3).</summary>
    [ObservableProperty]
    private bool extraVisible;

    /// <summary>
    /// "Eject CD when done": the disc is ejected when a run ends successfully. Written to
    /// <see cref="AppSettings.EjectWhenDone"/> at once (the main window saves it).
    /// </summary>
    [ObservableProperty]
    private bool ejectWhenDone;

    partial void OnEjectWhenDoneChanged(bool value) => _settings.EjectWhenDone = value;

    /// <summary>Selected speed in ×.</summary>
    public int SelectedSpeedX => SelectedSpeed?.Value.X ?? _settings.SpeedX;

    /// <summary>Replaces the speed list with the drive's speeds; selects the default (settings speed or nearest below).</summary>
    /// <remarks>
    /// The user's last pick is kept if the new list still offers it; <paramref name="resetChoice"/> forgets it
    /// (used when the default speed changed in Options).
    /// </remarks>
    public void SetDriveSpeeds(IReadOnlyList<int> speedsX, bool resetChoice = false)
    {
        if (resetChoice) _userSpeedX = null;
        var (items, def) = SpeedOption.FromDrive(speedsX, _settings.SpeedX);
        var choices = items.Select(o => new SpeedChoice(o)).ToList();
        var pick = choices.FirstOrDefault(c => c.Value.X == _userSpeedX) ?? choices.First(c => c.Value == def);

        _replacing = true;
        try
        {
            var old = Speeds.ToList();
            Speeds.Clear();
            foreach (var c in choices) Speeds.Add(c);
            SelectedSpeed = pick;
            foreach (var o in old) o.Dispose();
        }
        finally
        {
            _replacing = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add() => AddRequested?.Invoke(this, EventArgs.Empty);

    private bool CanAdd() => !IsBurning && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanEject))]
    private async Task Eject()
    {
        if (_drive is null) return;
        try
        {
            await _drive.EjectAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The view shows it: the tray did not open and the user should know why.
            ActionFailed?.Invoke(this, new ActionFailedEventArgs("EjectFailed", ex.Message));
        }
    }

    private bool CanEject() => _drive is not null && HasDrive && !IsBurning && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRec))]
    private void Rec() => RecRequested?.Invoke(this, EventArgs.Empty);

    private bool CanRec() => CanRecord && !IsBurning && !IsBusy;

    [RelayCommand(CanExecute = nameof(IsBurning))]
    private void CancelBurn() => CancelRequested?.Invoke(this, EventArgs.Empty);
}
