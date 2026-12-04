using MusicBurner.Optical;

namespace MusicBurner.App.Fakes;

/// <summary>
/// Demo medium: a blank 80-min CD-R as the reference drive reports it (359 843 sectors = 79:57,
/// speeds 24x/16x/10x, CD-Text, Test Write and BUFE supported). Settable to exercise LCD states.
/// </summary>
public sealed class FakeMediaInfo : IMediaInfoProvider
{
    /// <summary>Blank 80-min CD-R.</summary>
    public static readonly MediaInfo BlankCdR80 =
        new(MediaKind.CdR, MediaState.Blank, -11_634, 359_843, [24, 16, 10], true, true, true);

    /// <summary>Medium returned by <see cref="Query"/>.</summary>
    public MediaInfo Current { get; set; } = BlankCdR80;

    /// <summary>Set by the demo eject: the next query reports no disc (tray open), then <see cref="Current"/> again.</summary>
    public bool Ejected { get; set; }

    /// <inheritdoc />
    public MediaInfo Query(IMmcTransport t)
    {
        if (!Ejected) return Current;
        Ejected = false;
        return new MediaInfo(MediaKind.None, MediaState.None, 0, 0, [], false, false, false);
    }
}
