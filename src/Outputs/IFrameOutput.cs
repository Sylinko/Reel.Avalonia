using Avalonia;

// Outputs is a source grouping; callers use the same namespace for shots and destinations.
// ReSharper disable once CheckNamespace
namespace Reel.Avalonia;

/// <summary>
/// A zero-based output sample. Pixels are packed, top-down, straight-alpha RGBA8
/// and remain valid only until the output's WriteAsync returns.
/// </summary>
public readonly record struct VideoFrame(int Index, int Fps, PixelSize Size, ReadOnlyMemory<byte> Pixels);

/// <summary>
/// A destination for one take. RecordAsync owns and disposes it. Writes are serialized
/// on a background worker; do not wait for the UI thread. Retain pixels only by copying.
/// </summary>
public interface IFrameOutput : IAsyncDisposable
{
    /// <summary>
    /// Where Reel should write the JSON timeline after a successful take, or null for no file.
    /// </summary>
    string? ReportPath { get; }

    /// <summary>
    /// Consumes one output frame, including any held samples. Frames start at zero.
    /// </summary>
    ValueTask WriteAsync(VideoFrame frame, CancellationToken cancellationToken);

    /// <summary>
    /// Finishes a successful stream after the last write. On failure or cancellation,
    /// disposal must release any unfinished output without publishing it as complete.
    /// </summary>
    ValueTask CompleteAsync(CancellationToken cancellationToken);
}
