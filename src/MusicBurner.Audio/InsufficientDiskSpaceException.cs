namespace MusicBurner.Audio;

/// <summary>The temporary folder does not have room for the PCM image.</summary>
public class InsufficientDiskSpaceException : IOException
{
    public InsufficientDiskSpaceException(string directory, long requiredBytes, long availableBytes)
        : base($"Not enough free space in '{directory}' for the disc image: " +
               $"{requiredBytes:N0} bytes required, {availableBytes:N0} available.")
    {
        Directory = directory;
        RequiredBytes = requiredBytes;
        AvailableBytes = availableBytes;
    }

    public string Directory { get; }

    public long RequiredBytes { get; }

    public long AvailableBytes { get; }
}
