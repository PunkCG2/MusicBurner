using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MusicBurner.App.Settings;

namespace MusicBurner.App.ViewModels;

/// <summary>
/// Action bar (spec §6.1 point 4): <c>+ Add</c>, eject, the Extra toggle, the speed dropdown and REC.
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
        SetDriveSpeeds([]);
    }

    /// <summary>Raised by <c>+ Add</c>.</summary>
    public event EventHandler? AddRequested;

    /// <summary>Raised by REC.</summary>
    public event EventHandler? RecRequested;

    /// <summary>Speeds the drive reports for the loaded disc, labeled (spec §6.4).</summary>
    public ObservableCollection<Choice<SpeedOption>> Speeds { get; } = [];

    /// <summary>Selected speed entry.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSpeedX))]
    private Choice<SpeedOption>? selectedSpeed;

    /// <summary>A burn/verify is running: editing, eject and REC are locked.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EjectCommand), nameof(RecCommand), nameof(AddCommand))]
    private bool isBurning;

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

    /// <summary>Selected speed in ×.</summary>
    public int SelectedSpeedX => SelectedSpeed?.Value.X ?? _settings.SpeedX;

    /// <summary>Replaces the speed list with the drive's speeds; selects the default (settings speed or nearest below).</summary>
    public void SetDriveSpeeds(IReadOnlyList<int> speedsX)
    {
        var (items, def) = SpeedOption.FromDrive(speedsX, _settings.SpeedX);
        foreach (var old in Speeds) old.Dispose();
        Speeds.Clear();
        foreach (var option in items) Speeds.Add(new Choice<SpeedOption>(option, l => SpeedLabel(l, option)));
        SelectedSpeed = Speeds.First(c => c.Value == def);
    }

    private static string SpeedLabel(Localization.Localizer l, SpeedOption o) =>
        o.LabelKey.Length == 0 ? o.Short : $"{o.Short} · {l[o.LabelKey]}";

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add() => AddRequested?.Invoke(this, EventArgs.Empty);

    private bool CanAdd() => !IsBurning;

    [RelayCommand(CanExecute = nameof(CanEject))]
    private void Eject() => _drive?.Eject();

    private bool CanEject() => _drive is not null && HasDrive && !IsBurning;

    [RelayCommand(CanExecute = nameof(CanRec))]
    private void Rec() => RecRequested?.Invoke(this, EventArgs.Empty);

    private bool CanRec() => CanRecord && !IsBurning;
}
