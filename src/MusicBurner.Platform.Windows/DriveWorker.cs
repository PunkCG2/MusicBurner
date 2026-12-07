using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace MusicBurner.Platform.Windows;

/// <summary>
/// Dedicated MTA thread with a job queue (spec §5, threading). Every IMAPI2 object is created,
/// used and released on this thread; callers block until their job finishes.
/// </summary>
internal sealed class DriveWorker : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private int _disposed;

    public DriveWorker(string name)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>True when called from the worker thread itself.</summary>
    public bool IsCurrentThread => Environment.CurrentManagedThreadId == _thread.ManagedThreadId;

    /// <summary>Runs <paramref name="job"/> on the worker and returns its result, rethrowing its exception.</summary>
    public T Invoke<T>(Func<T> job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (IsCurrentThread)
        {
            return job();
        }

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        T result = default!;
        ExceptionDispatchInfo? error = null;
        using var done = new ManualResetEventSlim(false);
        _queue.Add(() =>
        {
            try
            {
                result = job();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                done.Set();
            }
        });
        done.Wait();
        error?.Throw();
        return result;
    }

    /// <summary>Runs <paramref name="job"/> on the worker, rethrowing its exception.</summary>
    public void Invoke(Action job)
    {
        ArgumentNullException.ThrowIfNull(job);
        Invoke(() =>
        {
            job();
            return 0;
        });
    }

    /// <summary>Queues <paramref name="job"/> without waiting. Ignored after disposal.</summary>
    public void Post(Action job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            _queue.Add(job);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // Queue completed, or already disposed, concurrently with disposal (a timer or device callback that
            // passed the check above as the app closed): the job is dropped, never thrown on that thread.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _queue.CompleteAdding();
        if (!IsCurrentThread)
        {
            _thread.Join();
            _queue.Dispose();
        }
    }

    private void Run()
    {
        foreach (var job in _queue.GetConsumingEnumerable())
        {
            try
            {
                job();
            }
#pragma warning disable CA1031 // Posted jobs must not kill the worker thread.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }
}
