using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BurnSpike;

/// <summary>Per-track override from a --metadata file. <see cref="File"/> is a file name in the album folder.</summary>
internal sealed record MetadataTrack(
    [property: JsonPropertyName("file")] string? File,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("performer")] string? Performer);

/// <summary>Disc and track CD-Text overrides loaded from a --metadata JSON file (UTF-8).</summary>
internal sealed record AlbumMetadata(
    [property: JsonPropertyName("albumTitle")] string? AlbumTitle,
    [property: JsonPropertyName("albumPerformer")] string? AlbumPerformer,
    [property: JsonPropertyName("tracks")] List<MetadataTrack>? Tracks)
{
    /// <summary>SHA-256 (hex) of the raw metadata file bytes.</summary>
    [JsonIgnore]
    public string Sha256 { get; private init; } = string.Empty;

    /// <summary>Loads and parses the file. Throws <see cref="InvalidDataException"/> on malformed content.</summary>
    public static AlbumMetadata Load(string path)
    {
        var bytes = System.IO.File.ReadAllBytes(path);
        var sha = Convert.ToHexString(SHA256.HashData(bytes));
        ReadOnlySpan<byte> json = bytes;
        if (json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            json = json[3..];
        }

        AlbumMetadata? md;
        try
        {
            md = JsonSerializer.Deserialize<AlbumMetadata>(json, new JsonSerializerOptions
            {
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"invalid JSON: {ex.Message}", ex);
        }

        if (md is null)
        {
            throw new InvalidDataException("the file contains JSON null");
        }

        return md with { Sha256 = sha };
    }

    /// <summary>
    /// Matches metadata entries to album files by exact file name (case-insensitive).
    /// Returns per-file-index entries, or the list of problems (unknown files, duplicates, missing tracks).
    /// </summary>
    public (Dictionary<int, MetadataTrack> ByIndex, List<string> Errors) Match(IReadOnlyList<string> files)
    {
        var byIndex = new Dictionary<int, MetadataTrack>();
        var errors = new List<string>();
        if (Tracks is null)
        {
            return (byIndex, errors);
        }

        var nameToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < files.Count; i++)
        {
            nameToIndex[Path.GetFileName(files[i])] = i;
        }

        foreach (var t in Tracks)
        {
            if (string.IsNullOrWhiteSpace(t.File))
            {
                errors.Add("metadata track entry without \"file\"");
                continue;
            }

            if (!nameToIndex.TryGetValue(t.File, out var idx))
            {
                errors.Add($"metadata file not in the album folder: {t.File}");
                continue;
            }

            if (!byIndex.TryAdd(idx, t))
            {
                errors.Add($"metadata lists the same file twice: {t.File}");
            }
        }

        for (var i = 0; i < files.Count; i++)
        {
            if (!byIndex.ContainsKey(i))
            {
                errors.Add($"album file missing from metadata tracks: {Path.GetFileName(files[i])}");
            }
        }

        return (byIndex, errors);
    }
}
