namespace MusicBurner.App.ViewModels;

/// <summary>Where the names of the Rip header and table come from (CD rip design §5.1 source label).</summary>
public enum RipNameSource
{
    /// <summary>No names: "Track N" and an empty header.</summary>
    None,

    /// <summary>A MusicBrainz release (exact match, or chosen by the user).</summary>
    MusicBrainz,

    /// <summary>The disc's CD-Text.</summary>
    CdText,

    /// <summary>Only what the user typed.</summary>
    Manual,
}

/// <summary>Why MusicBrainz gave no names (shown next to the source label).</summary>
public enum LookupNote
{
    /// <summary>Nothing to say (a release was applied, or the lookup has not finished).</summary>
    None,

    /// <summary>MusicBrainz knows neither the Disc ID nor the TOC.</summary>
    NoMatch,

    /// <summary>MusicBrainz could not be reached (network error, timeout).</summary>
    Offline,

    /// <summary>MusicBrainz answered busy (rate limit or server error), also on the retry.</summary>
    Busy,

    /// <summary>The automatic lookup is off in the options.</summary>
    Disabled,

    /// <summary>The user chose "None" in the release picker.</summary>
    UserNone,
}

/// <summary>What is in the drive, as the Rip mode sees it.</summary>
public enum RipDiscState
{
    /// <summary>No disc (or it could not be read).</summary>
    NoDisc,

    /// <summary>The TOC is being read.</summary>
    Loading,

    /// <summary>A disc without audio tracks.</summary>
    NotAudio,

    /// <summary>A disc with audio tracks: it can be ripped.</summary>
    Audio,
}
