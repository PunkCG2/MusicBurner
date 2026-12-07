using System.Globalization;
using System.Text;
using MusicBurner.Core.Model;
using MusicBurner.Core.Rip;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Rip;

/// <summary>
/// <see cref="IRipEngine"/> over MMC. Like the player, every call opens its own transport with
/// <paramref name="open"/> (non-exclusive: the drive stays usable by others) on a background thread
/// (<see cref="Task.Run(Action)"/>) and closes it when done.
/// </summary>
/// <param name="open">Opens a transport to the selected drive; called on the background thread.</param>
/// <param name="encoders">Encoders of the rip.</param>
/// <param name="tagger">Tagger of the rip.</param>
public sealed class RipEngine(Func<IMmcTransport> open, IAudioEncoderFactory encoders, IRipTagger tagger) : IRipEngine
{
    private const int TocAttempts = 3;

    private readonly Func<IMmcTransport> _open = open ?? throw new ArgumentNullException(nameof(open));
    private readonly IAudioEncoderFactory _encoders = encoders ?? throw new ArgumentNullException(nameof(encoders));
    private readonly IRipTagger _tagger = tagger ?? throw new ArgumentNullException(nameof(tagger));

    /// <inheritdoc />
    /// <remarks>
    /// READ TOC is retried (at most 3 attempts) after a unit attention or NOT READY 02/04h, waiting for the drive
    /// (<see cref="ReadyWaiter"/>); still not ready after the last attempt throws <see cref="OpticalException"/>. No
    /// disc (02/3Ah) throws <see cref="MediumLostException"/>. Only a genuine absence of TOC (ILLEGAL REQUEST, or a
    /// reply without tracks or lead-out) gives an empty TOC (not an audio CD); any other drive error propagates. A drive
    /// whose INQUIRY fails gives empty names and key.
    /// </remarks>
    public Task<RipDiscInfo> LoadAsync(CancellationToken ct) => Task.Run(() =>
    {
        using var t = _open();
        var dev = new MmcDevice(t);
        var toc = ReadToc(dev, ct);
        byte[] inquiry;
        try
        {
            inquiry = dev.Inquiry();
        }
        catch (OpticalException)
        {
            inquiry = [];
        }

        var id = DriveIdentity.Parse(inquiry);
        return new RipDiscInfo(toc, id?.Name ?? "", id?.Revision ?? "", id?.ModelKey ?? "");
    }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<(CdTextField, int), string>> ReadCdTextAsync(CancellationToken ct) => Task.Run(() =>
    {
        using var t = _open();
        return DiscContentReader.ReadCdText(new MmcDevice(t), ct: ct);
    }, ct);

    /// <inheritdoc />
    /// <remarks>
    /// Not cancelled before it starts: a cancelled token still runs <see cref="RipSession.Run"/>, which stops at once
    /// and writes the log. A transport that cannot be opened ends the rip as <see cref="RipOutcome.Failed"/>, also
    /// with its log.
    /// </remarks>
    public Task<RipResult> RipAsync(RipJob job, IProgress<RipProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Task.Run(() =>
        {
            var start = DateTime.Now;
            IMmcTransport t;
            try
            {
                t = _open();
            }
#pragma warning disable CA1031 // the rip fails with the reason in the result and the log
            catch (Exception ex)
#pragma warning restore CA1031
            {
                var outcome = ex is MediumLostException ? RipOutcome.DiscLost : RipOutcome.Failed;
                var error = RipSession.WriteLog(job, [], outcome, start, DateTime.Now, null, ex.Message);
                return new RipResult(outcome, [], job.LogPath, error);
            }

            using (t)
            {
                return new RipSession(new MmcDevice(t), _encoders, _tagger).Run(job, progress, ct);
            }
        }, CancellationToken.None);
    }

    /// <inheritdoc />
    public Task EjectAsync() => Task.Run(() =>
    {
        using var t = _open();
        try
        {
            new MmcDevice(t).StartStop(eject: true);
        }
        catch (OpticalException)
        {
            // The drive refused (e.g. removal prevented by another app), as in the player.
        }
    });

    private static DiscToc ReadToc(MmcDevice dev, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return DiscContentReader.ReadToc(dev);
            }
            catch (OpticalException ex) when (MediumLostException.From(ex.Sense, "READ TOC") is { Code: MediumLostException.NoMedium } lost)
            {
                throw lost;
            }
            catch (OpticalException ex) when (ex.Sense is { Key: 6 } or { Key: 2, Asc: 0x04 })
            {
                if (attempt >= TocAttempts)
                {
                    throw new OpticalException(string.Create(CultureInfo.InvariantCulture,
                        $"The drive is not ready to read the TOC after {TocAttempts} attempts: {ex.Message}"), ex.Sense);
                }

                if (ex.Sense is { Key: 2 } && ReadyWaiter.Wait(dev, d => ct.WaitHandle.WaitOne(d), ct) == ReadyState.NoMedium)
                {
                    throw new MediumLostException(MediumLostException.NoMedium, "No disc in the drive (READ TOC).");
                }
            }
            catch (OpticalException ex) when (ex.Sense is { Key: 5 })
            {
                // ILLEGAL REQUEST: the medium has no TOC to read (e.g. blank). Not an audio CD.
                return new DiscToc([], 0);
            }
        }
    }
}
