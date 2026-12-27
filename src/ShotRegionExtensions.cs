using Avalonia.Controls;

namespace Reel.Avalonia;

/// <summary>
/// Motion watches measured from the live layout. The observed rectangle stays fixed
/// in the recording even if the target subsequently moves.
/// </summary>
// Keep the original PixelRect instance methods unambiguous for default and target-typed new.
public static class ShotRegionExtensions
{
    /// <summary>
    /// Observe a control's bounds at this cue. Only the part inside the recording is watched.
    /// </summary>
    public static void WatchMotion(this Shot shot, string name, Control control, int? maxStillFrames = null) =>
        shot.WatchMotion(name, CaptureRegion.FromControl(control), maxStillFrames);

    /// <summary>
    /// Observe a region at this cue. Omit maxStillFrames to measure changes without flagging pauses.
    /// </summary>
    public static void WatchMotion(this Shot shot, string name, ICaptureRegion region, int? maxStillFrames = null)
    {
        ArgumentNullException.ThrowIfNull(shot);
        shot.WatchMotion(name, shot.ResolveRegion(region), maxStillFrames);
    }

    /// <summary>
    /// Require motion in a control's bounds followed by at least minTailFrames still frames.
    /// </summary>
    public static void ExpectMotion(this Shot shot, string name, Control control, int minTailFrames = 0) =>
        shot.ExpectMotion(name, CaptureRegion.FromControl(control), minTailFrames);

    /// <summary>
    /// Require motion in a region followed by at least minTailFrames still frames.
    /// The target must overlap the recording at this cue.
    /// </summary>
    public static void ExpectMotion(this Shot shot, string name, ICaptureRegion region, int minTailFrames = 0)
    {
        ArgumentNullException.ThrowIfNull(shot);
        shot.ExpectMotion(name, shot.ResolveRegion(region), minTailFrames);
    }
}
