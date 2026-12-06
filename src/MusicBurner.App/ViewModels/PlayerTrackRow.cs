using CommunityToolkit.Mvvm.ComponentModel;

namespace MusicBurner.App.ViewModels;

/// <summary>One read-only row of the Play table (design §5.1): a TOC track with its CD-Text.</summary>
public sealed partial class PlayerTrackRow : ObservableObject
{
    /// <summary>Track number.</summary>
    [ObservableProperty]
    private int number;

    /// <summary>CD-Text title, or "Track N" / "Data" until (or without) CD-Text.</summary>
    [ObservableProperty]
    private string title = "";

    /// <summary>CD-Text performer of the track, or of the album when the track has none.</summary>
    [ObservableProperty]
    private string performer = "";

    /// <summary>Start (index 1) as <c>mm:ss</c>.</summary>
    [ObservableProperty]
    private string start = "";

    /// <summary>Length from this index 1 to the next one, as <c>mm:ss</c>.</summary>
    [ObservableProperty]
    private string length = "";

    /// <summary>Data track: dimmed, labelled "Data", never played.</summary>
    [ObservableProperty]
    private bool isData;

    /// <summary>The track being heard (playing or paused).</summary>
    [ObservableProperty]
    private bool isPlaying;
}
