using MusicBurner.Core.Metadata;

namespace MusicBurner.App.Tests;

/// <summary>Controllable <see cref="IReleaseLookup"/>: answers <see cref="Next"/> (or waits for <see cref="Pending"/>).</summary>
internal sealed class FakeReleaseLookup : IReleaseLookup
{
    public LookupResult Next { get; set; } = new(LookupStatus.NoMatch, []);

    /// <summary>When set, the lookup waits for it.</summary>
    public TaskCompletionSource<LookupResult>? Pending { get; set; }

    public List<(string DiscId, string TocQuery)> Calls { get; } = [];

    /// <summary>Front cover returned for any release.</summary>
    public byte[]? Cover { get; set; }

    public List<string> CoverRequests { get; } = [];

    public Task<LookupResult> LookupAsync(string discId, string tocQuery, CancellationToken ct)
    {
        Calls.Add((discId, tocQuery));
        return Pending?.Task ?? Task.FromResult(Next);
    }

    public Task<byte[]?> GetFrontCoverAsync(string releaseId, CancellationToken ct)
    {
        CoverRequests.Add(releaseId);
        return Task.FromResult(Cover);
    }
}
