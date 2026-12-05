namespace MusicBurner.Core.Model;

/// <summary>How much of the disc audio the post-burn verification reads back and compares.</summary>
public enum VerifyMode
{
    /// <summary>Every sector of the disc (default).</summary>
    Full,

    /// <summary>
    /// Sampling: per track the first and last seconds plus a few evenly spaced windows in between. Much faster on
    /// drives that read CD-DA slowly, but a defect outside the sampled windows goes unnoticed.
    /// </summary>
    Quick,
}
