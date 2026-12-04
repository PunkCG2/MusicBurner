namespace MusicBurner.Core.CdText;

/// <summary>Encoded CD-Text block: <paramref name="Packs"/> holds 18·n bytes of packs (with CRC).</summary>
public sealed record CdTextBlock(byte LanguageCode, ReadOnlyMemory<byte> Packs);
