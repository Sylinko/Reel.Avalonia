using Avalonia;
using Avalonia.Controls;

namespace Reel.Avalonia;

/// <summary>
/// Describes a fixed shot or motion watch in window coordinates. Use <see cref="CaptureRegion"/>
/// for built-in regions or implement this interface to share a framing rule across shots.
/// </summary>
public interface ICaptureRegion
{
    /// <summary>
    /// Return a finite, nonempty rectangle in client DIPs. Reel calls this on the UI thread
    /// after layout, once before playback for framing or once at the cue for a watch.
    /// Reel handles client clipping, render scaling and conversion to recording coordinates.
    /// </summary>
    Rect GetBounds(Window window);
}
