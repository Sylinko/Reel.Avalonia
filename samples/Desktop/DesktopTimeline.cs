using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Reel.Avalonia.Capture;
using Reel.Avalonia.Samples.Desktop.Input;

namespace Reel.Avalonia.Samples.Desktop;

// All relative ticks here use TimeSpan units. Available is a UI continuation, not Present.
// The observed width comes from the captured pixels, not from the app's last property change.
internal readonly record struct SnapshotStamp(long Requested, long Available, long Copied, long OutputTicks, double UiProgressAtRequest, int FillPixels);
internal readonly record struct ActionStamp(string Name, long WallTicks, long OutputTicks);

internal sealed class DesktopTimeline(PixelSize size, PixelRect track, double rate, double scale) : IReviewSource
{
    public int Width => size.Width;
    public int Height => size.Height;
    public int Fps => 60;
    public int FrameCount => _frames.Count;
    public TimeSpan Duration => Shot.TimeAt(FrameCount, Fps);
    public IReadOnlyList<FrameSample> Frames => _frames;
    public IReadOnlyList<ShotMarker> Markers => _markers;
    public IReadOnlyList<MotionReport> Regions { get; private set; } = [];
    public TakeReview Review => _review ?? throw new InvalidOperationException("The shot is still running.");
    public IReadOnlyList<SnapshotStamp> Snapshots => _snapshots;
    public IReadOnlyList<ActionStamp> Actions => _actions;
    public bool HasCapturedEndpoints =>
        _snapshots[_frames[0].CaptureIndex].FillPixels == 0 && _snapshots[_frames[^1].CaptureIndex].FillPixels >= track.Width - 3;
    public bool IsAccepted => Review.Status == ReviewStatus.Passed && HasCapturedEndpoints;

    private readonly PlaybackMap _time = new(rate);
    private readonly MotionTracker _motion = new();
    private readonly List<ActionStamp> _actions = [];
    private readonly List<SnapshotStamp> _snapshots = [];
    private readonly List<FrameSample> _frames = [];
    private readonly List<ShotMarker> _markers = [];
    private TakeReview? _review;
    private int _watchStart = -1;

    public long Project(long wall) => _time.Project(wall);

    public void Mark(int step, long wall)
    {
        var name = step switch
        {
            0 => "ready",
            1 => "store.open",
            2 => "circle.selected",
            3 => "install.start",
            4 => "install.complete",
            _ => throw new ArgumentOutOfRangeException(nameof(step))
        };
        switch (step)
        {
            case 3: _time.Begin(wall); break;
            case 4: _time.End(wall); break;
        }
        var ticks = _time.Project(wall);
        // Use the rounded output grid even when the exact boundary rounds upward.
        if (step == 3) _watchStart = ticks == 0 ? 0 : PlaybackMap.BucketAt(ticks - 1, Fps) + 1;
        _actions.Add(new ActionStamp(name, wall, ticks));
    }

    // One in-flight compositor job. The next sample closes the previous sample's validity interval.
    // Only two snapshots and the previous selected image are retained, regardless of rehearsal length.
    public async Task CaptureAsync(
        StoreWindow target, IFrameOutput output, Func<long> now, CancellationToken token)
    {
        var visual = ElementComposition.GetElementVisual(target) ?? throw new InvalidOperationException("Missing window visual.");
        var bytes = checked(size.Width * size.Height * 4);
        var pending = new byte[bytes];
        var current = new byte[bytes];
        var previous = new byte[bytes];
        using var readback = new RenderTargetBitmap(size);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var progress = target.AnimationProgress;
            var requested = now();
            using var image = await visual.Compositor.CreateCompositionVisualSnapshot(visual, target.RenderScaling);
            var available = now();
            if (image.PixelSize != size || !target.RenderScaling.Equals(scale))
            {
                throw new InvalidOperationException("The client pixel size or monitor scale changed during capture.");
            }
            // On the software surface CopyPixels has to redraw the bitmap. Its default
            // source rectangle is in DIPs; Skia samples in pixels. Specify both rectangles
            // in pixels to avoid a second zoom and clipping on high-DPI displays.
            if (image.Format == null || image.AlphaFormat == null)
            {
                var bounds = new Rect(0, 0, size.Width, size.Height);
                using (var context = readback.CreateDrawingContext())
                {
                    context.DrawImage(image, bounds, bounds);
                }
                Copy(readback, current);
            }
            else
            {
                Copy(image, current);
            }
            var copied = now();
            var projected = _time.Project(available);
            var index = _snapshots.Count;
            _snapshots.Add(new SnapshotStamp(requested, available, copied, projected, progress, MeasureFill(current)));
            if (index > 0)
            {
                await EmitUntilAsync(index - 1, pending, projected);
            }
            (pending, current) = (current, pending);
            if (target.Installation.IsFaulted || target.Installation.IsCanceled) await target.Installation;
            if (!_time.ReachedTail(requested, TimeSpan.FromMilliseconds(550))) continue;

            // Include the last observation once, at the first grid position on or after its timestamp.
            await EmitUntilAsync(index, pending, Duration.Ticks + 1);
            break;
        }

        if (_watchStart < 0 || _watchStart >= FrameCount) throw new InvalidOperationException("Missing installation cue.");
        // Preserve exact action times in Actions. For visual review select an output
        // sourced from a request *after* the action, not an older image held at the cue.
        foreach (var action in _actions)
        {
            var index = _frames.FindIndex(frame => _snapshots[frame.CaptureIndex].Requested >= action.WallTicks);
            if (index >= 0) _markers.Add(new ShotMarker(action.Name, index, _frames[index].PositionTicks));
        }

        Regions = _motion.Complete(_frames);
        _review = new TakeReview(this);
        return;

        async Task EmitUntilAsync(int source, byte[] pixels, long exclusive)
        {
            var stamp = _snapshots[source];
            var first = true;
            while (Duration.Ticks < exclusive)
            {
                token.ThrowIfCancellationRequested();
                var index = FrameCount;
                if (index == _watchStart) _motion.Start("install.progress", track, index, maxStillFrames: null, minTailFrames: 6);
                var changed = first && (index == 0 || !pixels.AsSpan().SequenceEqual(previous));
                _motion.Observe(index, size, previous, pixels, changed);
                _frames.Add(new FrameSample(index, Duration.Ticks, source, !first, changed, first ? stamp.Copied - stamp.Requested : 0, 0));
                if (changed) pixels.CopyTo(previous, 0);
                first = false;
                // Never perform the encoder's synchronous work on the UI thread. Await before reusing the buffer.
                var frame = new VideoFrame(index, Fps, size, pixels);
                await Task.Run(async () => await output.WriteAsync(frame, token), token);
            }
        }
    }

    public async Task SaveAsync(string video, string renderer, double animationSpeed, CancellationToken token)
    {
        var path = Path.ChangeExtension(video, ".desktop.json");
        await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, new
            {
                Source = "CompositionVisualSnapshot",
                ReviewVersion = ReviewPlan.CurrentVersion,
                RequestedRenderer = renderer,
                RenderScaling = scale,
                AnimationSpeed = animationSpeed,
                OutputRateDuringInstall = rate,
                TimeSpan.TicksPerSecond,
                Width, Height, Fps, FrameCount, Actions, Markers, Snapshots, Frames, Regions, Review,
                HasCapturedEndpoints, IsAccepted
            }, cancellationToken: token);
        }

        await FFmpeg.SaveContactSheetAsync(new ReviewPlan(this), video, cancellationToken: token);
    }

    private int MeasureFill(byte[] pixels)
    {
        var offset = ((track.Y + track.Height / 2) * Width + track.X) * 4;
        var count = 0;
        for (var x = 0; x < track.Width; x++, offset += 4)
        {
            if (pixels[offset] < 40 && pixels[offset + 1] > 130 && pixels[offset + 2] > 100) count++;
        }
        return count;
    }

    private static void Copy(Bitmap image, byte[] pixels)
    {
        fixed (byte* address = pixels)
        {
            using var buffer = new LockedFramebuffer((IntPtr)address, image.PixelSize, image.PixelSize.Width * 4, image.Dpi,
                PixelFormat.Rgba8888, AlphaFormat.Unpremul, null);
            image.CopyPixels(buffer);
        }
    }
}
