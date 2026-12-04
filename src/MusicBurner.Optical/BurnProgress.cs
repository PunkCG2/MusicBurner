namespace MusicBurner.Optical;

/// <summary>Phase of a burn/verify run.</summary>
public enum BurnPhase
{
    Preparing,
    LeadIn,
    Program,
    Finalizing,
    Verifying,
    Done,
}

/// <summary>Progress report; <paramref name="Fraction"/> in [0, 1] within <paramref name="Phase"/>.</summary>
public sealed record BurnProgress(BurnPhase Phase, double Fraction);
