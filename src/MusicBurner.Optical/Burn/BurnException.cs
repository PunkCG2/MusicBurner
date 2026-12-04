namespace MusicBurner.Optical.Burn;

/// <summary>
/// A burn failed. <see cref="Code"/> is a stable identifier for the UI (e.g. "DiscNotBlank", "TestWriteNotHonored",
/// "DriveError", "TransportError"); <see cref="Cause"/> holds the original exception, if any (the base
/// <see cref="OpticalException"/> constructor does not accept an inner exception).
/// </summary>
public sealed class BurnException(string code, string? detail = null, MmcSense? sense = null, Exception? cause = null)
    : OpticalException(detail is null ? code : $"{code}: {detail}", sense)
{
    /// <summary>Stable error identifier.</summary>
    public string Code { get; } = code;

    /// <summary>The exception that caused the failure, if any.</summary>
    public Exception? Cause { get; } = cause;
}
