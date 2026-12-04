using System.Text;

namespace MusicBurner.Core.CdText;

/// <summary>
/// CD-Text genre codes (pack type 0x87, 2-byte big-endian code). List from libburn doc/cdtext.txt
/// (learned from libcdio, confirmed by Sony's CD-Text documentation).
/// </summary>
public static class GenreCodes
{
    /// <summary>"Not Used".</summary>
    public const ushort NotUsed = 0x0000;

    /// <summary>"Not Defined": used when the tag text matches no CD-Text genre.</summary>
    public const ushort NotDefined = 0x0001;

    private static readonly string[] Names =
    [
        "Not Used", "Not Defined", "Adult Contemporary", "Alternative Rock", "Childrens Music",
        "Classical", "Contemporary Christian", "Country", "Dance", "Easy Listening", "Erotic",
        "Folk", "Gospel", "Hip Hop", "Jazz", "Latin", "Musical", "New Age", "Opera", "Operetta",
        "Pop Music", "Rap", "Reggae", "Rock Music", "Rhythm & Blues", "Sound Effects",
        "Spoken Word", "World Music",
    ];

    // Extra aliases (normalized form) for common tag spellings.
    private static readonly (string Alias, ushort Code)[] Aliases =
    [
        ("alternative", 0x0003), ("altrock", 0x0003), ("alternrock", 0x0003),
        ("childrens", 0x0004), ("children", 0x0004), ("kids", 0x0004),
        ("classic", 0x0005),
        ("christian", 0x0006),
        ("hiphop", 0x000D),
        ("showtunes", 0x0010),
        ("pop", 0x0014),
        ("rock", 0x0017),
        ("randb", 0x0018), ("rnb", 0x0018), ("rhythmandblues", 0x0018),
        ("soundeffect", 0x0019), ("soundclip", 0x0019),
        ("speech", 0x001A),
        ("world", 0x001B),
    ];

    private static readonly Dictionary<string, ushort> Lookup = BuildLookup();

    /// <summary>Maps a free-text genre (tag value) to its CD-Text code; <see cref="NotDefined"/> if no match.</summary>
    public static ushort FromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return NotDefined;
        }

        return Lookup.TryGetValue(Normalize(text), out var code) ? code : NotDefined;
    }

    /// <summary>English name of a code from the CD-Text list, or null if the code is outside it.</summary>
    public static string? NameOf(ushort code) => code < Names.Length ? Names[code] : null;

    private static Dictionary<string, ushort> BuildLookup()
    {
        var d = new Dictionary<string, ushort>(StringComparer.Ordinal);
        for (int i = 2; i < Names.Length; i++)
        {
            d[Normalize(Names[i])] = (ushort)i;
        }

        d[Normalize(Names[NotDefined])] = NotDefined;
        foreach (var (alias, code) in Aliases)
        {
            d.TryAdd(alias, code);
        }

        return d;
    }

    // Lower-case ASCII letters and digits only; '&' reads as "and"; accents and punctuation dropped.
    private static string Normalize(string s)
    {
        var (ascii, _) = Transliterator.ToCharset(s, asciiOnly: true);
        var sb = new StringBuilder(ascii.Length);
        foreach (char c in ascii)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
            else if (c == '&')
            {
                sb.Append("and");
            }
        }

        return sb.ToString();
    }
}
