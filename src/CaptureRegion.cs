using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Reel.Avalonia;

/// <summary>
/// Create, pad and measure fixed capture regions. Recording and motion watches accept
/// any <see cref="ICaptureRegion"/>, including caller-defined framing rules.
/// </summary>
public static class CaptureRegion
{
    /// <summary>
    /// Frame a control's transformed bounds with optional uniform padding in DIPs.
    /// The recording includes the window's composited pixels, even where another control overlaps.
    /// </summary>
    public static ICaptureRegion FromControl(Control control, double padding = 0)
    {
        ArgumentNullException.ThrowIfNull(control);
        return Create(window => BoundsOf(control, window)).WithPadding(padding);
    }

    /// <summary>
    /// Frame the smallest axis-aligned box containing all the controls, including the space between them.
    /// The list is copied now, but the controls are measured together at resolution time.
    /// </summary>
    public static ICaptureRegion FromControls(params Control[] controls)
    {
        ArgumentNullException.ThrowIfNull(controls);
        if (controls.Length == 0 || Array.IndexOf(controls, null) >= 0)
        {
            throw new ArgumentException("Supply at least one control and no null entries.", nameof(controls));
        }

        var targets = controls.ToArray();
        return Create(window =>
        {
            var bounds = BoundsOf(targets[0], window);
            for (var i = 1; i < targets.Length; i++)
            {
                bounds = bounds.Union(BoundsOf(targets[i], window));
            }
            return bounds;
        });
    }

    /// <summary>
    /// Frame a fixed rectangle in client DIPs, relative to the top left of the recorded window.
    /// </summary>
    public static ICaptureRegion FromRect(Rect bounds)
    {
        Validate(bounds);
        return Create(_ => bounds);
    }

    /// <summary>
    /// Compute custom bounds in window client DIPs on the UI thread after layout.
    /// The callback runs once per use, not once per frame.
    /// </summary>
    public static ICaptureRegion Create(Func<Window, Rect> getBounds)
    {
        ArgumentNullException.ThrowIfNull(getBounds);
        return new ComputedRegion(getBounds);
    }

    /// <summary>
    /// Return a region with uniform padding in DIPs, replacing any previous padding.
    /// </summary>
    public static ICaptureRegion WithPadding(this ICaptureRegion region, double padding) =>
        region.WithPadding(new Thickness(padding));

    /// <summary>
    /// Return a region with nonnegative padding in window DIPs, applied once around the
    /// combined bounds before clipping. Replaces any previous padding.
    /// </summary>
    public static ICaptureRegion WithPadding(this ICaptureRegion region, Thickness padding)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (padding.Left < 0 || padding.Top < 0 || padding.Right < 0 || padding.Bottom < 0 ||
            !double.IsFinite(padding.Left + padding.Top + padding.Right + padding.Bottom))
        {
            throw new ArgumentOutOfRangeException(nameof(padding), "Padding must be finite and nonnegative.");
        }

        var source = region is PaddedRegion padded ? padded.Source : region;
        return padding == default ? source : new PaddedRegion(source, padding);
    }

    /// <summary>
    /// Measure the region in a shown window, clip to the client area and round outwards
    /// to physical pixels. An empty intersection is an error.
    /// </summary>
    public static PixelRect Resolve(this ICaptureRegion region, Window window)
    {
        ArgumentNullException.ThrowIfNull(region);
        ArgumentNullException.ThrowIfNull(window);
        Dispatcher.UIThread.VerifyAccess();
        if (!window.IsVisible)
        {
            throw new InvalidOperationException("Show the window before measuring a capture region.");
        }

        window.UpdateLayout();
        var bounds = region.GetBounds(window);
        Validate(bounds);
        var visible = bounds.Intersect(new Rect(window.ClientSize));
        if (visible.Width <= 0 || visible.Height <= 0)
        {
            throw new InvalidOperationException("The capture region lies outside the window.");
        }
        return PixelRect.FromRect(visible, window.RenderScaling);
    }

    private static Rect BoundsOf(Control control, Window window)
    {
        if (!control.IsEffectivelyVisible || control.TransformToVisual(window) is not { } transform)
        {
            throw new InvalidOperationException("Each target must be visible in the recorded window.");
        }

        // Bounds.Position is in parent coordinates. Start at the local origin so that
        // TransformToVisual includes each ancestor's offset and render transform exactly once.
        var bounds = new Rect(control.Bounds.Size).TransformToAABB(transform);
        Validate(bounds);
        return bounds;
    }

    private static void Validate(Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 ||
            !double.IsFinite(bounds.X) || !double.IsFinite(bounds.Y) ||
            !double.IsFinite(bounds.Right) || !double.IsFinite(bounds.Bottom))
        {
            throw new ArgumentOutOfRangeException(nameof(bounds), "Use a nonempty rectangle with finite edges.");
        }
    }

    private sealed class ComputedRegion(Func<Window, Rect> getBounds) : ICaptureRegion
    {
        public Rect GetBounds(Window window) => getBounds(window);
    }

    private sealed class PaddedRegion(ICaptureRegion source, Thickness padding) : ICaptureRegion
    {
        public ICaptureRegion Source { get; } = source;

        public Rect GetBounds(Window window)
        {
            var bounds = Source.GetBounds(window);
            // Padding must not turn a missing target into a valid patch of background.
            Validate(bounds);
            return bounds.Inflate(padding);
        }
    }
}
