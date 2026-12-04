using System.Buffers.Binary;

namespace MusicBurner.Audio;

/// <summary>
/// Detects Windows Media DRM in an ASF (WMA) file by looking for an encryption object
/// among the children of the ASF Header Object. FFmpeg would otherwise "decode" DRM content to noise.
/// </summary>
public static class AsfDrmDetector
{
    /// <summary>ASF Header Object.</summary>
    public static readonly Guid HeaderObject = new("75B22630-668E-11CF-A6D9-00AA0062CE6C");

    /// <summary>Content Encryption Object (WM DRM v1).</summary>
    public static readonly Guid ContentEncryptionObject = new("2211B3FB-BD23-11D2-B4B7-00A0C955FC6E");

    /// <summary>Extended Content Encryption Object (WM DRM v7 and later).</summary>
    public static readonly Guid ExtendedContentEncryptionObject = new("298AE614-2622-4C17-B935-DAE07EE9289C");

    private const int ObjectHeaderSize = 24;   // GUID + QWORD size.
    private const int HeaderObjectSize = 30;   // + DWORD child count + 2 reserved bytes.

    /// <summary>True if <paramref name="data"/> starts with an ASF header that carries an encryption object.</summary>
    public static bool IsDrmProtected(ReadOnlySpan<byte> data)
    {
        using var s = new MemoryStream(data.ToArray(), writable: false);
        return IsDrmProtected(s);
    }

    /// <summary>Checks the file at <paramref name="path"/>; false for non-ASF files.</summary>
    public static bool IsDrmProtected(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
        return IsDrmProtected(s);
    }

    /// <summary>Walks the header objects of a seekable stream positioned at the start of the file.</summary>
    public static bool IsDrmProtected(Stream s)
    {
        ArgumentNullException.ThrowIfNull(s);
        Span<byte> buf = stackalloc byte[HeaderObjectSize];
        if (s.ReadAtLeast(buf, HeaderObjectSize, throwOnEndOfStream: false) < HeaderObjectSize
            || new Guid(buf[..16]) != HeaderObject)
        {
            return false;
        }

        var headerSize = BinaryPrimitives.ReadUInt64LittleEndian(buf[16..]);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(buf[24..]);
        var end = (long)Math.Min(headerSize, (ulong)s.Length);
        long pos = HeaderObjectSize;
        var obj = buf[..ObjectHeaderSize];
        for (uint i = 0; i < count && pos + ObjectHeaderSize <= end; i++)
        {
            s.Position = pos;
            if (s.ReadAtLeast(obj, ObjectHeaderSize, throwOnEndOfStream: false) < ObjectHeaderSize)
            {
                break;
            }

            var id = new Guid(obj[..16]);
            if (id == ContentEncryptionObject || id == ExtendedContentEncryptionObject)
            {
                return true;
            }

            var size = BinaryPrimitives.ReadUInt64LittleEndian(obj[16..]);
            if (size < ObjectHeaderSize || size > (ulong)(end - pos))
            {
                break;
            }

            pos += (long)size;
        }

        return false;
    }
}
