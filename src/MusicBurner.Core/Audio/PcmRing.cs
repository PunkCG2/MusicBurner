namespace MusicBurner.Core.Audio;

/// <summary>
/// Lock-free single-producer / single-consumer ring buffer of stereo s16 frames (2 interleaved shorts per frame).
/// Exactly one thread may call <see cref="Write"/> and exactly one thread may call <see cref="Read"/>. Neither call
/// blocks or allocates, so <see cref="Read"/> is safe on a real-time audio callback.
/// </summary>
/// <param name="capacityFrames">Capacity in frames; must be positive.</param>
public sealed class PcmRing(int capacityFrames)
{
    private const int Channels = 2;

    private readonly int _capacityFrames = capacityFrames > 0
        ? capacityFrames
        : throw new ArgumentOutOfRangeException(nameof(capacityFrames), capacityFrames, "Capacity must be positive.");

    private readonly short[] _buffer = new short[checked(capacityFrames * Channels)];

    // Monotonic frame counters. _writePos is written only by the producer, _readPos only by the consumer;
    // each side publishes its own counter with Volatile.Write and observes the other with Volatile.Read.
    private long _writePos;
    private long _readPos;
    private long _totalRead;

    /// <summary>Frames written and not yet read.</summary>
    public int AvailableFrames => (int)(Volatile.Read(ref _writePos) - Volatile.Read(ref _readPos));

    /// <summary>Frames that can be written before the ring is full.</summary>
    public int FreeFrames => _capacityFrames - AvailableFrames;

    /// <summary>
    /// Total frames delivered by <see cref="Read"/> since construction. Monotonic: <see cref="Clear"/> does not reset
    /// it and frames discarded by <see cref="Clear"/> are not counted.
    /// </summary>
    public long TotalReadFrames => Volatile.Read(ref _totalRead);

    /// <summary>
    /// Producer side. Copies as many whole frames from <paramref name="frames"/> as fit (a trailing odd sample is
    /// ignored) and returns the number of frames written; 0 when the ring is full.
    /// </summary>
    public int Write(ReadOnlySpan<short> frames)
    {
        var write = _writePos;
        var free = _capacityFrames - (int)(write - Volatile.Read(ref _readPos));
        var count = Math.Min(frames.Length / Channels, free);
        if (count <= 0)
        {
            return 0;
        }

        var start = (int)(write % _capacityFrames);
        var first = Math.Min(count, _capacityFrames - start);
        frames[..(first * Channels)].CopyTo(_buffer.AsSpan(start * Channels));
        if (count > first)
        {
            frames.Slice(first * Channels, (count - first) * Channels).CopyTo(_buffer);
        }

        Volatile.Write(ref _writePos, write + count);
        return count;
    }

    /// <summary>
    /// Consumer side. Copies up to <c>dest.Length / 2</c> frames into <paramref name="dest"/> and returns the number
    /// of frames read. The rest of <paramref name="dest"/> is left untouched (not zero-filled).
    /// </summary>
    public int Read(Span<short> dest)
    {
        var read = _readPos;
        var available = (int)(Volatile.Read(ref _writePos) - read);
        var count = Math.Min(dest.Length / Channels, available);
        if (count <= 0)
        {
            return 0;
        }

        var start = (int)(read % _capacityFrames);
        var first = Math.Min(count, _capacityFrames - start);
        _buffer.AsSpan(start * Channels, first * Channels).CopyTo(dest);
        if (count > first)
        {
            _buffer.AsSpan(0, (count - first) * Channels).CopyTo(dest[(first * Channels)..]);
        }

        Volatile.Write(ref _readPos, read + count);
        Volatile.Write(ref _totalRead, _totalRead + count);
        return count;
    }

    /// <summary>
    /// Discards all pending frames. Call only while the consumer is stopped (no <see cref="Read"/> in progress or
    /// concurrent); the producer may keep running.
    /// </summary>
    public void Clear() => Volatile.Write(ref _readPos, Volatile.Read(ref _writePos));
}
