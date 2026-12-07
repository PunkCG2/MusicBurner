using MusicBurner.Core.Model;
using MusicBurner.Optical.Play;

namespace MusicBurner.Optical.Rip;

/// <summary>What <see cref="IRipEngine.LoadAsync"/> learns of the disc and the drive.</summary>
/// <param name="Toc">TOC of the disc.</param>
/// <param name="Drive">Drive name: INQUIRY vendor and product, space-separated.</param>
/// <param name="Firmware">INQUIRY product revision.</param>
/// <param name="DriveKey">
/// <c>vendor|product</c> from INQUIRY (bytes 8–15 and 16–31, trimmed): the key of the per-drive read offset. Same
/// format as the first two fields of the burner's drive identity (<c>vendor|product|revision</c>).
/// </param>
public sealed record RipDiscInfo(DiscToc Toc, string Drive, string Firmware, string DriveKey);

/// <summary>
/// The rip's access to the drive (CD rip design §6.5). Each call opens its own (non-exclusive) transport and works on a
/// background thread.
/// </summary>
public interface IRipEngine
{
    /// <summary>Reads the TOC and the drive's identity.</summary>
    Task<RipDiscInfo> LoadAsync(CancellationToken ct);

    /// <summary>Reads the CD-Text (empty when the disc or the drive has none).</summary>
    Task<IReadOnlyDictionary<(CdTextField, int), string>> ReadCdTextAsync(CancellationToken ct);

    /// <summary>Rips <paramref name="job"/> (<see cref="RipSession.Run"/>); the log is written whatever the outcome.</summary>
    Task<RipResult> RipAsync(RipJob job, IProgress<RipProgress>? progress, CancellationToken ct);

    /// <summary>Ejects the disc; a drive that refuses is not an error.</summary>
    Task EjectAsync();
}
