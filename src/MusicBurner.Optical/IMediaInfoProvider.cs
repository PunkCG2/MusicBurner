namespace MusicBurner.Optical;

/// <summary>Queries medium type, state, capacity, speeds and capabilities.</summary>
public interface IMediaInfoProvider
{
    /// <summary>Reads the current <see cref="MediaInfo"/> through <paramref name="t"/>.</summary>
    MediaInfo Query(IMmcTransport t);
}
