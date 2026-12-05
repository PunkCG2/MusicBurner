using System.Text;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;

namespace MusicBurner.Core.Tests.CdText;

public class CdTextEncoderTests
{
    private static readonly Encoding Latin1 = Encoding.Latin1;

    private static TrackItem AddTrack(BurnProject p, string title)
    {
        var t = new TrackItem { SourcePath = title + ".flac" };
        t.Own[CdTextField.Title] = title;
        p.Tracks.Add(t);
        return t;
    }

    [Fact]
    public void Encode_LibburnNightcatsExample_MatchesReferencePacksByteForByte()
    {
        // Golden test: libburn doc/cdtext.txt, NIGHTCATS.CUE → 22 packs (block 0, ISO-8859-1, English 0x09).
        var block = CdTextEncoder.Encode(CdTextTestData.NightcatsProject(), new CdTextOptions(LanguageCode: 0x09));

        var actual = CdTextTestData.Packs(block.Packs).Select(Convert.ToHexString).ToArray();
        var expected = CdTextTestData.NightcatsPacks.Select(h => h.Replace(" ", string.Empty, StringComparison.Ordinal)).ToArray();

        actual.Should().Equal(expected);
        block.LanguageCode.Should().Be(0x09);
    }

    [Fact]
    public void Encode_DiscAndTracks_TitlePacksInOrder()
    {
        var block = CdTextEncoder.Encode(CdTextTestData.NochesProject(), new CdTextOptions());
        var packs = CdTextTestData.Packs(block.Packs).ToList();
        var titles = packs.Where(x => x[0] == 0x80).ToList();

        // Sequence counter runs 0,1,2... over the whole block.
        packs.Select(x => (int)x[2]).Should().Equal(Enumerable.Range(0, packs.Count));

        // First pack: "80 00 00 00" + "Noches de ru".
        titles[0][..4].Should().Equal(0x80, 0x00, 0x00, 0x00);
        Latin1.GetString(titles[0], 4, 12).Should().Be("Noches de ru");

        var payload = CdTextTestData.Payload(block.Packs, 0x80);
        var expected = Latin1.GetBytes("Noches de ruta\0Luz de neón\0Carretera vacía\0");
        payload[..expected.Length].Should().Equal(expected);
        payload[expected.Length..].Should().OnlyContain(b => b == 0);

        // Second pack starts with the tail of the disc title (track 0, 12 chars already sent);
        // third pack starts inside track 1's title.
        titles[1][1].Should().Be(0);
        titles[1][3].Should().Be(12);
        titles[2][1].Should().Be(1);
        packs.Should().OnlyContain(x => CdTextCrc.IsValid(x));
    }

    [Fact]
    public void Encode_SameAsPreviousTrack_UsesTab()
    {
        var p = new BurnProject();
        AddTrack(p, "Uno").Own[CdTextField.Performer] = "Los Viajeros";
        AddTrack(p, "Dos").Own[CdTextField.Performer] = "Los Viajeros";

        var block = CdTextEncoder.Encode(p, new CdTextOptions());

        var payload = CdTextTestData.Payload(block.Packs, 0x81);
        var expected = Latin1.GetBytes("\0Los Viajeros\0\t\0");
        payload[..expected.Length].Should().Equal(expected);
        payload[expected.Length..].Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public void Encode_InheritedSameValue_UsesTabForSecondTrack()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Performer] = "Banda";
        AddTrack(p, "Uno");
        AddTrack(p, "Dos");

        var block = CdTextEncoder.Encode(p, new CdTextOptions());

        var payload = CdTextTestData.Payload(block.Packs, 0x81);
        var expected = Latin1.GetBytes("Banda\0Banda\0\t\0");
        payload[..expected.Length].Should().Equal(expected);
    }

    [Fact]
    public void Encode_FieldUsedByOneTrack_AllTracksGetString()
    {
        var p = new BurnProject();
        AddTrack(p, "Uno");
        AddTrack(p, "Dos").Own[CdTextField.Composer] = "Ana";
        AddTrack(p, "Tres");

        var block = CdTextEncoder.Encode(p, new CdTextOptions());

        var payload = CdTextTestData.Payload(block.Packs, 0x83);
        var expected = Latin1.GetBytes("\0\0Ana\0\0");
        payload[..expected.Length].Should().Equal(expected);
        payload[expected.Length..].Should().OnlyContain(b => b == 0);

        // Unused types produce no packs at all.
        CdTextTestData.Packs(block.Packs).Should().NotContain(x => x[0] == 0x82 || x[0] == 0x84 || x[0] == 0x85);
    }

    [Fact]
    public void Encode_Genre_TwoByteCodePlusText()
    {
        var p = CdTextTestData.NochesProject();
        p.Disc.Values[CdTextField.Genre] = "Rock";

        var block = CdTextEncoder.Encode(p, new CdTextOptions());

        var genre = CdTextTestData.Packs(block.Packs).Where(x => x[0] == 0x87).ToList();
        genre.Should().HaveCount(1);
        genre[0][1].Should().Be(0, "genre is disc-only");
        ushort code = GenreCodes.FromText("Rock");
        code.Should().Be(0x0017);
        genre[0][4..12].Should().Equal((byte)(code >> 8), (byte)code, (byte)'R', (byte)'o', (byte)'c', (byte)'k', 0, 0);
    }

    [Fact]
    public void Encode_SizeInfo_ThreePacksAtEnd_LanguageCode0x0A()
    {
        var p = CdTextTestData.NochesProject();
        var block = CdTextEncoder.Encode(p, new CdTextOptions());
        var packs = CdTextTestData.Packs(block.Packs).ToList();
        var size = packs.TakeLast(3).ToList();

        block.LanguageCode.Should().Be(0x0A);
        size.Select(x => x[0]).Should().OnlyContain(t => t == 0x8F);
        size.Select(x => (int)x[1]).Should().Equal(0, 1, 2);
        packs.Take(packs.Count - 3).Should().NotContain(x => x[0] == 0x8F);

        var info = size.SelectMany(x => x[4..16]).ToArray();
        info[0].Should().Be(0x00, "ISO-8859-1");
        info[1].Should().Be(1, "first track");
        info[2].Should().Be(2, "last track");
        info[3].Should().Be(0, "not copyrighted");
        info[4].Should().Be((byte)packs.Count(x => x[0] == 0x80));
        info[19].Should().Be(3, "three 0x8F packs");
        info[20].Should().Be((byte)(packs.Count - 1), "highest sequence number of block 0");
        info[28].Should().Be(0x0A, "Spanish");
    }

    [Fact]
    public void Encode_AsciiOnly_SizeInfoCharacterCodeIsIso88591()
    {
        var block = CdTextEncoder.Encode(CdTextTestData.NochesProject(), new CdTextOptions(AsciiOnly: true));
        var size = CdTextTestData.Packs(block.Packs).First(x => x[0] == 0x8F && x[1] == 0);

        size[4].Should().Be(0x00, "ASCII is a subset of ISO-8859-1, the code players handle best");
    }

    [Fact]
    public void Encode_Iso88591_KeepsAccents()
    {
        var p = new BurnProject();
        AddTrack(p, "Ríos");

        var block = CdTextEncoder.Encode(p, new CdTextOptions());

        var payload = CdTextTestData.Payload(block.Packs, 0x80);
        payload[..6].Should().Equal(0x00, 0x52, 0xED, 0x6F, 0x73, 0x00);
    }

    [Fact]
    public void Encode_AsciiOnly_Transliterates()
    {
        var p = new BurnProject();
        AddTrack(p, "Ríos");

        var block = CdTextEncoder.Encode(p, new CdTextOptions(AsciiOnly: true));

        var payload = CdTextTestData.Payload(block.Packs, 0x80);
        Latin1.GetString(payload, 0, 6).Should().Be("\0Rios\0");
    }

    [Fact]
    public void Encode_UpcAndIsrc_InPackType0x8E_IsrcNeverInherits()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.UpcEan] = "0123456789012";
        p.Disc.Values[CdTextField.Isrc] = "XXXXX0000000";
        AddTrack(p, "Uno").Own[CdTextField.Isrc] = "ESA012400001";
        AddTrack(p, "Dos");

        var block = CdTextEncoder.Encode(p, new CdTextOptions());

        var payload = CdTextTestData.Payload(block.Packs, 0x8E);
        var expected = Latin1.GetBytes("0123456789012\0ESA012400001\0\0");
        payload[..expected.Length].Should().Equal(expected);
        payload[expected.Length..].Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public void Encode_InvalidCodesSkipped_UpcAWrittenAsEan13()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.UpcEan] = "012345678905";
        AddTrack(p, "Uno").Own[CdTextField.Isrc] = "es-a01-24-00001";
        AddTrack(p, "Dos").Own[CdTextField.Isrc] = "NOT-AN-ISRC";

        var block = CdTextEncoder.Encode(p, new CdTextOptions());

        var payload = CdTextTestData.Payload(block.Packs, 0x8E);
        var expected = Latin1.GetBytes("0012345678905\0ESA012400001\0\0");
        payload[..expected.Length].Should().Equal(expected);
        payload[expected.Length..].Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public void Encode_OnlyInvalidCodes_NoCodePacks()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.UpcEan] = "123";
        AddTrack(p, "Uno").Own[CdTextField.Isrc] = "bad";

        var block = CdTextEncoder.Encode(p, new CdTextOptions());

        block.Packs.ToArray().Chunk(18).Should().NotContain(pk => pk[0] == 0x8E);
    }

    [Fact]
    public void Encode_CompatMode_WritesRepeatedTextInFull()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Performer] = "Banda";
        AddTrack(p, "Uno");
        AddTrack(p, "Dos");

        var block = CdTextEncoder.Encode(p, new CdTextOptions(CompatMode: true));

        var payload = CdTextTestData.Payload(block.Packs, 0x81);
        var expected = Latin1.GetBytes("Banda\0Banda\0Banda\0");
        payload[..expected.Length].Should().Equal(expected);
        payload.Should().NotContain(0x09);
    }

    [Fact]
    public void Encode_CompatMode_AlbumTitleAlsoSentAsDiscMessage()
    {
        var p = CdTextTestData.NochesProject();

        var block = CdTextEncoder.Encode(p, new CdTextOptions(CompatMode: true));

        var payload = CdTextTestData.Payload(block.Packs, 0x85);
        var expected = Latin1.GetBytes("Noches de ruta\0\0\0");
        payload[..expected.Length].Should().Equal(expected);
        payload[expected.Length..].Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public void Encode_CompatMode_OwnMessageKept()
    {
        var p = CdTextTestData.NochesProject();
        p.Disc.Values[CdTextField.Message] = "Hola";

        var block = CdTextEncoder.Encode(p, new CdTextOptions(CompatMode: true));

        var payload = CdTextTestData.Payload(block.Packs, 0x85);
        payload[..7].Should().Equal(Latin1.GetBytes("Hola\0\0\0"));
    }

    [Fact]
    public void Encode_CompatMode_DecodesToSameStrings()
    {
        var p = CdTextTestData.NightcatsProject();
        p.Disc.Values[CdTextField.Performer] = "Same";
        foreach (var t in p.Tracks) t.Own.Remove(CdTextField.Performer);

        var decoded = CdTextEncoder.Decode(CdTextEncoder.Encode(p, new CdTextOptions(CompatMode: true)).Packs.Span);

        decoded[(CdTextField.Title, 0)].Should().Be("Joyful Nights");
        decoded[(CdTextField.Message, 0)].Should().Be("Joyful Nights");
        decoded[(CdTextField.Performer, 3)].Should().Be("Same");
    }

    [Fact]
    public void Encode_DiscMessage_TracksGetEmptyMessage()
    {
        var p = CdTextTestData.NochesProject();
        p.Disc.Values[CdTextField.Message] = "Hola";

        var block = CdTextEncoder.Encode(p, new CdTextOptions());

        var payload = CdTextTestData.Payload(block.Packs, 0x85);
        var expected = Latin1.GetBytes("Hola\0\0\0");
        payload[..expected.Length].Should().Equal(expected);
        payload[expected.Length..].Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public void Encode_NoText_ReturnsEmptyBlock()
    {
        var p = new BurnProject();
        p.Tracks.Add(new TrackItem { SourcePath = "a.flac" });

        var block = CdTextEncoder.Encode(p, new CdTextOptions());

        block.Packs.Length.Should().Be(0);
        CdTextEncoder.ToLeadInSectors(block).Should().BeEmpty();
    }

    [Fact]
    public void Encode_Over253TextPacks_Throws()
    {
        var act = () => CdTextEncoder.Encode(CdTextUsageTests.OverfullProject(), new CdTextOptions());

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void LeadInSectors_FourPacksPerSector_SixBitSymbols()
    {
        var block = CdTextEncoder.Encode(CdTextTestData.NochesProject(), new CdTextOptions());
        int packCount = block.Packs.Length / 18;

        var sectors = CdTextEncoder.ToLeadInSectors(block);

        sectors.Length.Should().BeGreaterThan(0);
        (sectors.Length % 96).Should().Be(0);
        sectors.Should().OnlyContain(b => (b & 0xC0) == 0);
        // Whole repetitions of the block, padded only by repeating it.
        ((sectors.Length / 24) % packCount).Should().Be(0);
    }

    [Fact]
    public void LeadInSectors_LibburnCookbookVector_SplitsTo24Symbols()
    {
        // libburn doc/cookbook.txt ("If CD-TEXT shall be written into Lead-in"):
        //   8F 00 2A 00 01 01 03 00 06 05 04 05 07 06 01 02 48 65
        // becomes
        //   23 30 00 2A 00 00 04 01 00 30 00 06 01 10 10 05 01 30 18 01 00 24 21 25
        // https://dev.lovelyhq.com/libburnia/libburn/raw/branch/master/doc/cookbook.txt
        var pack = CdTextTestData.Hex("8F 00 2A 00 01 01 03 00 06 05 04 05 07 06 01 02 48 65");
        var expected = CdTextTestData.Hex("23 30 00 2A 00 00 04 01 00 30 00 06 01 10 10 05 01 30 18 01 00 24 21 25");

        var sectors = CdTextEncoder.ToLeadInSectors(new CdTextBlock(0x09, pack));

        // One pack → repeated 4 times to fill one 96-byte sector.
        sectors.Length.Should().Be(96);
        for (int i = 0; i < 4; i++)
        {
            sectors[(i * 24)..((i + 1) * 24)].Should().Equal(expected);
        }
    }

    [Fact]
    public void LeadInSectors_SixPacks_RepeatsBlockTwice()
    {
        var packs = CdTextTestData.NightcatsBytes()[..(6 * 18)];

        var sectors = CdTextEncoder.ToLeadInSectors(new CdTextBlock(0x09, packs));

        sectors.Length.Should().Be(12 * 24);
        sectors[..(6 * 24)].Should().Equal(sectors[(6 * 24)..]);
    }

    [Fact]
    public void Decode_RoundTrip_ReturnsSameStrings()
    {
        var p = CdTextTestData.NochesProject();
        p.Disc.Values[CdTextField.Performer] = "Banda";
        p.Disc.Values[CdTextField.Genre] = "Rock";
        p.Disc.Values[CdTextField.Message] = "Hola";
        p.Disc.Values[CdTextField.UpcEan] = "0123456789012";
        p.Tracks[0].Own[CdTextField.Isrc] = "ESA012400001";
        p.Tracks[1].Own[CdTextField.Composer] = "Ana";

        var block = CdTextEncoder.Encode(p, new CdTextOptions());
        var decoded = CdTextEncoder.Decode(block.Packs.Span);

        decoded.Should().BeEquivalentTo(new Dictionary<(CdTextField, int), string>
        {
            [(CdTextField.Title, 0)] = "Noches de ruta",
            [(CdTextField.Title, 1)] = "Luz de neón",
            [(CdTextField.Title, 2)] = "Carretera vacía",
            [(CdTextField.Performer, 0)] = "Banda",
            [(CdTextField.Performer, 1)] = "Banda",
            [(CdTextField.Performer, 2)] = "Banda",
            [(CdTextField.Composer, 2)] = "Ana",
            [(CdTextField.Message, 0)] = "Hola",
            [(CdTextField.Genre, 0)] = "Rock",
            [(CdTextField.UpcEan, 0)] = "0123456789012",
            [(CdTextField.Isrc, 1)] = "ESA012400001",
        });
    }

    [Fact]
    public void Decode_LibburnNightcatsPacks_ReturnsTexts()
    {
        var decoded = CdTextEncoder.Decode(CdTextTestData.NightcatsBytes());

        decoded[(CdTextField.Title, 0)].Should().Be("Joyful Nights");
        decoded[(CdTextField.Title, 3)].Should().Be("Mee Owwww");
        decoded[(CdTextField.Performer, 2)].Should().Be("Catwalk Beauties");
        decoded[(CdTextField.Songwriter, 3)].Should().Be("Mia Kitten");
        decoded[(CdTextField.UpcEan, 0)].Should().Be("1234567890123");
        decoded[(CdTextField.Isrc, 2)].Should().Be("XYBLG1100005");
        decoded.Should().NotContainKey((CdTextField.Performer, 0));
    }

    [Fact]
    public void Decode_RepeatedAndCorruptPacks_DeduplicatesAndSkipsBadCrc()
    {
        var once = CdTextTestData.NightcatsBytes();
        var twice = once.Concat(once).ToArray();
        twice[5] ^= 0xFF; // corrupt first copy of pack 0; the second copy still carries it

        var decoded = CdTextEncoder.Decode(twice);

        decoded[(CdTextField.Title, 0)].Should().Be("Joyful Nights");
        decoded[(CdTextField.Title, 1)].Should().Be("Song of Joy");
    }

    [Fact]
    public void Decode_SequenceGap_StopsThatTypeWithoutMergingStrings()
    {
        // Drop pack seq 2 (0x80, "y Humpty Dum"): titles after the gap must not be glued to "Song of Jo".
        var packs = CdTextTestData.NightcatsPacks.Where((_, i) => i != 2).SelectMany(CdTextTestData.Hex).ToArray();

        var decoded = CdTextEncoder.Decode(packs);

        decoded[(CdTextField.Title, 0)].Should().Be("Joyful Nights");
        decoded.Should().NotContainKey((CdTextField.Title, 1));
        decoded.Should().NotContainKey((CdTextField.Title, 2));
        decoded.Should().NotContainKey((CdTextField.Title, 3));
        decoded[(CdTextField.Performer, 1)].Should().Be("Felix and The Purrs");
        decoded[(CdTextField.Isrc, 3)].Should().Be("XYBLG1100006");
    }

    [Fact]
    public void Decode_FirstPackOfTypeLost_DropsPartialString()
    {
        // Drop pack seq 5 (first 0x81 pack): seq 6 starts mid-way through track 1's performer.
        var packs = CdTextTestData.NightcatsPacks.Where((_, i) => i != 5).SelectMany(CdTextTestData.Hex).ToArray();

        var decoded = CdTextEncoder.Decode(packs);

        decoded.Should().NotContainKey((CdTextField.Performer, 1));
        decoded[(CdTextField.Performer, 2)].Should().Be("Catwalk Beauties");
        decoded[(CdTextField.Performer, 3)].Should().Be("Mia Kitten");
        decoded[(CdTextField.Title, 1)].Should().Be("Song of Joy");
    }
}
