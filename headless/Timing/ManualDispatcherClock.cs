using System.Diagnostics;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Reel.Avalonia.Internals;

namespace Reel.Avalonia.Timing;

/// <summary>
/// Steps the actual dispatcher in an isolated, synchronous Headless shot. Do not enter a
/// native dispatcher loop while its deadlines are frozen. Finish or cancel delays before disposal.
/// Only the one-shot timer contract needed by Task.Delay is exercised here.
/// </summary>
internal sealed class ManualDispatcherClock : TimeProvider, IDisposable
{
    public override long TimestampFrequency => 1000;
    public int SourceCount => _deadlines == null ? 1 : 2;

    private readonly Source _backend;
    private readonly Source? _deadlines;
    private readonly Dispatcher _dispatcher;
    private readonly long _origin;
    private readonly DateTimeOffset _utcOrigin;
    private TimeSpan _position;
    private bool _isDisposed;

    public ManualDispatcherClock(Compositor compositor)
    {
        _dispatcher = Dispatcher.UIThread;
        _dispatcher.VerifyAccess();
        var backend = AvaloniaInternals.DispatcherClock(_dispatcher);
        var deadlines = AvaloniaInternals.FindDeadlineClock(_dispatcher);

        _backend = new Source(compositor, backend);
        try
        {
            if (deadlines != null && !ReferenceEquals(deadlines, backend))
            {
                _deadlines = new Source(compositor, deadlines);
            }

            _origin = AvaloniaInternals.Now(_dispatcher);
            _utcOrigin = DateTimeOffset.UtcNow;
        }
        catch
        {
            _deadlines?.Dispose();
            _backend.Dispose();
            throw;
        }
    }

    public override long GetTimestamp() => AvaloniaInternals.Now(_dispatcher) - _origin;

    public override DateTimeOffset GetUtcNow() => _utcOrigin.AddMilliseconds(GetTimestamp());

    public void AdvanceTo(TimeSpan position)
    {
        _dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(position, _position);

        // DispatcherTimer stores integer milliseconds. Do not round up a fractional
        // output frame or let the captured stopwatch's sub-ms origin pick the frame.
        var milliseconds = position.Ticks / TimeSpan.TicksPerMillisecond;
        var offset = TimeSpan.FromTicks(milliseconds * TimeSpan.TicksPerMillisecond);
        _backend.AdvanceTo(offset);
        _deadlines?.AdvanceTo(offset);
        _position = position;
        if (GetTimestamp() != milliseconds)
        {
            throw new NotSupportedException("Dispatcher.Now did not follow the controlled clock.");
        }

        // RunJobs alone can find an empty queue. Promote eligible operations first;
        // the dispatcher still owns their priority, delivery and periodic rearming.
        AvaloniaInternals.PromoteTimers(_dispatcher);
    }

    // Advance all three clocks together, but select output frames only at the
    // requested positions. Read the next due time again after each rearm.
    public void PumpTo(
        TimeSpan position,
        ManualMediaClock media,
        ManualCompositionClock server,
        Action<TimeSpan>? beforeJobs = null)
    {
        _dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(position, _position);
        while (AvaloniaInternals.NextDeadline(_dispatcher) is { } deadline)
        {
            var due = TimeSpan.FromMilliseconds(deadline - _origin);
            if (due >= position)
            {
                break;
            }

            Pump(due > _position ? due : _position);
            if (AvaloniaInternals.NextDeadline(_dispatcher) is { } next && next <= AvaloniaInternals.Now(_dispatcher))
            {
                throw new InvalidOperationException("Dispatcher timer did not advance past its deadline.");
            }
        }

        Pump(position);

        void Pump(TimeSpan at)
        {
            media.AdvanceTo(at);
            server.AdvanceTo(at);
            AdvanceTo(at);
            beforeJobs?.Invoke(at);
            _dispatcher.RunJobs();
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        _dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        if (period != Timeout.InfiniteTimeSpan || dueTime < TimeSpan.FromMilliseconds(1) ||
            dueTime.Ticks % TimeSpan.TicksPerMillisecond != 0)
        {
            throw new NotSupportedException("This probe only schedules positive, whole-ms one-shot delays.");
        }
        return new DelayTimer(callback, state, dueTime);
    }

    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        if (_isDisposed)
        {
            return;
        }

        _deadlines?.Dispose();
        _backend.Dispose();
        _isDisposed = true;
    }

    private sealed class Source(Compositor compositor, Stopwatch watch) : ManualStopwatch(compositor, _ => watch);

    private sealed class DelayTimer(TimerCallback callback, object? state, TimeSpan interval) : ITimer
    {
        // A distinct priority lets the experiment stop between the timer callback
        // and an awaiter posted back to its captured Normal-priority UI context.
        private readonly IDisposable _timer = DispatcherTimer.RunOnce(() => callback(state), interval, DispatcherPriority.Send);

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        public void Dispose() => _timer.Dispose();

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
