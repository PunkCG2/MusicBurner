using MusicBurner.Core.Model;

namespace MusicBurner.Core.Project;

/// <summary>Burn options saved with a project (spec §11.3).</summary>
/// <param name="SpeedX">Write speed as an "x" multiple (0 = drive maximum is a UI convention, not enforced here).</param>
/// <param name="DefaultPauseSectors">Default pause between tracks, in sectors.</param>
/// <param name="InitialSilenceSectors">Initial silence setting, in sectors.</param>
/// <param name="Rg">ReplayGain mode.</param>
/// <param name="Verify">Verify after burning.</param>
/// <param name="Copies">Number of copies.</param>
/// <param name="CdTextLanguage">CD-Text block language code (0x0A = Spanish).</param>
/// <param name="AsciiOnly">Restrict CD-Text to ASCII.</param>
/// <param name="VerifyMode">Verification mode (absent in older files: <see cref="VerifyMode.Full"/>).</param>
public sealed record BurnSettingsSnapshot(
    int SpeedX,
    int DefaultPauseSectors,
    int InitialSilenceSectors,
    ReplayGainMode Rg,
    bool Verify,
    int Copies,
    byte CdTextLanguage,
    bool AsciiOnly,
    VerifyMode VerifyMode = VerifyMode.Full);
