using System.Buffers.Binary;

namespace MusicBurner.Tags.Tests;

/// <summary>
/// Builds tiny but structurally valid, untagged audio files in-test (no encoder needed).
/// The audio payload is silence/zeros; TagLib# only needs valid container headers.
/// </summary>
internal static class AudioFixtures
{
    /// <summary>MP3: ten MPEG-1 Layer III frames (128 kbit/s, 44.1 kHz, 417 bytes each), no tags.</summary>
    public static string CreateMp3(string dir, string name = "a.mp3")
    {
        const int frameLength = 417;
        var bytes = new byte[frameLength * 10];
        for (var i = 0; i < 10; i++)
        {
            var o = i * frameLength;
            bytes[o] = 0xFF;
            bytes[o + 1] = 0xFB;
            bytes[o + 2] = 0x90;
            bytes[o + 3] = 0x00;
        }

        return Write(dir, name, bytes);
    }

    /// <summary>FLAC: "fLaC" + STREAMINFO (44.1 kHz, stereo, 16 bit, 1 s) + a dummy frame sync.</summary>
    public static string CreateFlac(string dir, string name = "a.flac")
    {
        using var ms = new MemoryStream();
        ms.Write("fLaC"u8);
        ms.Write([0x80, 0x00, 0x00, 0x22]); // last block, STREAMINFO, length 34
        Span<byte> info = stackalloc byte[34];
        BinaryPrimitives.WriteUInt16BigEndian(info[0..], 4096);
        BinaryPrimitives.WriteUInt16BigEndian(info[2..], 4096);
        // min/max frame size (3 + 3 bytes) left as 0 = unknown.
        ulong packed = (44100UL << 44) | (1UL << 41) | (15UL << 36) | 44100UL;
        BinaryPrimitives.WriteUInt64BigEndian(info[10..], packed);
        // MD5 (16 bytes) left as 0.
        ms.Write(info);
        ms.Write([0xFF, 0xF8, 0x69, 0x08]);
        ms.Write(new byte[60]);
        return Write(dir, name, ms.ToArray());
    }

    /// <summary>WMA/ASF: Header object (File Properties + Header Extension) followed by an empty Data object.</summary>
    public static string CreateWma(string dir, string name = "a.wma")
    {
        var fileId = Guid.Parse("11111111-2222-3333-4444-555555555555");

        using var fileProps = new MemoryStream();
        WriteGuid(fileProps, "8CABDCA1-A947-11CF-8EE4-00C00C205365");
        WriteU64(fileProps, 104);
        fileProps.Write(fileId.ToByteArray());
        WriteU64(fileProps, 0); // file size (patched below is unnecessary for TagLib)
        WriteU64(fileProps, 0); // creation date
        WriteU64(fileProps, 0); // data packets count
        WriteU64(fileProps, 10_000_000); // play duration (100 ns)
        WriteU64(fileProps, 10_000_000); // send duration
        WriteU64(fileProps, 0); // preroll
        WriteU32(fileProps, 2); // flags: seekable
        WriteU32(fileProps, 0); // min packet size
        WriteU32(fileProps, 0); // max packet size
        WriteU32(fileProps, 0); // max bitrate

        using var headerExt = new MemoryStream();
        WriteGuid(headerExt, "5FBF03B5-A92E-11CF-8EE3-00C00C205365");
        WriteU64(headerExt, 46);
        WriteGuid(headerExt, "ABD3D211-A9BA-11CF-8EE6-00C00C205365");
        WriteU16(headerExt, 6);
        WriteU32(headerExt, 0);

        using var ms = new MemoryStream();
        WriteGuid(ms, "75B22630-668E-11CF-A6D9-00AA0062CE6C");
        WriteU64(ms, (ulong)(30 + fileProps.Length + headerExt.Length));
        WriteU32(ms, 2);
        ms.WriteByte(0x01);
        ms.WriteByte(0x02);
        fileProps.WriteTo(ms);
        headerExt.WriteTo(ms);

        WriteGuid(ms, "75B22636-668E-11CF-A6D9-00AA0062CE6C"); // Data object
        WriteU64(ms, 50);
        ms.Write(fileId.ToByteArray());
        WriteU64(ms, 0);
        WriteU16(ms, 0x0101);
        return Write(dir, name, ms.ToArray());
    }

    /// <summary>WAV: RIFF/WAVE, PCM 44.1 kHz stereo 16 bit, 100 frames of silence.</summary>
    public static string CreateWav(string dir, string name = "a.wav")
    {
        const int dataSize = 400;
        using var ms = new MemoryStream();
        ms.Write("RIFF"u8);
        WriteU32(ms, 4 + 8 + 16 + 8 + dataSize);
        ms.Write("WAVE"u8);
        ms.Write("fmt "u8);
        WriteU32(ms, 16);
        WriteU16(ms, 1);
        WriteU16(ms, 2);
        WriteU32(ms, 44100);
        WriteU32(ms, 176400);
        WriteU16(ms, 4);
        WriteU16(ms, 16);
        ms.Write("data"u8);
        WriteU32(ms, dataSize);
        ms.Write(new byte[dataSize]);
        return Write(dir, name, ms.ToArray());
    }

    private static string Write(string dir, string name, byte[] bytes)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void WriteGuid(Stream s, string guid) => s.Write(Guid.Parse(guid).ToByteArray());

    private static void WriteU64(Stream s, ulong v)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(b, v);
        s.Write(b);
    }

    private static void WriteU32(Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        s.Write(b);
    }

    private static void WriteU16(Stream s, ushort v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, v);
        s.Write(b);
    }
}

/// <summary>Per-test temporary directory.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mb-tags-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
