using MusicBurner.Core.Model;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Rip;

namespace MusicBurner.App.Tests;

/// <summary>
/// Controllable <see cref="IRipEngine"/>: returns <see cref="NextInfo"/>, the CD-Text of <see cref="CdTextSource"/>
/// (pending until the test completes it) or <see cref="NextCdText"/>, and rips through <see cref="Rip"/>.
/// </summary>
internal sealed class FakeRipEngine : IRipEngine
{
    public static readonly IReadOnlyDictionary<(CdTextField, int), string> NoCdText =
        new Dictionary<(CdTextField, int), string>();

    public RipDiscInfo NextInfo { get; set; } = new(new DiscToc([], 0), "VENDOR PRODUCT", "1.00", "VENDOR|PRODUCT");

    public Exception? LoadError { get; set; }

    /// <summary>Runs inside <see cref="LoadAsync"/> (the test checks the monitor there).</summary>
    public Action? OnLoad { get; set; }

    public int LoadCalls { get; private set; }

    public IReadOnlyDictionary<(CdTextField, int), string> NextCdText { get; set; } = NoCdText;

    /// <summary>When set, the CD-Text read waits for it.</summary>
    public TaskCompletionSource<IReadOnlyDictionary<(CdTextField, int), string>>? CdTextSource { get; set; }

    public int CdTextCalls { get; private set; }

    /// <summary>The rip; by default every track of the job matches.</summary>
    public Func<RipJob, IProgress<RipProgress>?, CancellationToken, Task<RipResult>>? Rip { get; set; }

    public RipJob? LastJob { get; private set; }

    public CancellationToken RipToken { get; private set; }

    public int RipCalls { get; private set; }

    public int EjectCalls { get; private set; }

    public Task<RipDiscInfo> LoadAsync(CancellationToken ct)
    {
        LoadCalls++;
        OnLoad?.Invoke();
        return LoadError is { } e ? Task.FromException<RipDiscInfo>(e) : Task.FromResult(NextInfo);
    }

    public Task<IReadOnlyDictionary<(CdTextField, int), string>> ReadCdTextAsync(CancellationToken ct)
    {
        CdTextCalls++;
        return CdTextSource?.Task ?? Task.FromResult(NextCdText);
    }

    public Task<RipResult> RipAsync(RipJob job, IProgress<RipProgress>? progress, CancellationToken ct)
    {
        RipCalls++;
        LastJob = job;
        RipToken = ct;
        return Rip?.Invoke(job, progress, ct) ?? Task.FromResult(AllMatched(job));
    }

    public Task EjectAsync()
    {
        EjectCalls++;
        return Task.CompletedTask;
    }

    public static RipTrackResult Matched(int track) => new(track, false, 0, 0, 0, 0, [], 0, 0);

    public static RipResult AllMatched(RipJob job) =>
        new(RipOutcome.Completed, job.Tracks.Select(t => Matched(t.Track.Number)).ToList(), job.LogPath, null);
}
