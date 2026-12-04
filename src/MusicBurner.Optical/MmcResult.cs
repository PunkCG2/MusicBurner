namespace MusicBurner.Optical;

/// <summary>SCSI sense data: sense key, additional sense code and qualifier.</summary>
public readonly record struct MmcSense(byte Key, byte Asc, byte Ascq);

/// <summary>Outcome of one MMC command.</summary>
public sealed record MmcResult(bool Ok, MmcSense Sense, int BytesTransferred);
