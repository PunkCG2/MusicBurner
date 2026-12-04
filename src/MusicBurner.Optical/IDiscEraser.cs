namespace MusicBurner.Optical;

/// <summary>Erases rewritable media.</summary>
public interface IDiscEraser
{
    /// <summary>Quick (minimal) blank of a CD-RW.</summary>
    void QuickErase(IMmcTransport t, CancellationToken ct);
}
