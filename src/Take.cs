using System.Diagnostics;
using System.Text.Json;
using Avalonia;

namespace Reel.Avalonia;

/// <summary>An authored cue at a zero-based output boundary. Time is in 100 ns ticks.</summary>
public readonly record struct ShotMarker(string Name, int Frame, long PositionTicks);

/// <summary>
/// An actual framebuffer unlock. CompositionTicks is the original compositor clock
/// in 100 ns ticks; Timestamp is an independent raw Stopwatch reading, not display time.
/// </summary>
public readonly record struct FrameCapture(long CompositionTicks, long Timestamp);

/// <summary>
/// An output sample referencing the latest source capture. Held means no new unlock;
/// Changed compares the actual RGBA bytes against the previous sample. The first
/// sample is considered changed. PositionTicks, StepTicks (script, dispatcher and
/// rendering before submission) and WriterWaitTicks (waiting for a free slot)
/// are in 100 ns units. Only PositionTicks uses the output timeline.
/// </summary>
public readonly record struct FrameSample(
    int Index,
    long PositionTicks,
    int CaptureIndex,
    bool Held,
    bool Changed,
    long StepTicks,
    long WriterWaitTicks
);

/// <summary>
/// LastChangedFrame and SlowestStepFrame are zero-based. A step includes script
/// work and pumping the UI, not waiting for encoder capacity. Wall-time outliers
/// are leads for inspection, not proof of a freeze or a dropped presentation.
/// </summary>
public readonly record struct TakeDiagnostics(
    int LastChangedFrame,
    int LongestHeldRun,
    int SlowestStepFrame,
    double SlowestStepMs,
    double TotalWriterWaitMs
);

/// <summary>Timing evidence for one completed recording. No pixel buffers are retained.</summary>
public sealed class Take : IReviewSource
{
    /// <summary>Serialized review selection and track layout version.</summary>
    public int ReviewVersion => ReviewPlan.CurrentVersion;

    /// <summary>Output frames per second.</summary>
    public int Fps { get; }

    /// <summary>
    /// Position of the recorded top left pixel in the window's client framebuffer.
    /// Add this offset to a motion report's X and Y to recover window coordinates.
    /// </summary>
    public PixelPoint SourceOrigin { get; }

    /// <summary>Recorded width in physical pixels, before any encoder padding.</summary>
    public int Width { get; }

    /// <summary>Recorded height in physical pixels, before any encoder padding.</summary>
    public int Height { get; }

    /// <summary>Number of output positions, including holds.</summary>
    public int FrameCount => Frames.Count;

    /// <summary>Length on the output timeline.</summary>
    public TimeSpan Duration => Shot.TimeAt(FrameCount, Fps);

    /// <summary>Frames that reused the previous source capture.</summary>
    public int HeldFrames { get; }

    /// <summary>Samples lost before writing. Fixed-step recording fails rather than dropping frames.</summary>
    public int DroppedFrames { get; }

    /// <summary>Raw Stopwatch ticks per second, for differences between capture timestamps.</summary>
#pragma warning disable CA1822 // System.Text.Json must include the capture clock frequency in every take.
    public long TimestampFrequency => Stopwatch.Frequency;
#pragma warning restore CA1822

    /// <summary>Compositor time at the start of the shot, in 100 ns ticks.</summary>
    public long CompositionOriginTicks { get; }

    /// <summary>Summary of observed motion, holds and real processing time.</summary>
    public TakeDiagnostics Diagnostics { get; }

    /// <summary>
    /// Consecutive unchanged samples after the last full-frame change. A single image has a tail of zero.
    /// </summary>
    public int TailFrames => FrameCount - 1 - Diagnostics.LastChangedFrame;

    /// <summary>
    /// Results of the script's motion checks and the selected frames for visual review.
    /// </summary>
    public TakeReview Review { get; }

    /// <summary>Optional motion watches in the order they were declared.</summary>
    public IReadOnlyList<MotionReport> Regions { get; }

    /// <summary>Steps taking at least one nominal frame period, excluding waits for writer capacity.</summary>
    public IReadOnlyList<TimingInterval> SlowSteps { get; }

    /// <summary>Waits of at least one nominal frame period for a free output slot, not lost samples.</summary>
    public IReadOnlyList<TimingInterval> WriterWaits { get; }

    /// <summary>Input and application cues in script order.</summary>
    public IReadOnlyList<ShotMarker> Markers { get; }

    /// <summary>Source unlocks during stepping, including the last warmup image if available.</summary>
    public IReadOnlyList<FrameCapture> Captures { get; }

    /// <summary>Output timeline. CaptureIndex is a zero-based index into Captures.</summary>
    public IReadOnlyList<FrameSample> Frames { get; }

    internal Take(
        int fps,
        int width,
        int height,
        long origin,
        int dropped,
        List<ShotMarker> markers,
        List<FrameCapture> captures,
        List<FrameSample> frames,
        IReadOnlyList<MotionReport> regions,
        PixelPoint sourceOrigin = default)
    {
        Fps = fps;
        SourceOrigin = sourceOrigin;
        Width = width;
        Height = height;
        CompositionOriginTicks = origin;
        DroppedFrames = dropped;
        var run = 0;
        var longest = 0;
        var lastChange = 0;
        var slowest = frames[0];
        long waited = 0;
        foreach (var frame in frames)
        {
            if (frame.Changed) lastChange = frame.Index;
            if (frame.Held) HeldFrames++;
            run = frame.Held ? run + 1 : 0;
            longest = Math.Max(longest, run);
            if (frame.StepTicks > slowest.StepTicks) slowest = frame;
            waited += frame.WriterWaitTicks;
        }
        Diagnostics = new TakeDiagnostics(
            lastChange,
            longest,
            slowest.Index,
            TimeSpan.FromTicks(slowest.StepTicks).TotalMilliseconds,
            TimeSpan.FromTicks(waited).TotalMilliseconds);
        Markers = markers.AsReadOnly();
        Captures = captures.AsReadOnly();
        Frames = frames.AsReadOnly();
        Regions = regions;
        Review = new TakeReview(this);
        SlowSteps = TimingInterval.Find(frames, fps, static frame => frame.StepTicks);
        WriterWaits = TimingInterval.Find(frames, fps, static frame => frame.WriterWaitTicks);
    }

    internal async Task SaveAsync(string path)
    {
        var staging = $"{path}.{Guid.NewGuid():N}.partial";
        try
        {
            await using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await JsonSerializer.SerializeAsync(stream, this).ConfigureAwait(false);
            }
            File.Move(staging, path);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
