namespace MusicBurner.App.Tests;

/// <summary>
/// Builds view models without a UI context. The window model captures <see cref="SynchronizationContext.Current"/>
/// as its UI thread; under xUnit that context runs posts on pool threads concurrently, which a real UI thread never
/// does, so a monitor event and a refresh could apply the same snapshot at once. Without a context both apply inline,
/// one after the other.
/// </summary>
internal static class NoUiContext
{
    public static T Create<T>(Func<T> create)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return create();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
}
