using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using MusicBurner.App.Localization;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.Model;
using MusicBurner.Core.Project;

namespace MusicBurner.App.Services;

/// <summary>
/// The <c>.mbproj</c> document behind the track table (spec §11.3): New, Open, Save and Save as, plus the dirty state
/// used to ask before closing, starting a new project or opening another one. The burn options travel with the project
/// (<see cref="BurnSettingsSnapshot"/>): saving takes them from the current settings, opening applies them to the
/// settings of this session (they are written to the settings file only if Options saves later).
/// </summary>
public sealed partial class ProjectSession : ObservableObject
{
    /// <summary>Project file extension.</summary>
    public const string Extension = ".mbproj";

    private readonly TrackListViewModel _tracks;
    private readonly AppSettings _settings;
    private readonly ImportService? _importer;
    private string _savedFingerprint;

    /// <summary>Creates the session over the table's project, which counts as saved (clean) as it is now.</summary>
    public ProjectSession(TrackListViewModel tracks, AppSettings settings, ImportService? importer = null)
    {
        _tracks = tracks;
        _settings = settings;
        _importer = importer;
        _savedFingerprint = Fingerprint(tracks.Project);
        tracks.Changed += (_, _) => OnPropertyChanged(nameof(IsDirty));
        Localizer.Instance.LanguageChanged += (_, _) => OnPropertyChanged(nameof(DisplayName));
    }

    /// <summary>File of the project, or null for a new, never saved project.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private string? filePath;

    /// <summary>Name for the window title: file name, or "Untitled".</summary>
    public string DisplayName => FilePath is null ? Localizer.Instance["ProjectUntitled"] : Path.GetFileNameWithoutExtension(FilePath);

    /// <summary>The project changed since it was created, opened or saved.</summary>
    public bool IsDirty => Fingerprint(_tracks.Project) != _savedFingerprint;

    /// <summary>Starts an empty project (new dither seed, initial silence from the settings).</summary>
    public void New()
    {
        _tracks.ReplaceProject(new BurnProject
        {
            DitherSeed = Random.Shared.Next(),
            InitialSilenceSectors = _settings.InitialSilenceSectors,
        });
        FilePath = null;
        MarkClean();
    }

    /// <summary>Saves to <paramref name="path"/> (Save as) or to <see cref="FilePath"/> (Save).</summary>
    /// <exception cref="InvalidOperationException">No path and the project was never saved.</exception>
    public void Save(string? path = null)
    {
        path ??= FilePath ?? throw new InvalidOperationException("The project has no file yet: use Save as.");
        ProjectFile.Save(_tracks.Project, Snapshot(), path);
        FilePath = Path.GetFullPath(path);
        MarkClean();
    }

    /// <summary>
    /// Opens <paramref name="path"/>: reads it, measures every present source file again (the length is not stored) on
    /// a worker thread, applies its burn options and replaces the table. Files that are missing or no longer decodable
    /// are marked missing (REC stays blocked until they are located).
    /// </summary>
    /// <exception cref="ProjectNetworkPathsException">
    /// The project refers to other computers and <paramref name="allowNetworkPaths"/> is false: ask the user, then open
    /// again with true.
    /// </exception>
    /// <exception cref="ProjectFileException">The file is not a valid project.</exception>
    public async Task OpenAsync(string path, bool allowNetworkPaths = false)
    {
        var (project, snapshot) = await Task.Run(() =>
        {
            var loaded = ProjectFile.Load(path, allowNetworkPaths);
            foreach (var t in loaded.Project.Tracks)
            {
                // A project saved before tag snapshots existed: the opened values are the baseline for "Save tags".
                t.Imported ??= TagSaveService.Snapshot(loaded.Project, t);
            }

            // Several files measured at once (each probe decodes the whole file); each track is only written by its own probe.
            ParallelProbe.Map(loaded.Project.Tracks.Where(t => !t.IsMissing).ToList(), t =>
            {
                try
                {
                    t.SourceFrames = _importer?.Probe(t.SourcePath).Frames44k ?? 0;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    t.IsMissing = true;
                }

                return true;
            });

            return loaded;
        }).ConfigureAwait(true);

        Apply(snapshot);
        _tracks.ReplaceProject(project);
        FilePath = Path.GetFullPath(path);
        MarkClean();
    }

    /// <summary>Burn options of the session, as saved with the project.</summary>
    public BurnSettingsSnapshot Snapshot() =>
        new(_settings.SpeedX, _settings.PauseSectors, _tracks.Project.InitialSilenceSectors, _settings.ReplayGain,
            _settings.Verify, _settings.Copies, _settings.CdTextLanguage, _settings.AsciiOnly,
            _settings.VerifyMode);

    /// <summary>Takes the current content as the saved state.</summary>
    public void MarkClean()
    {
        _savedFingerprint = Fingerprint(_tracks.Project);
        OnPropertyChanged(nameof(IsDirty));
    }

    private void Apply(BurnSettingsSnapshot s)
    {
        if (s.SpeedX > 0) _settings.SpeedX = s.SpeedX;
        _settings.PauseSectors = Math.Clamp(s.DefaultPauseSectors, 0, ProjectFile.MaxSilenceSectors);
        _settings.InitialSilenceSectors = Math.Clamp(s.InitialSilenceSectors, 0, ProjectFile.MaxSilenceSectors);
        _settings.ReplayGain = Enum.IsDefined(s.Rg) ? s.Rg : ReplayGainMode.Off;
        _settings.Verify = s.Verify;
        _settings.Copies = Math.Clamp(s.Copies, 1, ProjectFile.MaxCopies);
        _settings.CdTextLanguage = s.CdTextLanguage;
        _settings.AsciiOnly = s.AsciiOnly;
        _settings.VerifyMode = Enum.IsDefined(s.VerifyMode) ? s.VerifyMode : VerifyMode.Full;
    }

    /// <summary>Everything a project file stores (except the settings snapshot), as a comparable string.</summary>
    private static string Fingerprint(BurnProject p)
    {
        var sb = new StringBuilder();
        sb.Append(p.DitherSeed).Append('|').Append(p.InitialSilenceSectors).Append('|');
        Append(sb, p.Disc.Values);
        sb.Append(p.Disc.Cover is null ? "-" : "=" + p.Disc.Cover).Append('|');
        foreach (var t in p.Tracks)
        {
            sb.Append("\u001e").Append(t.SourcePath).Append('|').Append(t.PauseBeforeSectors).Append('|');
            Append(sb, t.Own);
            foreach (var (k, v) in t.Extra.OrderBy(kv => kv.Key, StringComparer.Ordinal)) sb.Append(k).Append('=').Append(v).Append('\u001f');
        }

        return sb.ToString();
    }

    private static void Append(StringBuilder sb, IDictionary<CdTextField, string?> values)
    {
        foreach (var (k, v) in values.Where(kv => kv.Value is not null).OrderBy(kv => kv.Key))
        {
            sb.Append(k).Append('=').Append(v).Append('\u001f');
        }

        sb.Append('|');
    }
}
