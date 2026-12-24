using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Reel.Avalonia.Internals;

namespace Reel.Avalonia.Timing;

/// <summary>
/// Steps one of Avalonia's shared stopwatches inside a single-threaded Headless test.
/// Advancing a clock does not request a render or advance the dispatcher's timers.
/// </summary>
internal abstract class ManualStopwatch : IDisposable
{
    public TimeSpan Origin { get; }

    private readonly Stopwatch _clock;
    private readonly long _originTicks;
    private TimeSpan _position;
    private bool _isDisposed;

    protected ManualStopwatch(Compositor compositor, Func<Compositor, Stopwatch> getClock)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(compositor);
        if (!AvaloniaInternals.IsUiThreadCompositor(compositor))
        {
            throw new NotSupportedException("Requires the single-threaded Avalonia Headless compositor.");
        }

        _clock = getClock(compositor);
        if (!_clock.IsRunning)
        {
            throw new InvalidOperationException("This clock is already stopped.");
        }

        // Stopwatch exposes Stop/Start but no elapsed-time setter. Touch only this
        // stopped instance; never replace the process timestamp source.
        _clock.Stop();
        try
        {
            _originTicks = _clock.ElapsedTicks;
            Origin = _clock.Elapsed;
            if (ElapsedTicks(_clock) != _originTicks)
            {
                throw new NotSupportedException("Stored and reported Stopwatch ticks disagree.");
            }
        }
        catch
        {
            _clock.Start();
            throw;
        }
    }

    public void AdvanceTo(TimeSpan position)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(position, _position);

        // Round from an absolute offset instead of accumulating fractional frames.
        var ticks = ((Int128)position.Ticks * Stopwatch.Frequency + TimeSpan.TicksPerSecond / 2) / TimeSpan.TicksPerSecond;
        var target = checked((long)(_originTicks + ticks));
        ElapsedTicks(_clock) = target;
        if (_clock.ElapsedTicks != target)
        {
            throw new NotSupportedException("The clock did not adopt the requested time.");
        }

        _position = position;
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_isDisposed)
        {
            return;
        }

        // Resume from the last sample. Resetting to the entry value would rewind
        // animations committed inside the scope.
        _clock.Start();
        _isDisposed = true;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_elapsed")]
    private static extern ref long ElapsedTicks(Stopwatch clock);
}
