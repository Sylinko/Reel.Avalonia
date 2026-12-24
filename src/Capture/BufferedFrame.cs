using Avalonia;
using Avalonia.Platform;

namespace Reel.Avalonia.Capture;

/// <summary>
/// A snapshot available until the asynchronous writer returns. The queue owns the
/// storage; copy the pixels to retain them beyond that point. Numbers start at one
/// and are assigned before any overflow decision. Both clocks come from RenderedFrame.
/// </summary>
internal readonly record struct BufferedFrame(
    long Number,
    TimeSpan CompositionTime,
    long CaptureTimestamp,
    PixelSize Size,
    Vector Dpi,
    PixelFormat Format,
    AlphaFormat AlphaFormat,
    int RowBytes,
    ReadOnlyMemory<byte> Pixels
);
