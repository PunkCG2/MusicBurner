using MusicBurner.Core.Model;
using TagLib;

namespace MusicBurner.Tags;

/// <summary>Keys of the "Extra" (non-CD-Text) fields handled by <see cref="TagReader"/> and <see cref="TagWriter"/>.</summary>
public static class ExtraKeys
{
    /// <summary>Release year (unsigned integer).</summary>
    public const string Year = "Year";

    /// <summary>Free-text comment.</summary>
    public const string Comment = "Comment";

    /// <summary>Record label / publisher.</summary>
    public const string Label = "Label";

    /// <summary>Track number within the disc (unsigned integer).</summary>
    public const string TrackNumber = "TrackNumber";

    /// <summary>Disc number within the set (unsigned integer).</summary>
    public const string DiscNumber = "DiscNumber";

    /// <summary>Write-only: number of tracks on the disc (unsigned integer).</summary>
    public const string TrackCount = "TrackCount";

    /// <summary>Write-only: number of discs in the set (unsigned integer).</summary>
    public const string DiscCount = "DiscCount";

    /// <summary>Write-only: MusicBrainz release MBID (MUSICBRAINZ_ALBUMID; ID3 TXXX "MusicBrainz Album Id").</summary>
    public const string MusicBrainzReleaseId = "MusicBrainzReleaseId";

    /// <summary>Write-only: MusicBrainz recording MBID (MUSICBRAINZ_TRACKID; ID3 UFID "http://musicbrainz.org").</summary>
    public const string MusicBrainzTrackId = "MusicBrainzTrackId";

    /// <summary>
    /// Write-only: path of an image file to store as the front cover. "" or null removes the front cover;
    /// other pictures are kept. Reading exposes the cover as <see cref="TrackTags.Cover"/>.
    /// </summary>
    public const string Cover = "Cover";
}

/// <summary>Disc-level values stored in each audio file's tags (spec §11.2).</summary>
public enum DiscTagField
{
    /// <summary>Album title (TALB, ALBUM, WM/AlbumTitle).</summary>
    AlbumTitle,

    /// <summary>Album artist (TPE2, ALBUMARTIST, WM/AlbumArtist).</summary>
    AlbumArtist,

    /// <summary>UPC/EAN barcode (TXXX:BARCODE, BARCODE, WM/Barcode).</summary>
    Upc,

    /// <summary>Genre (TCON, GENRE, WM/Genre); disc-only in CD-Text.</summary>
    Genre,
}

/// <summary>An embedded picture.</summary>
/// <param name="Data">Image bytes.</param>
/// <param name="MimeType">MIME type, e.g. "image/jpeg".</param>
public sealed record CoverArt(byte[] Data, string MimeType);

/// <summary>Native tag keys for each format (spec §7.1 table).</summary>
internal sealed record FormatMap(
    IReadOnlyDictionary<CdTextField, string> Track,
    string AlbumTitle,
    string AlbumArtist,
    IReadOnlyList<string> Upc,
    IReadOnlyList<string> Label);

/// <summary>Mapping between CD-Text fields and native tag keys, plus per-format tag adapters.</summary>
internal static class TagMapping
{
    /// <summary>Separator used to join multi-valued tags into one CD-Text string.</summary>
    public const string Separator = "; ";

    /// <summary>ID3v2 role name, inside TIPL, preferred for ARRANGER.</summary>
    public const string ArrangerRole = "arranger";

    public static readonly FormatMap Id3 = new(
        new Dictionary<CdTextField, string>
        {
            [CdTextField.Title] = "TIT2",
            [CdTextField.Performer] = "TPE1",
            [CdTextField.Songwriter] = "TEXT",
            [CdTextField.Composer] = "TCOM",
            [CdTextField.Arranger] = "TPE4", // TIPL "arranger" role wins when present (see Id3Access)
            [CdTextField.Genre] = "TCON",
            [CdTextField.Isrc] = "TSRC",
        },
        "TALB",
        "TPE2",
        ["TXXX:BARCODE", "TXXX:UPC", "TXXX:EAN"],
        ["TPUB"]);

    public static readonly FormatMap Vorbis = new(
        new Dictionary<CdTextField, string>
        {
            [CdTextField.Title] = "TITLE",
            [CdTextField.Performer] = "ARTIST",
            [CdTextField.Songwriter] = "LYRICIST",
            [CdTextField.Composer] = "COMPOSER",
            [CdTextField.Arranger] = "ARRANGER",
            [CdTextField.Genre] = "GENRE",
            [CdTextField.Isrc] = "ISRC",
        },
        "ALBUM",
        "ALBUMARTIST",
        ["BARCODE", "UPC", "EAN"],
        ["LABEL", "ORGANIZATION", "PUBLISHER"]);

    /// <summary>ASF: "Title" and "Author" live in the Content Description object; ARRANGER is not mapped.</summary>
    public static readonly FormatMap Asf = new(
        new Dictionary<CdTextField, string>
        {
            [CdTextField.Title] = AsfAccess.TitleKey,
            [CdTextField.Performer] = AsfAccess.AuthorKey,
            [CdTextField.Songwriter] = "WM/Writer",
            [CdTextField.Composer] = "WM/Composer",
            [CdTextField.Genre] = "WM/Genre",
            [CdTextField.Isrc] = "WM/ISRC",
        },
        "WM/AlbumTitle",
        "WM/AlbumArtist",
        ["WM/Barcode", "WM/UPC"],
        ["WM/Publisher"]);

    /// <summary>Formats without a native mapping: TagLib#'s generic properties.</summary>
    public static readonly FormatMap Generic = new(
        new Dictionary<CdTextField, string>
        {
            [CdTextField.Title] = nameof(Tag.Title),
            [CdTextField.Performer] = nameof(Tag.Performers),
            [CdTextField.Composer] = nameof(Tag.Composers),
            [CdTextField.Genre] = nameof(Tag.Genres),
            [CdTextField.Isrc] = nameof(Tag.ISRC),
        },
        nameof(Tag.Album),
        nameof(Tag.AlbumArtists),
        [],
        [nameof(Tag.Publisher)]);

    /// <summary>Opens the native tag of <paramref name="file"/>. With <paramref name="create"/> false, returns null if the file has none.</summary>
    public static NativeTagAccess? Open(TagLib.File file, bool create)
    {
        switch (file)
        {
            case TagLib.Asf.File:
                return file.GetTag(TagTypes.Asf, create) is TagLib.Asf.Tag asf ? new AsfAccess(asf) : null;
            case TagLib.Flac.File:
            case TagLib.Ogg.File:
                return file.GetTag(TagTypes.Xiph, create) is TagLib.Ogg.XiphComment x ? new XiphAccess(x) : null;
            case TagLib.Mpeg.AudioFile:
            case TagLib.Riff.File:
            case TagLib.Aiff.File:
                return file.GetTag(TagTypes.Id3v2, create) is TagLib.Id3v2.Tag id3 ? new Id3Access(id3) : null;
            default:
                return new GenericAccess(file.Tag);
        }
    }

    /// <summary>
    /// The tag whose pictures are read and written. FLAC keeps pictures in native PICTURE metadata blocks,
    /// not in the Vorbis comment; other formats use the native tag.
    /// </summary>
    public static Tag PictureTag(TagLib.File file, NativeTagAccess access) =>
        file is TagLib.Flac.File ? file.GetTag(TagTypes.FlacMetadata, true) : access.Tag;

    /// <summary>Front cover, else the first picture, else null.</summary>
    public static CoverArt? ReadCover(IPicture[]? pictures)
    {
        if (pictures is null || pictures.Length == 0)
        {
            return null;
        }

        var p = pictures.FirstOrDefault(x => x.Type == PictureType.FrontCover) ?? pictures[0];
        return p.Data is null || p.Data.Count == 0 ? null : new CoverArt(p.Data.Data, p.MimeType ?? "application/octet-stream");
    }

    /// <summary>Replaces (path) or removes (null/"") the front cover, keeping other pictures.</summary>
    public static void WriteCover(Tag tag, string? imagePath)
    {
        var kept = (tag.Pictures ?? []).Where(p => p.Type != PictureType.FrontCover).ToList();
        if (!string.IsNullOrEmpty(imagePath))
        {
            kept.Insert(0, new Picture(imagePath) { Type = PictureType.FrontCover });
        }

        tag.Pictures = [.. kept];
    }

    /// <summary>Joins non-empty values; null if there are none.</summary>
    public static string? Join(IEnumerable<string?>? values)
    {
        if (values is null)
        {
            return null;
        }

        var parts = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToArray();
        return parts.Length == 0 ? null : string.Join(Separator, parts);
    }

    /// <summary>Null for null/empty strings.</summary>
    public static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}

/// <summary>Reads and writes native tag keys of one format. Setting null or "" removes the key.</summary>
internal abstract class NativeTagAccess
{
    protected NativeTagAccess(FormatMap map, Tag tag)
    {
        Map = map;
        Tag = tag;
    }

    public FormatMap Map { get; }

    /// <summary>The native TagLib# tag (also used for generic properties such as Year or Comment).</summary>
    public Tag Tag { get; }

    public abstract string? Get(string key);

    public abstract void Set(string key, string? value);
}

internal sealed class Id3Access(TagLib.Id3v2.Tag tag) : NativeTagAccess(TagMapping.Id3, tag)
{
    private const string TxxxPrefix = "TXXX:";

    private TagLib.Id3v2.Tag Id3 => (TagLib.Id3v2.Tag)Tag;

    public override string? Get(string key)
    {
        if (key.StartsWith(TxxxPrefix, StringComparison.Ordinal))
        {
            return TagMapping.Join(TagLib.Id3v2.UserTextInformationFrame.Get(Id3, key[TxxxPrefix.Length..], false)?.Text);
        }

        if (key == "TCON")
        {
            // TagLib# resolves numeric ID3v1-style genres such as "(17)" to their names.
            return TagMapping.Join(Id3.Genres);
        }

        if (key == "TPE4")
        {
            var (_, tipl) = InvolvedPeople();
            var i = ArrangerIndex(tipl);
            if (i >= 0 && i + 1 < tipl.Length && !string.IsNullOrWhiteSpace(tipl[i + 1]))
            {
                return tipl[i + 1].Trim();
            }
        }

        return TagMapping.Join(TextOf(key));
    }

    public override void Set(string key, string? value)
    {
        value = TagMapping.NullIfEmpty(value);

        if (key.StartsWith(TxxxPrefix, StringComparison.Ordinal))
        {
            Id3.SetUserTextAsString(key[TxxxPrefix.Length..], value, false);
            return;
        }

        if (key == "TPE4")
        {
            var (frame, tipl) = InvolvedPeople();
            var i = ArrangerIndex(tipl);
            if (i >= 0)
            {
                var list = tipl.ToList();
                if (value is null)
                {
                    list.RemoveRange(i, Math.Min(2, list.Count - i));
                }
                else if (i + 1 < list.Count)
                {
                    list[i + 1] = value;
                }
                else
                {
                    list.Add(value);
                }

                SetOrRemove(frame, list.Count == 0 ? null : [.. list]);
                if (value is null)
                {
                    // Clearing ARRANGER must not let a leftover TPE4 resurface on the next read.
                    Id3.RemoveFrames(key);
                }

                return;
            }
        }

        SetOrRemove(key, value is null ? null : [value]);
    }

    private void SetOrRemove(string key, string[]? values)
    {
        if (values is null)
        {
            Id3.RemoveFrames(key);
        }
        else
        {
            Id3.SetTextFrame(key, values);
        }
    }

    private string[] TextOf(string key) => TagLib.Id3v2.TextInformationFrame.Get(Id3, key, false)?.Text ?? [];

    /// <summary>
    /// The involved-people list (role, name, role, name, ...): TIPL (v2.4) or IPLS (v2.3).
    /// ID3v2.3 renders multi-valued text joined by "/", so a single "/"-joined entry is split back.
    /// </summary>
    private (string Frame, string[] List) InvolvedPeople()
    {
        foreach (var frame in (string[])["TIPL", "IPLS"])
        {
            var list = TextOf(frame);
            if (list.Length == 1 && list[0].Contains('/', StringComparison.Ordinal))
            {
                list = list[0].Split('/');
            }

            if (list.Length > 0)
            {
                return (frame, list);
            }
        }

        return ("TIPL", []);
    }

    /// <summary>Index of the "arranger" role inside a TIPL (role, name, role, name, ...) list, or -1.</summary>
    private static int ArrangerIndex(string[] tipl)
    {
        for (var i = 0; i < tipl.Length; i += 2)
        {
            if (string.Equals(tipl[i]?.Trim(), TagMapping.ArrangerRole, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}

internal sealed class XiphAccess(TagLib.Ogg.XiphComment tag) : NativeTagAccess(TagMapping.Vorbis, tag)
{
    private TagLib.Ogg.XiphComment Xiph => (TagLib.Ogg.XiphComment)Tag;

    public override string? Get(string key) => TagMapping.Join(Xiph.GetField(key));

    public override void Set(string key, string? value)
    {
        value = TagMapping.NullIfEmpty(value);
        if (value is null)
        {
            Xiph.RemoveField(key);
        }
        else
        {
            Xiph.SetField(key, value);
        }
    }
}

internal sealed class AsfAccess(TagLib.Asf.Tag tag) : NativeTagAccess(TagMapping.Asf, tag)
{
    public const string TitleKey = "Title";
    public const string AuthorKey = "Author";

    private TagLib.Asf.Tag Asf => (TagLib.Asf.Tag)Tag;

    public override string? Get(string key) => key switch
    {
        TitleKey => TagMapping.NullIfEmpty(Asf.Title),
        AuthorKey => TagMapping.Join(Asf.Performers),
        _ => TagMapping.Join(Asf.GetDescriptorStrings(key)),
    };

    public override void Set(string key, string? value)
    {
        value = TagMapping.NullIfEmpty(value);
        switch (key)
        {
            case TitleKey:
                Asf.Title = value;
                break;
            case AuthorKey:
                Asf.Performers = value is null ? [] : [value];
                break;
            default:
                if (value is null)
                {
                    Asf.RemoveDescriptors(key);
                }
                else
                {
                    Asf.SetDescriptorString(value, key);
                }

                break;
        }
    }
}

/// <summary>Fallback for formats without a native mapping (e.g. MP4): TagLib#'s generic properties.</summary>
internal sealed class GenericAccess(Tag tag) : NativeTagAccess(TagMapping.Generic, tag)
{
    public override string? Get(string key) => key switch
    {
        nameof(Tag.Title) => TagMapping.NullIfEmpty(Tag.Title),
        nameof(Tag.Performers) => TagMapping.Join(Tag.Performers),
        nameof(Tag.Composers) => TagMapping.Join(Tag.Composers),
        nameof(Tag.Genres) => TagMapping.Join(Tag.Genres),
        nameof(Tag.ISRC) => TagMapping.NullIfEmpty(Tag.ISRC),
        nameof(Tag.Album) => TagMapping.NullIfEmpty(Tag.Album),
        nameof(Tag.AlbumArtists) => TagMapping.Join(Tag.AlbumArtists),
        nameof(Tag.Publisher) => TagMapping.NullIfEmpty(Tag.Publisher),
        _ => null,
    };

    public override void Set(string key, string? value)
    {
        value = TagMapping.NullIfEmpty(value);
        string[] list = value is null ? [] : [value];
        switch (key)
        {
            case nameof(Tag.Title): Tag.Title = value; break;
            case nameof(Tag.Performers): Tag.Performers = list; break;
            case nameof(Tag.Composers): Tag.Composers = list; break;
            case nameof(Tag.Genres): Tag.Genres = list; break;
            case nameof(Tag.ISRC): Tag.ISRC = value; break;
            case nameof(Tag.Album): Tag.Album = value; break;
            case nameof(Tag.AlbumArtists): Tag.AlbumArtists = list; break;
            case nameof(Tag.Publisher): Tag.Publisher = value; break;
        }
    }
}
