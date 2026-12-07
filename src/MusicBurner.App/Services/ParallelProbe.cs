namespace MusicBurner.App.Services;

/// <summary>
/// Measures several source files at once: probing decodes each file completely, so import and project open took one
/// full decode per file, one after the other.
/// </summary>
internal static class ParallelProbe
{
    /// <summary>
    /// Files decoded at the same time: one per core, at most 4 (more only makes a hard disk or a network share seek
    /// between files).
    /// </summary>
    internal static int Degree => Math.Clamp(Environment.ProcessorCount, 1, 4);

    /// <summary>
    /// Applies <paramref name="work"/> to every item, <see cref="Degree"/> at a time, and returns the results in the
    /// order of <paramref name="items"/>. <paramref name="work"/> must not throw.
    /// </summary>
    internal static TResult[] Map<TItem, TResult>(IReadOnlyList<TItem> items, Func<TItem, TResult> work)
    {
        var results = new TResult[items.Count];
        Parallel.For(0, items.Count, new ParallelOptions { MaxDegreeOfParallelism = Degree }, i => results[i] = work(items[i]));
        return results;
    }
}
