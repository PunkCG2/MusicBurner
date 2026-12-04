namespace MusicBurner.Optical;

/// <summary>Burn options: write speed (×), simulation and buffer-underrun protection.</summary>
public sealed record BurnOptions(int SpeedX, bool TestWrite, bool Bufe);
