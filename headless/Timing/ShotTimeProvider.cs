using Avalonia.Threading;

namespace Reel.Avalonia.Timing;

// Unlike Avalonia's whole-millisecond dispatcher clock, this clock follows the
// exact sample position. Timer changes may come from workers; callbacks run on
// the shot dispatcher and only the recorder advances the clock.
internal sealed class ShotTimeProvider(Dispatcher dispatcher) : TimeProvider
{
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public TimeSpan? NextDeadline
    {
        get
        {
            lock (_gate) return _pending.Min?.Due;
        }
    }

#if NET9_0_OR_GREATER
    private readonly Lock _gate = new();
#else
    private readonly object _gate = new();
#endif
    private readonly DateTimeOffset _origin = DateTimeOffset.UtcNow;
    private readonly SortedSet<Timer> _pending = new();
    private TimeSpan _elapsed;
    private long _order;
    private bool _isQueued;
    private bool _isClosed;

    public override long GetTimestamp()
    {
        lock (_gate) return _elapsed.Ticks;
    }

    public override DateTimeOffset GetUtcNow() => _origin.AddTicks(GetTimestamp());

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new Timer(this, callback, state);
        if (!timer.Change(dueTime, period)) throw new ObjectDisposedException(nameof(ShotTimeProvider));
        return timer;
    }

    public void AdvanceTo(TimeSpan position)
    {
        lock (_gate)
        {
            _elapsed = position;
            QueueIfDue();
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            _isClosed = true;
            _pending.Clear();
        }
    }

    // Post one timer per job so cancellation can interrupt even a timer which
    // continually re-arms itself at zero. Never call user code under the gate.
    private void QueueIfDue()
    {
        if (_isQueued || _pending.Min is not { } timer || timer.Due > _elapsed) return;
        _isQueued = true;
        dispatcher.Post(Fire, DispatcherPriority.Send);
    }

    private void Fire()
    {
        Timer due;
        lock (_gate)
        {
            _isQueued = false;
            if (_pending.Min is not { } timer || timer.Due > _elapsed) return;
            due = timer;
            _pending.Remove(due);
            due.BeginCallback();
            QueueIfDue();
        }

        try
        {
            due.Invoke();
        }
        finally
        {
            lock (_gate) due.EndCallback();
        }
    }

    private sealed class Timer(ShotTimeProvider clock, TimerCallback callback, object? state) : ITimer, IComparable<Timer>
    {
        public TimeSpan Due { get; private set; }

        private readonly ExecutionContext? _context = ExecutionContext.Capture();
        private TimeSpan _period;
        private long _order;
        private bool _isDisposed;
        private bool _isRunning;
        private TaskCompletionSource? _finished;

        public int CompareTo(Timer? other)
        {
            if (other == null) return 1;
            var comparison = Due.CompareTo(other.Due);
            return comparison != 0 ? comparison : _order.CompareTo(other._order);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Validate(dueTime, nameof(dueTime));
            Validate(period, nameof(period));
            lock (clock._gate)
            {
                if (clock._isClosed || _isDisposed) return false;
                clock._pending.Remove(this);
                _period = period;
                if (dueTime != Timeout.InfiniteTimeSpan) Schedule(dueTime);
                clock.QueueIfDue();
                return true;
            }
        }

        public void Dispose()
        {
            lock (clock._gate)
            {
                _isDisposed = true;
                clock._pending.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            lock (clock._gate)
            {
                if (!_isRunning) return ValueTask.CompletedTask;
                _finished ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return new ValueTask(_finished.Task);
            }
        }

        public void BeginCallback()
        {
            _isRunning = true;
            if (_period > TimeSpan.Zero) Schedule(_period);
        }

        public void Invoke()
        {
            if (_context == null) callback(state);
            else ExecutionContext.Run(_context, static value => ((Timer)value!).InvokeCallback(), this);
        }

        public void EndCallback()
        {
            _isRunning = false;
            _finished?.TrySetResult();
        }

        private void InvokeCallback() => callback(state);

        private void Schedule(TimeSpan interval)
        {
            Due = clock._elapsed + interval;
            _order = ++clock._order;
            clock._pending.Add(this);
        }

        private static void Validate(TimeSpan value, string name)
        {
            if (value != Timeout.InfiniteTimeSpan && (value < TimeSpan.Zero || value.TotalMilliseconds > uint.MaxValue - 1))
                throw new ArgumentOutOfRangeException(name);
        }
    }
}
