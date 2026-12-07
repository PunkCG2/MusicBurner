using System.ComponentModel;
using System.Globalization;
using MusicBurner.Core.Rip;
using MusicBurner.Optical.Rip;

namespace MusicBurner.App.ViewModels;

/// <summary>One entry of the quality dropdown of the Rip bar: a FLAC level, an MP3 VBR quality or an MP3 CBR rate.</summary>
/// <param name="Format">Format the entry belongs to.</param>
/// <param name="Mode">MP3 rate control (ignored for FLAC).</param>
/// <param name="Value">FLAC level, VBR quality (V0–V9) or CBR bit rate in kbit/s.</param>
public sealed record RipQuality(RipFormat Format, Mp3Mode Mode, int Value);

/// <summary>
/// What the Rip views show beyond the rip model itself (CD rip design §5.1): the Rip face of the LCD, the source label
/// of the header, the format and quality selectors and the one-line notice. Everything is derived from the model's state
/// and raised again whenever that state changes.
/// </summary>
public sealed partial class RipViewModel
{
    private static readonly string[] LcdProperties =
    [
        nameof(LcdStatusText), nameof(LcdTrackText), nameof(LcdPassText), nameof(IsLcdReading), nameof(LcdDiscText),
        nameof(LcdTitleLine), nameof(LcdEtaText),
    ];

    private IReadOnlyList<Choice<RipQuality>>? _flacQualityChoices;
    private IReadOnlyList<Choice<RipQuality>>? _mp3QualityChoices;

    // --- LCD face ---

    /// <summary>First LCD line: <c>RIP · TRACK</c> with an audio disc, else <c>NO DISC</c>, <c>NOT AN AUDIO CD</c> or <c>READING DISC</c>.</summary>
    public string LcdStatusText => DiscState switch
    {
        RipDiscState.NoDisc => _loc["LcdNoDisc"],
        RipDiscState.NotAudio => _loc["LcdNotAudio"],
        RipDiscState.Loading => _loc["LcdPlayLoading"],
        _ => _loc["LcdRipTrack"],
    };

    /// <summary>Track being ripped as two digits (<c>04</c>), <c>--</c> when none.</summary>
    public string LcdTrackText => LcdRow is { } row ? row.Number.ToString("00", CultureInfo.InvariantCulture) : "--";

    /// <summary>Pass and percentage of the track being ripped: <c>READ 2/2 · 62%</c>, <c>REREAD · 40%</c>, <c>ENCODING</c>.</summary>
    public string LcdPassText
    {
        get
        {
            if (LcdRow is not { } row) return "";
            var pct = (int)Math.Clamp(Math.Floor(row.Fraction * 100 + 1e-9), 0, 100);
            return row.State switch
            {
                RipTrackState.Reading1 => _loc.Format("LcdRipRead", 1, pct),
                RipTrackState.Reading2 => _loc.Format("LcdRipRead", 2, pct),
                RipTrackState.Rereading => _loc.Format("LcdRipReread", pct),
                RipTrackState.Encoding => _loc["LcdRipEncoding"],
                _ => "",
            };
        }
    }

    /// <summary>The drive is reading the track (the LCD shows ●).</summary>
    public bool IsLcdReading => LcdRow?.State is RipTrackState.Reading1 or RipTrackState.Reading2 or RipTrackState.Rereading;

    /// <summary>Length and audio tracks of the disc: <c>DISC 47:12 · 12 TRACKS</c>; empty without an audio disc.</summary>
    public string LcdDiscText
    {
        get
        {
            if (!HasAudio || _info is not { } info || info.Toc.AudioTracks is not { Count: > 0 } audio) return "";
            var tracks = audio.Count == 1 ? _loc["LcdTracksOne"] : _loc.Format("LcdTracksMany", audio.Count);
            return _loc.Format("LcdRipDisc", LcdViewModel.Mmss(audio[^1].EndLba), tracks);
        }
    }

    /// <summary>
    /// Artist — title of the track being ripped; after a rip its summary (<c>RIP OK · 12/12</c>); otherwise the album
    /// line (<c>ALBUM — ARTIST</c>).
    /// </summary>
    public string LcdTitleLine
    {
        get
        {
            if (LcdRow is { } row)
            {
                var artist = row.Artist.Length > 0 ? row.Artist : AlbumArtist;
                return string.Join(" — ", new[] { artist.Trim(), row.Title.Trim() }.Where(s => s.Length > 0));
            }

            if (Summary.Length > 0) return Summary;
            if (!HasAudio) return "";
            return string.Join(" — ", new[] { Album.Trim(), AlbumArtist.Trim() }.Where(s => s.Length > 0))
                         .ToUpper(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Estimated time left of the rip: <c>ETA 11:40</c>; empty when unknown or not ripping.</summary>
    public string LcdEtaText =>
        IsRipping && Remaining is { } t && t >= TimeSpan.Zero
            ? _loc.Format("LcdRipEta", string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalMinutes}:{t.Seconds:00}"))
            : "";

    /// <summary>The audio row being ripped, or null.</summary>
    private RipTrackRow? LcdRow =>
        IsRipping && CurrentTrack > 0 ? Rows.FirstOrDefault(r => r.Number == CurrentTrack && !r.IsData) : null;

    // --- Header ---

    /// <summary>
    /// Where the names come from (design §5.1): <c>MusicBrainz ✓ · GB 1994 CD · 2 matches</c>, <c>CD-Text</c>,
    /// <c>MusicBrainz: no match · CD-Text</c>, <c>Offline</c>, <c>MusicBrainz busy</c>, <c>Manual</c>...; empty without an audio disc.
    /// </summary>
    public string SourceLabel
    {
        get
        {
            if (!HasAudio) return "";
            var note = Note switch
            {
                LookupNote.NoMatch => _loc["RipSourceNoMatch"],
                LookupNote.Offline => _loc["RipSourceOffline"],
                LookupNote.Busy => _loc["RipSourceBusy"],
                LookupNote.Disabled => _loc["RipSourceDisabled"],
                _ => null,
            };
            switch (NameSource)
            {
                case RipNameSource.MusicBrainz:
                {
                    var text = _loc["RipSourceMusicBrainz"];
                    if (SelectedRelease is { } r)
                    {
                        var year = r.Date is { Length: >= 4 } d ? d[..4] : null;
                        var edition = string.Join(" ", new[] { r.Country, year, r.Format }.Where(s => !string.IsNullOrWhiteSpace(s)));
                        if (edition.Length > 0) text += " · " + edition;
                    }

                    if (MatchCount > 1) text += " · " + _loc.Format("RipSourceMatches", MatchCount);
                    return text;
                }

                case RipNameSource.CdText:
                    return note is null ? _loc["RipSourceCdText"] : $"{note} · {_loc["RipSourceCdText"]}";
                case RipNameSource.Manual:
                    return note is null ? _loc["RipSourceManual"] : $"{note} · {_loc["RipSourceManual"]}";
                default:
                    return note ?? (IsLoading ? _loc["RipSourceLooking"] : "");
            }
        }
    }

    /// <summary>The last lookup gave releases: "Change…" can open the picker again.</summary>
    public bool HasReleases => Releases.Count > 0;

    /// <summary>The names, cover and options can be edited: an audio disc and no rip running (the rip uses the names as they were at RIP).</summary>
    public bool IsEditable => HasAudio && !IsRipping;

    /// <summary>A cover is set.</summary>
    public bool HasCover => CoverBytes is { Length: > 0 };

    /// <summary>"Disc N" field as text; empty is no number.</summary>
    public string DiscNumberText
    {
        get => DiscNumber?.ToString(CultureInfo.InvariantCulture) ?? "";
        set => DiscNumber = ParseCount(value);
    }

    /// <summary>"of M" field as text; empty is a single disc.</summary>
    public string DiscCountText
    {
        get => DiscCount?.ToString(CultureInfo.InvariantCulture) ?? "";
        set => DiscCount = ParseCount(value);
    }

    /// <summary>One-line notice under the header: the last message, else why RIP is disabled; null when none.</summary>
    public string? Notice => Message ?? RipBlockedReason;

    // --- Format and quality ---

    /// <summary>FLAC is the output format (the FLAC radio button).</summary>
    public bool IsFlac
    {
        get => Format == RipFormat.Flac;
        set
        {
            if (value) Format = RipFormat.Flac;
        }
    }

    /// <summary>MP3 is the output format (the MP3 radio button).</summary>
    public bool IsMp3
    {
        get => Format == RipFormat.Mp3;
        set
        {
            if (value) Format = RipFormat.Mp3;
        }
    }

    /// <summary>FLAC qualities: levels 0–8. One list for the life of the model.</summary>
    public IReadOnlyList<Choice<RipQuality>> FlacQualityChoices => _flacQualityChoices ??=
        Enumerable.Range(0, 9)
                  .Select(n => new Choice<RipQuality>(new RipQuality(RipFormat.Flac, Mp3Mode.Vbr, n), l => l.Format("RipFlacLevel", n)))
                  .ToList();

    /// <summary>MP3 qualities: VBR V0–V9, then the CBR rates. One list for the life of the model.</summary>
    public IReadOnlyList<Choice<RipQuality>> Mp3QualityChoices => _mp3QualityChoices ??=
        Enumerable.Range(0, 10)
                  .Select(n => new Choice<RipQuality>(new RipQuality(RipFormat.Mp3, Mp3Mode.Vbr, n), l => l.Format("RipMp3Vbr", n)))
                  .Concat(EncodeSettings.CbrBitrates.Select(k =>
                      new Choice<RipQuality>(new RipQuality(RipFormat.Mp3, Mp3Mode.Cbr, k), l => l.Format("RipMp3Cbr", k))))
                  .ToList();

    /// <summary>Qualities of the chosen format.</summary>
    public IReadOnlyList<Choice<RipQuality>> QualityChoices => Format == RipFormat.Flac ? FlacQualityChoices : Mp3QualityChoices;

    /// <summary>
    /// The saved FLAC level. The view keeps one quality list per format (shown by format), so switching formats never
    /// swaps a list under a selection: a swapped list loses its selection in the view.
    /// </summary>
    public Choice<RipQuality>? SelectedFlacQuality
    {
        get => FlacQualityChoices.FirstOrDefault(c => c.Value.Value == FlacLevel);
        set
        {
            if (value?.Value is { Format: RipFormat.Flac } q) FlacLevel = q.Value;
        }
    }

    /// <summary>The saved MP3 mode and its VBR quality or CBR rate.</summary>
    public Choice<RipQuality>? SelectedMp3Quality
    {
        get => Mp3QualityChoices.FirstOrDefault(c =>
            c.Value.Mode == Mp3Mode && c.Value.Value == (Mp3Mode == Mp3Mode.Vbr ? Mp3VbrQuality : Mp3CbrKbps));
        set
        {
            if (value?.Value is not { Format: RipFormat.Mp3 } q) return;
            if (q.Mode == Mp3Mode.Vbr) Mp3VbrQuality = q.Value;
            else Mp3CbrKbps = q.Value;
            Mp3Mode = q.Mode;
        }
    }

    /// <summary>The quality of the chosen format, as saved in the settings; setting it saves it.</summary>
    public Choice<RipQuality>? SelectedQuality
    {
        get => Format == RipFormat.Flac ? SelectedFlacQuality : SelectedMp3Quality;
        set
        {
            if (value?.Value.Format != Format) return;
            if (Format == RipFormat.Flac) SelectedFlacQuality = value;
            else SelectedMp3Quality = value;
        }
    }

    // --- Notifications ---

    /// <inheritdoc />
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        switch (e.PropertyName)
        {
            case nameof(DiscState):
                NotifyLcd();
                Raise(nameof(SourceLabel), nameof(IsEditable));
                break;
            case nameof(IsRipping):
                NotifyLcd();
                Raise(nameof(IsEditable));
                break;
            // DiscFraction changes on every progress tick: the pass and percentage of the current row follow it.
            case nameof(CurrentTrack) or nameof(DiscFraction) or nameof(Remaining) or nameof(Summary) or nameof(AlbumArtist)
                or nameof(Album):
                NotifyLcd();
                break;
            case nameof(NameSource) or nameof(Note) or nameof(SelectedRelease) or nameof(IsLoading):
                Raise(nameof(SourceLabel));
                break;
            case nameof(Releases):
                Raise(nameof(SourceLabel), nameof(HasReleases));
                break;
            case nameof(CoverBytes):
                Raise(nameof(HasCover));
                break;
            case nameof(DiscNumber):
                Raise(nameof(DiscNumberText));
                break;
            case nameof(DiscCount):
                Raise(nameof(DiscCountText));
                break;
            case nameof(Message) or nameof(RipBlockedReason):
                Raise(nameof(Notice));
                break;
            case nameof(Format):
                Raise(nameof(IsFlac), nameof(IsMp3), nameof(QualityChoices), nameof(SelectedQuality));
                break;
            case nameof(FlacLevel):
                Raise(nameof(SelectedQuality), nameof(SelectedFlacQuality));
                break;
            case nameof(Mp3Mode) or nameof(Mp3VbrQuality) or nameof(Mp3CbrKbps):
                Raise(nameof(SelectedQuality), nameof(SelectedMp3Quality));
                break;
        }
    }

    /// <summary>Raises the LCD face properties (the state, the current row or the language changed).</summary>
    private void NotifyLcd() => Raise(LcdProperties);

    private void Raise(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }

    private static int? ParseCount(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
}
