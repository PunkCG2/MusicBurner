using CommunityToolkit.Mvvm.ComponentModel;
using MusicBurner.Optical.Rip;

namespace MusicBurner.App.ViewModels;

/// <summary>
/// One row of the Rip table (CD rip design §5.1): a TOC track, its editable title and artist and its rip state. A
/// change of <see cref="Title"/> or <see cref="Artist"/> from outside (the view) marks the field as edited by the user:
/// <see cref="RipViewModel"/> never replaces an edited field with MusicBrainz or CD-Text names.
/// </summary>
public sealed partial class RipTrackRow : ObservableObject
{
    private bool _setting;

    /// <summary>Track number.</summary>
    [ObservableProperty]
    private int number;

    /// <summary>Track title ("Track NN" until a source or the user gives one; "Data" for a data track).</summary>
    [ObservableProperty]
    private string title = "";

    /// <summary>Track artist; empty when it is the album artist's (or unknown).</summary>
    [ObservableProperty]
    private string artist = "";

    /// <summary>Length from this index 1 to the end of the track, as <c>mm:ss</c>.</summary>
    [ObservableProperty]
    private string length = "";

    /// <summary>Rip state of the track.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSuspect))]
    private RipTrackState state;

    /// <summary>The last rip of this track is suspect (the table shows its state in the warning color).</summary>
    public bool IsSuspect => State == RipTrackState.Suspect;

    /// <summary>Localized state: empty before the first rip, then "waiting", "read 2 · 62%", "⚠ suspect"...</summary>
    [ObservableProperty]
    private string stateText = "";

    /// <summary>Fraction of the current phase of the track, 0–1.</summary>
    [ObservableProperty]
    private double fraction;

    /// <summary>Tooltip of the state: why the track is suspect (sectors, cache flush), or that the reads match.</summary>
    [ObservableProperty]
    private string detail = "";

    /// <summary>Data track: dimmed, labelled "Data", never ripped.</summary>
    [ObservableProperty]
    private bool isData;

    /// <summary>The user edited the title.</summary>
    internal bool TitleEdited { get; private set; }

    /// <summary>The user edited the artist.</summary>
    internal bool ArtistEdited { get; private set; }

    /// <summary>Result of the last rip of this track, kept to localize <see cref="Detail"/> again.</summary>
    internal RipTrackResult? LastResult { get; set; }

    /// <summary>Sets the names from a source (MusicBrainz, CD-Text, placeholder), leaving the fields the user edited.</summary>
    internal void SetNames(string sourceTitle, string sourceArtist)
    {
        _setting = true;
        try
        {
            if (!TitleEdited) Title = sourceTitle;
            if (!ArtistEdited) Artist = sourceArtist;
        }
        finally
        {
            _setting = false;
        }
    }

    partial void OnTitleChanged(string value)
    {
        if (!_setting) TitleEdited = true;
    }

    partial void OnArtistChanged(string value)
    {
        if (!_setting) ArtistEdited = true;
    }
}
