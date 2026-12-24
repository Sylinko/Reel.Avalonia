using Avalonia.Rendering.Composition;
using Reel.Avalonia.Internals;

namespace Reel.Avalonia.Timing;

/// <summary>
/// Controls the UI-side time sampled by ordinary animations and RequestAnimationFrame.
/// This is shared by all windows in the current Headless application, not the server clock.
/// </summary>
internal sealed class ManualMediaClock(Compositor compositor)
    : ManualStopwatch(compositor, static _ => AvaloniaInternals.MediaClock());
