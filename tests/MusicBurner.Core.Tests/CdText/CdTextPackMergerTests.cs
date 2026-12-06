using System.Buffers.Binary;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;

namespace MusicBurner.Core.Tests.CdText;

public class CdTextPackMergerTests
{
    private static CdTextBlock Block()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Title] = "Noches de ruta";
        p.Disc.Values[CdTextField.Performer] = "Los Viajeros";
        foreach (var title in new[] { "Uno", "Dos", "Tres" })
        {
            var t = new TrackItem { SourcePath = title + ".flac" };
            t.Own[CdTextField.Title] = title;
            p.Tracks.Add(t);
        }

        return CdTextEncoder.Encode(p, new CdTextOptions(LanguageCode: 0x09));
    }

    private static byte[] Corrupt(byte[] packs, int pack)
    {
        var copy = packs.ToArray();
        copy[(pack * CdTextEncoder.PackSize) + 6] ^= 0x40;
        return copy;
    }

    [Fact]
    public void Add_BadPackInOneReadOnly_RecoveredFromTheOther()
    {
        var packs = Block().Packs.ToArray();
        var m = new CdTextPackMerger();

        var s1 = m.Add(Corrupt(packs, 1));
        m.BadCrcSequences.Should().Equal(1);
        var s2 = m.Add(packs);

        s1.Packs.Should().Be(packs.Length / 18);
        s1.BadCrc.Should().Be(1);
        s1.ValidSequences.Should().NotContain(1);
        s2.BadCrc.Should().Be(0);
        m.Reads.Should().Be(2);
        m.BadCrcSequences.Should().BeEmpty();
        m.MergedPacks().Should().Equal(packs);
        m.Decode().Should().BeEquivalentTo(CdTextEncoder.Decode(packs));
    }

    [Fact]
    public void Add_KeepsTheFirstValidPackPerSequence()
    {
        var packs = Block().Packs.ToArray();
        var other = packs.ToArray();
        other[5] ^= 0x01;
        CdTextCrc.Apply(other.AsSpan(0, 18));
        var m = new CdTextPackMerger();

        m.Add(packs);
        m.Add(other);

        m.MergedPacks().Should().Equal(packs);
    }

    [Fact]
    public void Format5Packs_StripsHeaderAndClampsLength()
    {
        CdTextPackMerger.Format5Packs([0, 2, 0, 0]).Length.Should().Be(0);
        var reply = new byte[4 + 36 + 10];
        BinaryPrimitives.WriteUInt16BigEndian(reply, 2 + 36);
        CdTextPackMerger.Format5Packs(reply).Length.Should().Be(36);
        BinaryPrimitives.WriteUInt16BigEndian(reply, 0xFFFF);
        CdTextPackMerger.Format5Packs(reply).Length.Should().Be(46);
    }

    [Fact]
    public void SizeInfo_ReadsCharacterCodeAndLanguage()
    {
        var packs = Block().Packs.ToArray();
        var n = packs.Length / 18;

        var info = CdTextPackMerger.ReadSizeInfo(packs);

        info.Should().Be(new CdTextSizeInfo(0x00, 1, 3, (byte)(n - 1), 0x09));
        CdTextPackMerger.ReadSizeInfo(Corrupt(packs, n - 1)).Should().BeNull("all three SIZE_INFO packs are needed");
    }

    [Fact]
    public void IsUsable_RejectsOtherBlocksAndDoubleByte()
    {
        var pack = Block().Packs[..18].ToArray();
        CdTextPackMerger.IsUsable(pack).Should().BeTrue();
        pack[3] |= 0x10; // block 1
        CdTextCrc.Apply(pack);
        CdTextPackMerger.IsUsable(pack).Should().BeFalse();
    }
}
