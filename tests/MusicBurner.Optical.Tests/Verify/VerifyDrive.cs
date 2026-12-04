using System.Buffers.Binary;
using MusicBurner.Core.Audio;
using MusicBurner.Core.Layout;

namespace MusicBurner.Optical.Tests.Verify;

/// <summary>PCM image backed by a byte array (s16le stereo, frame 0 = LBA −150).</summary>
internal sealed class ArrayPcmImage(byte[] pcm) : IPcmImage
{
    public byte[] Pcm { get; } = pcm;

    public long TotalFrames => Pcm.Length / 4;

    public int Read(long frameOffset, Span<byte> dest)
    {
        var frames = Math.Clamp(TotalFrames - frameOffset, 0, dest.Length / 4);
        var n = (int)frames * 4;
        if (n > 0)
        {
            Pcm.AsSpan((int)(frameOffset * 4), n).CopyTo(dest);
        }

        return n;
    }
}

/// <summary>
/// Simulated drive holding a burned disc: serves READ CD from a PCM image shifted by a read offset (read sample k =
/// image sample k + offset), READ TOC format 0 from the layout, optional C2 pointers (feature 001Eh), altered,
/// C2-flagged and unreadable sectors.
/// </summary>
internal sealed class VerifyDrive(DiscLayout layout, byte[] pcm)
{
    public const int Spf = 588;

    public DiscLayout Layout { get; } = layout;

    public byte[] Pcm { get; } = pcm;

    public int ReadOffset { get; init; }

    public bool C2Feature { get; init; }

    public HashSet<long> AlteredSectors { get; } = [];

    public HashSet<long> C2Sectors { get; } = [];

    public HashSet<long> UnreadableSectors { get; } = [];

    /// <summary>Sense key returned for <see cref="UnreadableSectors"/> (3 = MEDIUM ERROR).</summary>
    public byte UnreadableKey { get; init; } = 3;

    /// <summary>A READ CD covering one of these sectors transfers only the sectors before it.</summary>
    public HashSet<long> ShortSectors { get; } = [];

    /// <summary>Feature 001Eh claims CD-Text read support (byte 4 bit 0).</summary>
    public bool CdTextReadFeature { get; init; } = true;

    /// <summary>READ CD with C2 pointers fails with ILLEGAL REQUEST 24/00 although 001Eh claims C2.</summary>
    public bool RejectC2 { get; init; }

    /// <summary>
    /// Every sector reads back as the drive's error concealment of an undecodable disc (seen on real hardware): one
    /// constant non-zero stereo sample, with every C2 bit set when C2 pointers are requested.
    /// </summary>
    public bool Garbage { get; init; }

    /// <summary>Layout: <paramref name="count"/> tracks of 100 sectors each, track 1 with a 150-sector pregap.</summary>
    public static DiscLayout Tracks(int count) => new(
        Enumerable.Range(0, count)
                  .Select(i => new TrackLayout(i + 1, i == 0 ? -150 : i * 100, i * 100, (i + 1) * 100, (i * 100 + 150) * Spf, null))
                  .ToList(),
        count * 100, null);

    /// <summary>Layout: track 1 [−150, 100), track 2 [100, 200), track 3 [200, 300); lead-out 300.</summary>
    public static DiscLayout ThreeTracks() => new(
    [
        new TrackLayout(1, -150, 0, 100, 150 * Spf, null),
        new TrackLayout(2, 100, 100, 200, 250 * Spf, null),
        new TrackLayout(3, 200, 200, 300, 350 * Spf, null),
    ], 300, null);

    /// <summary>Full image for <paramref name="l"/>: pregap silent, then deterministic noise in every track whose
    /// number is not in <paramref name="silentTracks"/>; the first <paramref name="leadingSilenceSectors"/> sectors of
    /// the program area are silent too.</summary>
    public static byte[] Image(DiscLayout l, int leadingSilenceSectors = 2, params int[] silentTracks)
    {
        var pcm = new byte[(l.LeadOutLba + 150) * Spf * 4];
        var rnd = new Random(1234);
        foreach (var t in l.Tracks)
        {
            if (silentTracks.Contains(t.Number))
            {
                continue;
            }

            var from = Math.Max(t.Index1Lba, leadingSilenceSectors);
            var span = pcm.AsSpan((int)((from + 150) * Spf * 4), (int)((t.EndLba - from) * Spf * 4));
            rnd.NextBytes(span);
        }

        return pcm;
    }

    public FakeTransport Transport()
    {
        var t = new FakeTransport();
        t.On(c => c[0] == 0x43 && (c[2] & 0x0F) == 0, _ => FakeResponse.Data(Toc(Layout)));
        t.On(c => c[0] == 0x46, _ => FakeResponse.Data(Feature1E(C2Feature, CdTextReadFeature)));
        t.On(c => c[0] == 0xBE, ReadCd);
        return t;
    }

    /// <summary>READ TOC format 0 (LBA) for <paramref name="l"/>, with an optional per-track start adjustment.</summary>
    public static byte[] Toc(DiscLayout l, Func<TrackLayout, long>? start = null)
    {
        var n = l.Tracks.Count + 1;
        var r = new byte[4 + 8 * n];
        BinaryPrimitives.WriteUInt16BigEndian(r, (ushort)(r.Length - 2));
        r[2] = (byte)l.Tracks[0].Number;
        r[3] = (byte)l.Tracks[^1].Number;
        for (var i = 0; i < n; i++)
        {
            var d = r.AsSpan(4 + 8 * i);
            d[1] = 0x10; // ADR 1, audio
            d[2] = i < l.Tracks.Count ? (byte)l.Tracks[i].Number : (byte)0xAA;
            var lba = i < l.Tracks.Count ? (start ?? (t => t.Index1Lba))(l.Tracks[i]) : l.LeadOutLba;
            BinaryPrimitives.WriteInt32BigEndian(d[4..], (int)lba);
        }

        return r;
    }

    /// <summary>GET CONFIGURATION reply carrying the CD Read feature 001Eh.</summary>
    public static byte[] Feature1E(bool c2, bool cdText = true)
    {
        var flags = (byte)((c2 ? 0x02 : 0) | (cdText ? 0x01 : 0));
        byte[] r = [0, 0, 0, 12, 0, 0, 0, 0x09, 0x00, 0x1E, 0x0B, 0x04, flags, 0, 0, 0];
        return r;
    }

    private FakeResponse ReadCd(FakeCall call)
    {
        var lba = BinaryPrimitives.ReadInt32BigEndian(call.Cdb.AsSpan(2));
        var count = (call.Cdb[6] << 16) | (call.Cdb[7] << 8) | call.Cdb[8];
        var c2 = (call.Cdb[9] & 0x02) != 0;
        if (c2 && RejectC2)
        {
            return FakeResponse.Check(5, 0x24, 0x00);
        }

        var size = 2352 + (c2 ? 294 : 0);
        var data = new byte[count * size];
        for (var s = 0; s < count; s++)
        {
            long sector = lba + s;
            if (UnreadableSectors.Contains(sector))
            {
                return FakeResponse.Check(UnreadableKey, UnreadableKey == 3 ? (byte)0x11 : (byte)0x00, 0x00);
            }

            if (ShortSectors.Contains(sector))
            {
                return FakeResponse.Data(data[..(s * size)]);
            }

            var dest = data.AsSpan(s * size, 2352);
            if (Garbage)
            {
                for (var i = 0; i < 2352; i += 4)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(dest[i..], 0x1ACE3D1B);
                }

                if (c2)
                {
                    data.AsSpan(s * size + 2352, 294).Fill(0xFF);
                }

                continue;
            }

            var src = ((sector + 150) * Spf + ReadOffset) * 4;
            for (var i = 0; i < 2352; i++)
            {
                var pos = src + i;
                dest[i] = pos >= 0 && pos < Pcm.Length ? Pcm[pos] : (byte)0;
            }

            if (AlteredSectors.Contains(sector))
            {
                dest[1000] ^= 0x5A;
            }

            if (c2 && C2Sectors.Contains(sector))
            {
                data[s * size + 2352 + 7] = 0x80;
            }
        }

        return FakeResponse.Data(data);
    }
}
