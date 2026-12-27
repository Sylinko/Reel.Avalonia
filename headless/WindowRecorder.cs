using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Reel.Avalonia.Capture;
using Reel.Avalonia.Internals;
using Reel.Avalonia.Timing;

namespace Reel.Avalonia;

/// <summary>
/// Records a fixed-size Avalonia window. Attach before the first Show; the caller
/// owns the window. Version one requires an isolated, UI-thread-rendered Headless
/// application with a real software framebuffer (UseHeadlessDrawing = false).
/// </summary>
public sealed class WindowRecorder : IDisposable
{
    private readonly Window _window;
    private readonly FrameSampler _sampler = new();
    private readonly HeadlessFrameSource _source;
    private bool _isRecording;
    private bool _isDisposed;

    private WindowRecorder(Window window)
    {
        _window = window;
        _source = new HeadlessFrameSource(window, _sampler.Observe);
    }

    /// <summary>Observe the target on its UI thread. Setup frames are not output samples.</summary>
    public static WindowRecorder Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        Dispatcher.UIThread.VerifyAccess();
        return new WindowRecorder(window);
    }

    /// <summary>
    /// Run one synchronous shot on the UI thread, then finish writing asynchronously.
    /// The recorder owns output for this call. Use Shot.RunUntil for asynchronous
    /// application work. Do not enter another dispatcher loop during playback.
    /// </summary>
    /// <param name="output">Fresh destination for this take. Cannot be reused.</param>
    /// <param name="fps">Positive integer samples per second, up to 1000.</param>
    /// <param name="play">Return a cut from the supplied shot.</param>
    /// <param name="cancellationToken">Cancels between steps and during cooperative output.</param>
    /// <param name="timeout">Real time budget, five minutes by default. Cannot preempt blocking user code.</param>
#pragma warning disable CA1068 // Keep the fourth positional argument compatible with existing shot scripts.
    public Task<Take> RecordAsync(
        IFrameOutput output,
        int fps,
        Func<Shot, ShotEnd> play,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null) =>
        RecordAsync(output, fps, null, play, cancellationToken, timeout);

    /// <summary>
    /// Record a fixed crop of the composited window. Resolve the region once on the UI thread
    /// after initial layout and before play. Later movement never changes the framing.
    /// </summary>
    /// <param name="output">Fresh destination owned by the recorder for this take.</param>
    /// <param name="fps">Positive integer samples per second, up to 1000.</param>
    /// <param name="region">A fixed region such as <see cref="CaptureRegion.FromControl"/>, or null for the full window.</param>
    /// <param name="play">Synchronous script. Pixel watches use the recorded image's origin.</param>
    /// <param name="cancellationToken">Cancels between steps and during cooperative output.</param>
    /// <param name="timeout">Real time budget, five minutes by default.</param>
    public async Task<Take> RecordAsync(
        IFrameOutput output,
        int fps,
        ICaptureRegion? region,
        Func<Shot, ShotEnd> play,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null)
#pragma warning restore CA1068
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(play);
        ArgumentOutOfRangeException.ThrowIfLessThan(fps, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fps, 1000);
        if (_isRecording || !_window.IsVisible)
        {
            throw new InvalidOperationException("Show the window and await the previous recording before starting a take.");
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(timeout ?? TimeSpan.FromMinutes(5));
        _isRecording = true;
        try
        {
            await using (output)
            {
                budget.Token.ThrowIfCancellationRequested();
                // Never begin a second take from a cached frame after capture itself failed.
                _source.ThrowIfFailed();
                var path = output.ReportPath;
                if (path != null && (File.Exists(path) || Directory.Exists(path)))
                {
                    throw new IOException($"Refusing to overwrite the timeline: {path}");
                }

                var take = await PlayAsync(output, fps, region, play, budget.Token);
                budget.Token.ThrowIfCancellationRequested();
                await output.CompleteAsync(budget.Token);
                if (path != null)
                {
                    await take.SaveAsync(path);
                }

                return take;
            }
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested && budget.IsCancellationRequested)
        {
            throw new TimeoutException("The recording exceeded its real-time budget.", error);
        }
        finally
        {
            _isRecording = false;
        }
    }

    /// <summary>Stop observing on the UI thread. Does not close the window.</summary>
    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_isDisposed)
        {
            return;
        }

        if (_isRecording)
        {
            throw new InvalidOperationException("Await RecordAsync before detaching the recorder.");
        }

        _isDisposed = true;
        _source.Dispose();
    }

    private async Task<Take> PlayAsync(
        IFrameOutput output, int fps, ICaptureRegion? region, Func<Shot, ShotEnd> play, CancellationToken token)
    {
        var markers = new List<ShotMarker>();
        var captures = new List<FrameCapture>();
        var frames = new List<FrameSample>();
        var motion = new MotionTracker();
        using var worker = CancellationTokenSource.CreateLinkedTokenSource(token);
        var writer = new FrameQueue(3, WriteAsync, cancellationToken: worker.Token);
        long origin;
        PixelRect? crop = null;
        PixelRect recorded;
        try
        {
            // No asynchronous suspension while any of the shared clocks is stopped.
            var compositor = _source.Compositor;
            using var server = new ManualCompositionClock(compositor);
            using var media = new ManualMediaClock(compositor);
            using var dispatcher = new ManualDispatcherClock(compositor);
            origin = server.Origin.Ticks;
            _sampler.Begin(captures);
            try
            {
                // Pending application delays end at the cut. The independent writer
                // token remains valid while it drains the last frames and publishes.
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
                var shot = new Shot(fps, Advance, Sample, markers, motion, ResolveWatch, dispatcher.ApplicationTime, lifetime.Token);
                try
                {
                    shot.Play(current =>
                    {
                        // Shot.Play has pumped the initial dispatcher jobs. Frame the scene
                        // now, before the first scripted action can move a target.
                        if (region != null)
                        {
                            crop = region.Resolve(_window);
                            _sampler.SetRegion(crop.Value);
                        }
                        return play(current);
                    });
                }
                finally
                {
                    lifetime.Cancel();
                }
            }
            finally
            {
                _sampler.End();
            }

            recorded = crop ?? new PixelRect(_sampler.Size);

            // Shot.Play runs synchronously and deactivates the shot before these clock scopes end.
            // ReSharper disable AccessToDisposedClosure
            void Advance(TimeSpan at) => dispatcher.PumpTo(at, media, server, cancellationToken: token);
            // ReSharper restore AccessToDisposedClosure

            void Sample(int index, TimeSpan position)
            {
                Pulse(token);
                _source.ThrowIfFailed();
                frames.Add(_sampler.Sample(index, position, writer, motion));
            }
        }
        catch
        {
            await worker.CancelAsync();
            try
            {
                await writer.DisposeAsync();
            }
            catch (OperationCanceledException) when (worker.IsCancellationRequested)
            {
                // Stopping the worker must not replace a script failure.
            }

            throw;
        }

        await writer.DisposeAsync();
        var counts = writer.Counts;
        if (counts.Written != frames.Count || counts.Dropped != 0)
        {
            throw new IOException($"Expected {frames.Count} samples but wrote {counts.Written}.");
        }

        var regions = motion.Complete(frames);
        return new Take(fps, recorded.Width, recorded.Height, origin, checked((int)counts.Dropped),
            markers, captures, frames, regions, recorded.Position);

        PixelRect ResolveWatch(ICaptureRegion target)
        {
            var bounds = target.Resolve(_window);
            if (crop is not { } area) return bounds;

            var visible = bounds.Intersect(area);
            if (visible == default)
            {
                throw new ArgumentOutOfRangeException(nameof(target), bounds, "The motion target is outside the recorded area.");
            }
            return new PixelRect(visible.X - area.X, visible.Y - area.Y, visible.Width, visible.Height);
        }

        ValueTask WriteAsync(BufferedFrame frame, CancellationToken writerToken) =>
            output.WriteAsync(new VideoFrame(checked((int)frame.Number - 1), fps, frame.Size, frame.Pixels), writerToken);
    }

    private void Pulse(CancellationToken token)
    {
        if (!_window.IsVisible)
        {
            throw new InvalidOperationException("The recorded window was hidden or closed during playback.");
        }

        var pulsed = false;
        _window.RequestAnimationFrame(_ => pulsed = true);

        // A pending batch may defer the callback. Keep the same request.
        for (var attempt = 0; attempt < 8; attempt++)
        {
            AvaloniaInternals.RunJobs(Dispatcher.UIThread, token);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (pulsed)
            {
                return;
            }
        }

        throw new TimeoutException("The Headless window did not dispatch an animation pulse.");
    }
}
