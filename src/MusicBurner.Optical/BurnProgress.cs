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

    /// <summary>
    /// A simulation (Test Write) finished. Its outcome is NOT known yet: after a simulation some drives (GU90N) report
    /// a phantom closed disc with a full TOC until the disc is ejected and reinserted. The caller ejects, waits for the
    /// disc to be reloaded and only then reads the disc state (READ DISC INFORMATION): blank means the drive honoured
    /// the simulation; written means it burned for real (<c>TestWriteNotHonored</c>).
    /// </summary>
    SimulationNeedsReload,
}

/// <summary>Progress report; <paramref name="Fraction"/> in [0, 1] within <paramref name="Phase"/>.</summary>
public sealed record BurnProgress(BurnPhase Phase, double Fraction);
