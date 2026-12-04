namespace MusicBurner.Optical;

/// <summary>Drive or medium error, optionally carrying the SCSI sense data.</summary>
public class OpticalException(string message, MmcSense? sense = null) : Exception(message)
{
    /// <summary>Sense data of the failing command, if any.</summary>
    public MmcSense? Sense { get; } = sense;
}
