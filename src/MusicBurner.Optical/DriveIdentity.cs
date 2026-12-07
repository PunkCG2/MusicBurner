using System.Text;

namespace MusicBurner.Optical;

/// <summary>
/// A drive's identity from INQUIRY data: bytes 8–15 vendor, 16–31 product, 32–35 revision (firmware), ASCII, trimmed of
/// spaces and NULs. The one parser for the burn's drive flags and the rip's read offset and log.
/// </summary>
public sealed record DriveIdentity(string Vendor, string Product, string Revision)
{
    /// <summary>"vendor product", for display and the rip log.</summary>
    public string Name => string.Join(' ', new[] { Vendor, Product }.Where(s => s.Length > 0));

    /// <summary>
    /// <c>vendor|product</c>: one key per drive model, every firmware included (the read offset, CD rip design §5.4).
    /// Empty when both are blank.
    /// </summary>
    public string ModelKey => Vendor.Length + Product.Length == 0 ? "" : $"{Vendor}|{Product}";

    /// <summary><c>vendor|product|revision</c>: the key the drive flags are saved under (one per firmware).</summary>
    public string FullKey => $"{Vendor}|{Product}|{Revision}";

    /// <summary>Parses INQUIRY data; null when vendor, product and revision are all blank. Short data gives empty fields.</summary>
    public static DriveIdentity? Parse(ReadOnlySpan<byte> inquiry)
    {
        var id = new DriveIdentity(Field(inquiry, 8, 8), Field(inquiry, 16, 16), Field(inquiry, 32, 4));
        return id.Vendor.Length + id.Product.Length + id.Revision.Length == 0 ? null : id;
    }

    private static string Field(ReadOnlySpan<byte> d, int from, int len) =>
        d.Length < from + len ? "" : Encoding.ASCII.GetString(d.Slice(from, len)).Trim('\0', ' ');
}
