using Avalonia;
using Avalonia.Threading;
using Reel.Avalonia.Capture;

namespace Reel.Avalonia;

/// <summary>
/// Time base for a delay scheduled inside a shot.
/// </summary>
public enum ShotTime
{
    /// <summary>
    /// Advance with the application's controlled clock, including deadlines between frames.
    /// </summary>
    Adjusted,

    /// <summary>
    /// Use real elapsed time, independent of the speed of recording.
    /// </summary>
    Wall
}

/// <summary>
/// A forward-only, synchronous script on the UI thread. Frame is the next sample
/// to record: AdvanceToFrame(18) writes frames 0 through 17, then cues frame 18.
/// </summary>
public sealed class Shot
{
    /// <summary>Zero-based position of the next output frame.</summary>
    public int Frame { get; private set; }

    /// <summary>Output samples per second, independent of render speed.</summary>
    public int Fps { get; }

    /// <summary>Current cue time on the output grid.</summary>
    public TimeSpan Position => TimeAt(Frame, Fps);

    /// <summary>
    /// The adjusted clock for application code. Pass <see cref="CancellationToken"/> to
    /// outstanding waits; this clock stops advancing when the shot ends.
    /// </summary>
    public TimeProvider TimeProvider { get; }

    /// <summary>
    /// Cancelled when playback ends (including a successful cut), on external cancellation
    /// or when the recorder exhausts its real-time budget.
    /// </summary>
    public CancellationToken CancellationToken { get; }

    private readonly Action<TimeSpan> _advance;
    private readonly Action<int, TimeSpan> _sample;
    private readonly List<ShotMarker> _markers;
    private readonly MotionTracker _motion;
    private readonly Func<ICaptureRegion, PixelRect> _resolveRegion;
    private bool _isActive;
    private bool _isStepping;

    internal Shot(
        int fps,
        Action<TimeSpan> advance,
        Action<int, TimeSpan> sample,
        List<ShotMarker> markers,
        MotionTracker motion,
        Func<ICaptureRegion, PixelRect> resolveRegion,
        TimeProvider timeProvider,
        CancellationToken token)
    {
        Fps = fps;
        _advance = advance;
        _sample = sample;
        _markers = markers;
        _motion = motion;
        _resolveRegion = resolveRegion;
        TimeProvider = timeProvider;
        CancellationToken = token;
    }

    /// <summary>
    /// Schedule a delay on the adjusted clock or in real time. This does not advance the shot.
    /// Await it in application code and drive that task with <see cref="RunUntil(Task, int)"/>.
    /// Either the optional caller token or the end of playback cancels a pending delay.
    /// </summary>
    public Task Delay(TimeSpan duration, ShotTime time = ShotTime.Adjusted, CancellationToken cancellationToken = default)
    {
        var clock = time switch
        {
            ShotTime.Adjusted => TimeProvider,
            ShotTime.Wall => TimeProvider.System,
            _ => throw new ArgumentOutOfRangeException(nameof(time))
        };
        if (!cancellationToken.CanBeCanceled || cancellationToken == CancellationToken)
        {
            return Task.Delay(duration, clock, CancellationToken);
        }
        return DelayLinkedAsync();

        async Task DelayLinkedAsync()
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken, cancellationToken);
            await Task.Delay(duration, clock, linked.Token);
        }
    }

    /// <summary>Record the next count frames.</summary>
    public void AdvanceFrames(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        AdvanceToFrame(checked(Frame + count));
    }

    /// <summary>Record up to, but not including, the requested frame.</summary>
    public void AdvanceToFrame(int frame)
    {
        CheckActive();
        ArgumentOutOfRangeException.ThrowIfLessThan(frame, Frame);
        while (Frame < frame)
        {
            Step();
        }
    }

    /// <summary>Record a duration rounded to the nearest whole frame, ties up.</summary>
    public void AdvanceBy(TimeSpan duration) => AdvanceFrames(FramesAt(duration));

    /// <summary>Cue an absolute position rounded to the nearest whole frame, ties up.</summary>
    public void AdvanceTo(TimeSpan position) => AdvanceToFrame(FramesAt(position));

    /// <summary>Record while waiting. Propagates cancellation or failure of the operation.</summary>
    public void RunUntil(Task task, int maxFrames)
    {
        ArgumentNullException.ThrowIfNull(task);
        RunUntil(() => task.IsCompleted, maxFrames);
        task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Test immediately and at each subsequent frame boundary. Throws TimeoutException
    /// if the condition is still false after maxFrames samples. Does not wait for a paint.
    /// </summary>
    public void RunUntil(Func<bool> condition, int maxFrames)
    {
        CheckActive();
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentOutOfRangeException.ThrowIfNegative(maxFrames);
        var start = Frame;
        while (!condition())
        {
            if (Frame - start >= maxFrames)
            {
                throw new TimeoutException($"Condition not met by frame {Frame} (started at {start}, limit {maxFrames} frames).");
            }
            Step();
        }
    }

    /// <summary>Mark the current cue, not necessarily the first visible effect of an input.</summary>
    public void Mark(string name)
    {
        CheckActive();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _markers.Add(new ShotMarker(name, Frame, Position.Ticks));
    }

    /// <summary>
    /// Track changes in recording-local pixels before encoder padding, from this cue until StopWatching or the cut.
    /// The name must be unique within the take. Leave maxStillFrames null to observe only;
    /// otherwise report runs of more than this many consecutive unchanged samples.
    /// </summary>
    public void WatchMotion(string name, PixelRect region, int? maxStillFrames = null)
    {
        CheckMotionCue();
        _motion.Start(name, region, Frame, maxStillFrames);
    }

    /// <summary>
    /// Require a change in recording-local pixels followed by at least minTailFrames unchanged samples before
    /// StopWatching or the cut. An unmet expectation appears in Take.Review, not as a recording error.
    /// </summary>
    public void ExpectMotion(string name, PixelRect region, int minTailFrames = 0)
    {
        CheckMotionCue();
        ArgumentOutOfRangeException.ThrowIfNegative(minTailFrames);
        _motion.Start(name, region, Frame, maxStillFrames: null, minTailFrames);
    }

    /// <summary>
    /// Stop a motion watch before the next sample. At least one sample must have been watched.
    /// </summary>
    public void StopWatching(string name)
    {
        CheckMotionCue();
        _motion.Stop(name, Frame);
    }

    /// <summary>End at an exclusive frame boundary. CutAtFrame(204) makes a 204-frame take.</summary>
    public ShotEnd CutAtFrame(int frame)
    {
        CheckActive();
        ArgumentOutOfRangeException.ThrowIfLessThan(frame, Math.Max(1, Frame));
        return new ShotEnd(this, frame);
    }

    /// <summary>End after count more samples. Use zero to cut at the current boundary.</summary>
    public ShotEnd CutAfterFrames(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return CutAtFrame(checked(Frame + count));
    }

    internal PixelRect ResolveRegion(ICaptureRegion region)
    {
        CheckMotionCue();
        ArgumentNullException.ThrowIfNull(region);
        return _resolveRegion(region);
    }

    internal static TimeSpan TimeAt(int frame, int fps) =>
        TimeSpan.FromTicks((frame * TimeSpan.TicksPerSecond + fps / 2) / fps);

    internal void Play(Func<Shot, ShotEnd> play)
    {
        _isActive = true;
        try
        {
            _advance(TimeSpan.Zero);
            var end = play(this);
            CheckActive();
            if (end.Owner != this || end.Frame < Frame)
            {
                throw new InvalidOperationException("Return a cut from this shot at or after the current frame.");
            }

            while (Frame < end.Frame)
            {
                // Don't pump the application beyond the last requested sample.
                Step(advance: Frame + 1 < end.Frame);
            }
        }
        finally
        {
            _isActive = false;
        }
    }

    private int FramesAt(TimeSpan time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(time, TimeSpan.Zero);
        return checked((int)(((Int128)time.Ticks * Fps + TimeSpan.TicksPerSecond / 2) / TimeSpan.TicksPerSecond));
    }

    private void Step(bool advance = true)
    {
        CancellationToken.ThrowIfCancellationRequested();
        if (_isStepping)
        {
            throw new InvalidOperationException("Do not advance a shot from a dispatcher or render callback.");
        }
        _isStepping = true;
        try
        {
            _sample(Frame, Position);
            Frame = checked(Frame + 1);
            if (advance)
            {
                _advance(Position);
            }
        }
        finally
        {
            _isStepping = false;
        }
    }

    private void CheckMotionCue()
    {
        CheckActive();
        if (_isStepping)
        {
            throw new InvalidOperationException("Change motion watches between samples, not inside a dispatcher or render callback.");
        }
    }

    private void CheckActive()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_isActive)
        {
            throw new InvalidOperationException("Use the shot only inside its recording callback.");
        }
        CancellationToken.ThrowIfCancellationRequested();
    }
}

/// <summary>
/// Exclusive end of the current shot. Returning a cut keeps the script synchronous:
/// an async lambda cannot accidentally become an async void callback.
/// </summary>
public sealed class ShotEnd
{
    internal Shot Owner { get; }
    internal int Frame { get; }

    internal ShotEnd(Shot owner, int frame)
    {
        Owner = owner;
        Frame = frame;
    }
}
