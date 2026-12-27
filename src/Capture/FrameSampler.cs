using System.Diagnostics;
using Avalonia;
using Avalonia.Platform;

namespace Reel.Avalonia.Capture;

// Keep the latest unlock, including intermediate renders between two cues.
// Copy borrowed rows under the lock; normalize only the frames actually sampled.
internal sealed class FrameSampler
{
    public PixelSize Size => _latest.Size;

    private BufferedFrame _latest;
    private ReadOnlyMemory<byte> _previousSample;
    private byte[] _pixels = [];
    private List<FrameCapture>? _captures;
    private bool _hasSample;
    private bool _isFresh;
    private long _stepStart;

    public void Observe(RenderedFrame frame)
    {
        if (frame.Format != PixelFormat.Bgra8888 && frame.Format != PixelFormat.Rgba8888)
        {
            throw new NotSupportedException($"Expected a BGRA8 or RGBA8 framebuffer, got {frame.Format}.");
        }
        if (_hasSample && frame.Size != Size)
        {
            throw new InvalidOperationException($"The window changed pixel size during recording: {Size} to {frame.Size}.");
        }

        var stride = checked(frame.Size.Width * 4);
        var length = checked(stride * frame.Size.Height);
        if (_pixels.Length != length)
        {
            _pixels = GC.AllocateUninitializedArray<byte>(length);
        }
        if (stride == frame.RowBytes)
        {
            frame.Pixels.CopyTo(_pixels);
        }
        else
        {
            for (var y = 0; y < frame.Size.Height; y++)
            {
                frame.Pixels.Slice(y * frame.RowBytes, stride).CopyTo(_pixels.AsSpan(y * stride));
            }
        }

        _isFresh = true;
        _latest = new BufferedFrame(
            _latest.Number + 1,
            frame.CompositionTime,
            frame.CaptureTimestamp,
            frame.Size,
            frame.Dpi,
            frame.Format,
            frame.AlphaFormat,
            stride,
            _pixels);
        _captures?.Add(new FrameCapture(frame.CompositionTime.Ticks, frame.CaptureTimestamp));
    }

    public void Begin(List<FrameCapture> captures)
    {
        _stepStart = Stopwatch.GetTimestamp();
        _captures = captures;
        if (_latest.Number > 0)
        {
            captures.Add(new FrameCapture(_latest.CompositionTime.Ticks, _latest.CaptureTimestamp));
        }
    }

    public void End()
    {
        _captures = null;
        _previousSample = default;
        _hasSample = false;
    }

    public FrameSample Sample(int index, TimeSpan position, FrameQueue writer, MotionTracker motion)
    {
        if (_captures is not { Count: > 0 })
        {
            throw new InvalidOperationException("No framebuffer was captured before the first sample.");
        }

        var held = _hasSample && !_isFresh;
        if (_isFresh)
        {
            Normalize(_pixels, _latest.Format, _latest.AlphaFormat);
            _latest = _latest with { Format = PixelFormat.Rgba8888, AlphaFormat = AlphaFormat.Unpremul };
            _isFresh = false;
        }
        _hasSample = true;

        // End the step before image analysis, as for takes without motion watches.
        var stepTicks = Stopwatch.GetElapsedTime(_stepStart).Ticks;
        // Compare before submitting: the queue may give us the very same slot back.
        // The writer only reads these bytes. No extra image copy or queue lock is needed.
        var previous = _previousSample.Span;
        var current = _latest.Pixels.Span;
        var changed = !held && !current.SequenceEqual(previous);
        motion.Observe(index, Size, previous, current, changed);
        var (submitted, waitTicks) = writer.WriteSample(_latest);
        _previousSample = submitted;
        _stepStart = Stopwatch.GetTimestamp();
        return new FrameSample(index, position.Ticks, _captures.Count - 1, held, changed, stepTicks, waitTicks);
    }

    internal static void Normalize(Span<byte> pixels, PixelFormat format, AlphaFormat alpha)
    {
        var swap = format == PixelFormat.Bgra8888;
        if (!swap && alpha == AlphaFormat.Unpremul)
        {
            return;
        }

        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (swap)
            {
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            }

            if (alpha == AlphaFormat.Opaque)
            {
                pixels[i + 3] = 255;
                continue;
            }

            var a = pixels[i + 3];
            if (alpha != AlphaFormat.Premul || a == 255)
            {
                continue;
            }

            for (var c = i; c < i + 3; c++)
            {
                pixels[c] = a == 0 ? (byte)0 : (byte)Math.Min(255, (pixels[c] * 255 + a / 2) / a);
            }
        }
    }
}
