namespace MusicBurner.App.Services;

/// <summary>Per-user data folders of the app under <c>%LOCALAPPDATA%\MusicBurner</c>.</summary>
public static class AppDataPaths
{
    /// <summary><c>%LOCALAPPDATA%\MusicBurner</c>.</summary>
    public static string Root =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicBurner");

    /// <summary><c>%LOCALAPPDATA%\MusicBurner\logs</c>: the <c>--diag</c> log.</summary>
    public static string Logs => Path.Combine(Root, "logs");

    /// <summary><c>%LOCALAPPDATA%\MusicBurner\reports</c>: one burn report per REC run.</summary>
    public static string Reports => Path.Combine(Root, "reports");
}
