using System.Diagnostics;

namespace Reel.Avalonia.Capture;

internal enum FrameOverflow
{
    Fail,
    DropOldest
}

/// <summary>
/// Received counts frames until intake stops. Dropped counts capacity losses only.
/// After completion, Received - Written - Dropped counts frames abandoned on writer failure or cancellation.
/// </summary>
internal readonly record struct FrameCounts(long Received, long Written, long Dropped);

internal sealed class FrameOverflowException(long frameNumber, TimeSpan compositionTime, int capacity)
    : InvalidOperationException($"No free buffer for frame {frameNumber} at {compositionTime} (capacity {capacity}).")
{
    public long FrameNumber { get; } = frameNumber;
    public TimeSpan CompositionTime { get; } = compositionTime;
}

/// <summary>
/// Copies borrowed pixels into a fixed number of reusable slots, including the one
/// being written. A single background worker delivers frames in source order.
/// Detach the source first, then await disposal to finish the accepted frames.
/// </summary>
internal sealed class FrameQueue : IAsyncDisposable
{
    public Task Completion { get; }

    public FrameCounts Counts
    {
        get
        {
            lock (_gate)
            {
                return new FrameCounts(_received, _written, _dropped);
            }
        }
    }

    private readonly object _gate = new();
    private readonly SemaphoreSlim _ready = new(0);
    private readonly Queue<Slot> _pending;
    private readonly Stack<Slot> _free;
    private readonly FrameOverflow _overflow;
    private readonly int _capacity;
    private readonly CancellationToken _cancellationToken;
    private ReadOnlyMemory<byte> _previousSample;
    private long _received;
    private long _written;
    private long _dropped;
    private bool _isClosed;
    private FrameOverflowException? _overflowError;

    public FrameQueue(
        int capacity,
        Func<BufferedFrame, CancellationToken, ValueTask> writeAsync,
        FrameOverflow overflow = FrameOverflow.Fail,
        CancellationToken cancellationToken = default)
    {
        if (overflow is not (FrameOverflow.Fail or FrameOverflow.DropOldest))
        {
            throw new ArgumentOutOfRangeException(nameof(overflow));
        }

        // Eviction must always have a waiting frame, never just the active writer.
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, overflow == FrameOverflow.DropOldest ? 2 : 1);
        ArgumentNullException.ThrowIfNull(writeAsync);

        _capacity = capacity;
        _cancellationToken = cancellationToken;
        _overflow = overflow;
        _pending = new Queue<Slot>(capacity);
        _free = new Stack<Slot>(capacity);
        for (var i = 0; i < capacity; i++)
        {
            _free.Push(new Slot());
        }

        // Even a pre-cancelled queue needs DrainAsync's finally block to release slots and wake producers.
        Completion = Task.Run(() => DrainAsync(writeAsync), CancellationToken.None);
    }

    /// <summary>
    /// Called under the platform framebuffer lock. Never wait for an encoder or
    /// for free space. The worker takes the gate only to transfer slot ownership.
    /// </summary>
    public void Capture(RenderedFrame frame)
    {
        lock (_gate)
        {
            if (_isClosed || _cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var number = ++_received;
            var hasFreeSlot = _free.Count > 0;
            if (!hasFreeSlot)
            {
                _dropped++;
                if (_overflow == FrameOverflow.Fail)
                {
                    _overflowError = new FrameOverflowException(number, frame.CompositionTime, _capacity);
                    Close();
                    return;
                }
            }

            // Reuse the evicted slot and its existing wakeup, even if the worker
            // has already acquired that wakeup but hasn't taken the gate yet.
            var slot = hasFreeSlot ? _free.Pop() : _pending.Dequeue();
            slot.CopyFrom(number, frame);
            _pending.Enqueue(slot);
            if (hasFreeSlot)
            {
                _ready.Release();
            }
        }
    }

    // Only the fixed-step producer calls this, outside the framebuffer lock.
    // Slow output may stall wall time, but must never evict a scripted sample.
    public (bool Changed, long WaitTicks) WriteSample(BufferedFrame sample, bool held)
    {
        lock (_gate)
        {
            var start = _free.Count == 0 ? Stopwatch.GetTimestamp() : 0;
            while (!_isClosed && _free.Count == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                Monitor.Wait(_gate);
            }

            _cancellationToken.ThrowIfCancellationRequested();
            if (!_isClosed)
            {
                var waited = start == 0 ? 0 : Stopwatch.GetElapsedTime(start).Ticks;
                // The worker is read-only. Only this producer can reuse a slot;
                // compare before copying in case we got the same slot back.
                var changed = !held && !sample.Pixels.Span.SequenceEqual(_previousSample.Span);
                var slot = _free.Pop();
                slot.CopySample(++_received, sample);
                _previousSample = slot.Frame.Pixels;
                _pending.Enqueue(slot);
                _ready.Release();
                return (changed, waited);
            }
        }

        Completion.GetAwaiter().GetResult();
        throw new InvalidOperationException("The frame writer has already closed.");
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            Close();
        }

        return new ValueTask(Completion);
    }

    private void WakeProducer()
    {
        lock (_gate)
        {
            Monitor.PulseAll(_gate);
        }
    }

    private void Close()
    {
        if (_isClosed)
        {
            return;
        }

        _isClosed = true;
        Monitor.PulseAll(_gate);
        _ready.Release();
    }

    private Slot? TakeNext()
    {
        lock (_gate)
        {
            if (_pending.TryDequeue(out var slot))
            {
                return slot;
            }

            // One extra wakeup closes the queue after all accepted work.
            return _overflowError == null ? null : throw _overflowError;
        }
    }

    private async Task DrainAsync(Func<BufferedFrame, CancellationToken, ValueTask> writeAsync)
    {
        await using var registration = _cancellationToken.Register(WakeProducer).ConfigureAwait(false);
        try
        {
            while (true)
            {
                await _ready.WaitAsync(_cancellationToken).ConfigureAwait(false);
                _cancellationToken.ThrowIfCancellationRequested();
                var slot = TakeNext();
                if (slot == null)
                {
                    return;
                }

                await writeAsync(slot.Frame, _cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    _written++;
                    _free.Push(slot);
                    Monitor.Pulse(_gate);
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _isClosed = true;
                _pending.Clear();
                _free.Clear();
                _previousSample = default;
                Monitor.PulseAll(_gate);
                _ready.Dispose();
            }
        }
    }

    private sealed class Slot
    {
        public BufferedFrame Frame { get; private set; }

        private byte[] _buffer = [];

        public void CopySample(long number, BufferedFrame sample)
        {
            if (_buffer.Length != sample.Pixels.Length)
            {
                _buffer = GC.AllocateUninitializedArray<byte>(sample.Pixels.Length);
            }
            sample.Pixels.CopyTo(_buffer);
            Frame = sample with { Number = number, Pixels = _buffer };
        }

        public void CopyFrom(long number, RenderedFrame frame)
        {
            var length = frame.Pixels.Length;
            if (_buffer.Length < length)
            {
                _buffer = GC.AllocateUninitializedArray<byte>(length);
            }

            frame.Pixels.CopyTo(_buffer);
            Frame = new BufferedFrame(
                number,
                frame.CompositionTime,
                frame.CaptureTimestamp,
                frame.Size,
                frame.Dpi,
                frame.Format,
                frame.AlphaFormat,
                frame.RowBytes,
                _buffer.AsMemory(0, length));
        }
    }
}
