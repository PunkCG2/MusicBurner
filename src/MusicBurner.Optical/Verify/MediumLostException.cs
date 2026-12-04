namespace MusicBurner.Optical.Verify;

/// <summary>
/// The disc went away during a verification, so nothing more can be read from it. <see cref="Code"/> is
/// <c>NoMedium</c> (sense 02/3Ah: no medium, e.g. the drive or Windows ejected the disc right after the burn) or
/// <c>MediumChanged</c> (unit attention 06/28h medium may have changed, or 06/29h power on / reset). The caller asks
/// the user to reinsert the disc and verifies again; it is never a verification result.
/// </summary>
public sealed class MediumLostException(string code, string message, MmcSense? sense = null)
    : OpticalException(message, sense)
{
    /// <summary>Sense 02/3Ah.</summary>
    public const string NoMedium = "NoMedium";

    /// <summary>Unit attention 06/28h or 06/29h.</summary>
    public const string MediumChanged = "MediumChanged";

    /// <summary><see cref="NoMedium"/> or <see cref="MediumChanged"/>.</summary>
    public string Code { get; } = code;

    /// <summary>The <see cref="MediumLostException"/> matching <paramref name="sense"/>, or null if the sense does not
    /// mean the medium is gone or was changed.</summary>
    public static MediumLostException? From(MmcSense? sense, string what) => sense switch
    {
        { Key: 2, Asc: 0x3A } s => new MediumLostException(NoMedium, $"No disc in the drive ({what}, sense 02/3A/{s.Ascq:X2}).", s),
        { Key: 6, Asc: 0x28 or 0x29 } s =>
            new MediumLostException(MediumChanged, $"The disc was changed or the drive was reset ({what}, sense 06/{s.Asc:X2}/{s.Ascq:X2}).", s),
        _ => null,
    };
}
