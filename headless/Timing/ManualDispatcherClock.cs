using System.Diagnostics;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Reel.Avalonia.Internals;

namespace Reel.Avalonia.Timing;

/// <summary>
/// Steps the actual dispatcher in an isolated, synchronous Headless shot. Do not enter a
/// native dispatcher loop while its deadlines are frozen. Finish or cancel delays before disposal.
/// </summary>
internal sealed class ManualDispatcherClock : IDisposable
{
    public ShotTimeProvider ApplicationTime { get; }
    public int SourceCount => _deadlines == null ? 1 : 2;

    private readonly Source _backend;
    private readonly Source? _deadlines;
    private readonly Dispatcher _dispatcher;
    private readonly long _origin;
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
            ApplicationTime = new ShotTimeProvider(_dispatcher);
        }
        catch
        {
            _deadlines?.Dispose();
            _backend.Dispose();
            throw;
        }
    }

    public long GetTimestamp() => AvaloniaInternals.Now(_dispatcher) - _origin;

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
        ApplicationTime.AdvanceTo(position);
    }

    // Advance the application and Avalonia clocks together, but sample only at the
    // requested positions. Read the next due time again after each rearm.
    public void PumpTo(
        TimeSpan position,
        ManualMediaClock media,
        ManualCompositionClock server,
        Action<TimeSpan>? beforeJobs = null,
        CancellationToken cancellationToken = default)
    {
        _dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(position, _position);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var due = AvaloniaInternals.NextDeadline(_dispatcher) is { } deadline
                ? TimeSpan.FromMilliseconds(deadline - _origin)
                : position;
            if (ApplicationTime.NextDeadline is { } applicationDue && applicationDue < due)
            {
                due = applicationDue;
            }
            if (due >= position) break;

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
            AvaloniaInternals.RunJobs(_dispatcher, cancellationToken);
        }
    }

    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        if (_isDisposed)
        {
            return;
        }

        ApplicationTime.Close();
        _deadlines?.Dispose();
        _backend.Dispose();
        _isDisposed = true;
    }

    private sealed class Source(Compositor compositor, Stopwatch watch) : ManualStopwatch(compositor, _ => watch);
}
