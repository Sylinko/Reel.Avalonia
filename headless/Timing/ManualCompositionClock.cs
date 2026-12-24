using Avalonia.Rendering.Composition;
using Reel.Avalonia.Internals;

namespace Reel.Avalonia.Timing;

/// <summary>
/// Exclusive control of the shared UI-thread Headless compositor.
/// A step changes the time of subsequent commits and renders; it does not request a draw.
/// </summary>
internal sealed class ManualCompositionClock(Compositor compositor)
    : ManualStopwatch(compositor, AvaloniaInternals.CompositionClock);
