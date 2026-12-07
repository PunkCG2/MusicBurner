using MusicBurner.App.Settings;

namespace MusicBurner.App.Services;

/// <summary>
/// Folder of the rip logs (CD rip design §6.6): <c>&lt;exe folder&gt;\Rip logs</c>; when the program folder cannot be
/// written, <c>%APPDATA%\MusicBurner\Rip logs</c>, the same rule as the portable settings (<see cref="SettingsStore"/>).
/// </summary>
/// <param name="exeDir">Program folder.</param>
/// <param name="fallbackDir">Fallback folder (<c>%APPDATA%\MusicBurner</c>).</param>
public sealed class RipLogFolder(string exeDir, string fallbackDir)
{
    /// <summary>Name of the logs folder.</summary>
    public const string FolderName = "Rip logs";

    /// <summary>Uses the executable folder and <c>%APPDATA%\MusicBurner</c>.</summary>
    public RipLogFolder()
        : this(AppContext.BaseDirectory,
               Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MusicBurner"))
    {
    }

    /// <summary>
    /// The logs folder to use now. Not created here: the rip creates it when it writes a log. An existing
    /// <c>Rip logs</c> folder must itself be writable; otherwise the program folder must be.
    /// </summary>
    public string Resolve()
    {
        var portable = Path.Combine(exeDir, FolderName);
        var probeDir = Directory.Exists(portable) ? portable : exeDir;
        return SettingsStore.CanCreateFileIn(probeDir) ? portable : Path.Combine(fallbackDir, FolderName);
    }
}
