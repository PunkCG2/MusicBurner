using MusicBurner.Core.Model;

namespace MusicBurner.Core.Tests.CdText;

/// <summary>Reference data shared by the CD-Text tests.</summary>
internal static class CdTextTestData
{
    /// <summary>
    /// The 22 text packs that libburn (cdrskin) produces for its NIGHTCATS.CUE example.
    /// Source: libburn doc/cdtext.txt, section "CDRWIN cue sheet files",
    /// https://dev.lovelyhq.com/libburnia/libburn/raw/branch/master/doc/cdtext.txt
    /// (ASCII columns of that listing converted to hex; CRC bytes copied verbatim).
    /// </summary>
    public static readonly string[] NightcatsPacks =
    [
        "80 00 00 00 4A 6F 79 66 75 6C 20 4E 69 67 68 74 F0 F7",
        "80 00 01 0C 73 00 53 6F 6E 67 20 6F 66 20 4A 6F 43 1C",
        "80 01 02 0A 79 00 48 75 6D 70 74 79 20 44 75 6D 43 F9",
        "80 02 03 0A 70 74 79 00 4D 65 65 20 4F 77 77 77 24 72",
        "80 03 04 08 77 00 00 00 00 00 00 00 00 00 00 00 6E AF",
        "81 00 05 00 00 46 65 6C 69 78 20 61 6E 64 20 54 4D 51",
        "81 01 06 0B 68 65 20 50 75 72 72 73 00 43 61 74 A7 40",
        "81 02 07 03 77 61 6C 6B 20 42 65 61 75 74 69 65 59 80",
        "81 02 08 0F 73 00 4D 69 61 20 4B 69 74 74 65 6E 30 C9",
        "81 03 09 0A 00 00 00 00 00 00 00 00 00 00 00 00 AD 19",
        "82 00 0A 00 00 46 72 69 65 64 72 69 63 68 20 53 70 8F",
        "82 01 0B 0B 63 68 69 6C 6C 65 72 00 4D 6F 74 68 33 43",
        "82 02 0C 04 65 72 20 47 6F 6F 73 65 00 4D 69 61 D6 F5",
        "82 03 0D 03 20 4B 69 74 74 65 6E 00 00 00 00 00 F5 83",
        "8E 00 0E 00 31 32 33 34 35 36 37 38 39 30 31 32 92 3E",
        "8E 00 0F 0C 33 00 58 59 42 4C 47 31 31 30 31 32 C0 2B",
        "8E 01 10 0A 33 34 00 58 59 42 4C 47 31 31 30 30 BB B3",
        "8E 02 11 09 30 30 35 00 58 59 42 4C 47 31 31 30 F3 BF",
        "8E 03 12 08 30 30 30 36 00 00 00 00 00 00 00 00 5B 5C",
        "8F 00 13 00 00 01 03 00 05 05 04 00 00 00 00 00 9B FE",
        "8F 01 14 00 00 00 00 00 00 00 05 03 15 00 00 00 11 0B",
        "8F 02 15 00 00 00 00 00 09 00 00 00 00 00 00 00 DA 77",
    ];

    public static byte[] Hex(string s) => Convert.FromHexString(s.Replace(" ", string.Empty, StringComparison.Ordinal));

    public static byte[] NightcatsBytes() => NightcatsPacks.SelectMany(Hex).ToArray();

    /// <summary>The NIGHTCATS.CUE content expressed as a <see cref="BurnProject"/>.</summary>
    public static BurnProject NightcatsProject()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Title] = "Joyful Nights";
        p.Disc.Values[CdTextField.UpcEan] = "1234567890123";
        AddTrack(p, "Song of Joy", "Felix and The Purrs", "Friedrich Schiller", "XYBLG1101234");
        AddTrack(p, "Humpty Dumpty", "Catwalk Beauties", "Mother Goose", "XYBLG1100005");
        AddTrack(p, "Mee Owwww", "Mia Kitten", "Mia Kitten", "XYBLG1100006");
        return p;
    }

    private static void AddTrack(BurnProject p, string title, string performer, string songwriter, string isrc)
    {
        var t = new TrackItem { SourcePath = title + ".flac" };
        t.Own[CdTextField.Title] = title;
        t.Own[CdTextField.Performer] = performer;
        t.Own[CdTextField.Songwriter] = songwriter;
        t.Own[CdTextField.Isrc] = isrc;
        p.Tracks.Add(t);
    }

    /// <summary>Project from the brief: "Noches de ruta" with two tracks.</summary>
    public static BurnProject NochesProject()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Title] = "Noches de ruta";
        foreach (var title in new[] { "Luz de neón", "Carretera vacía" })
        {
            var t = new TrackItem { SourcePath = title + ".flac" };
            t.Own[CdTextField.Title] = title;
            p.Tracks.Add(t);
        }

        return p;
    }

    public static IEnumerable<byte[]> Packs(ReadOnlyMemory<byte> packs)
    {
        var bytes = packs.ToArray();
        for (int i = 0; i + 18 <= bytes.Length; i += 18)
        {
            yield return bytes[i..(i + 18)];
        }
    }

    /// <summary>Concatenated payload (bytes 4..15) of all packs of <paramref name="type"/>.</summary>
    public static byte[] Payload(ReadOnlyMemory<byte> packs, byte type) =>
        Packs(packs).Where(x => x[0] == type).SelectMany(x => x[4..16]).ToArray();
}
