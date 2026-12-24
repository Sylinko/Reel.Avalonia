using Avalonia;
using Avalonia.Platform;

namespace Reel.Avalonia.Capture;

internal delegate void FrameConsumer(RenderedFrame frame);

/// <summary>
/// A synchronous view of the renderer's locked pixels. Copy the required rows before
/// returning from the consumer; the platform may immediately reuse the backing store.
/// </summary>
internal readonly ref struct RenderedFrame
{
    /// <summary>
    /// The compositor's animation time for this render pass, relative to its own clock.
    /// Multiple targets may share this value.
    /// </summary>
    public TimeSpan CompositionTime { get; }

    /// <summary>
    /// Stopwatch ticks sampled at framebuffer release, before the consumer runs.
    /// This is not a display presentation timestamp.
    /// </summary>
    public long CaptureTimestamp { get; }

    public PixelSize Size { get; }
    public Vector Dpi { get; }
    public PixelFormat Format { get; }
    public AlphaFormat AlphaFormat { get; }
    public int RowBytes { get; }
    public ReadOnlySpan<byte> Pixels { get; }

    // The borrowed span uses a native pointer; older targets require an unsafe context.
    // ReSharper disable once RedundantUnsafeContext
    internal unsafe RenderedFrame(ILockedFramebuffer buffer, TimeSpan compositionTime, long captureTimestamp)
    {
        CompositionTime = compositionTime;
        CaptureTimestamp = captureTimestamp;
        Size = buffer.Size;
        Dpi = buffer.Dpi;
        Format = buffer.Format;
        AlphaFormat = buffer.AlphaFormat;
        RowBytes = buffer.RowBytes;
        Pixels = new ReadOnlySpan<byte>(buffer.Address.ToPointer(), checked(RowBytes * Size.Height));
    }
}
