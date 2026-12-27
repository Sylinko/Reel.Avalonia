using System.Collections.ObjectModel;
using Avalonia;

namespace Reel.Avalonia;

/// <summary>
/// A maximal run of unchanged region samples longer than the requested budget.
/// Frames are zero-based and EndFrame is exclusive. HeldFrames counts samples
/// without a new source capture. OutsideChanges counts changes elsewhere in the
/// image during the run. Neither is a count of dropped frames.
/// </summary>
public readonly record struct MotionPause(int StartFrame, int EndFrame, int HeldFrames, int OutsideChanges)
{
    /// <summary>Number of consecutive equal comparisons, including the allowed prefix.</summary>
    public int FrameCount => EndFrame - StartFrame;
}

/// <summary>
/// Changes in a physical pixel rectangle relative to the recorded image. The initial image
/// is a baseline, not motion. A watch starting later compares its first sample
/// with the preceding output frame, including changes made at the starting cue.
/// </summary>
public sealed class MotionReport
{
    /// <summary>Unique watch name within this take.</summary>
    public string Name { get; }

    /// <summary>Left edge relative to the recorded image, before any encoder padding.</summary>
    public int X { get; }

    /// <summary>Top edge relative to the recorded image, in pixels.</summary>
    public int Y { get; }

    /// <summary>Width in source pixels.</summary>
    public int Width { get; }

    /// <summary>Height in source pixels.</summary>
    public int Height { get; }

    /// <summary>First watched output frame.</summary>
    public int StartFrame { get; }

    /// <summary>Exclusive end of the watch, normally the cut.</summary>
    public int EndFrame { get; }

    /// <summary>Allowed consecutive unchanged comparisons, or null to observe without flagging pauses.</summary>
    public int? MaxStillFrames { get; }

    /// <summary>
    /// Required still samples after a change. Zero requires motion alone; null means no transition was required.
    /// </summary>
    public int? MinTailFrames { get; }

    /// <summary>Output indices at which at least one straight RGBA byte in the region changed.</summary>
    public IReadOnlyList<int> ChangedFrames { get; }

    /// <summary>Last observed change, or null if the region never changed during this watch.</summary>
    public int? LastChangedFrame => ChangedFrames.Count == 0 ? null : ChangedFrames[^1];

    /// <summary>
    /// Unchanged samples through the end of the watch. Frame zero has no predecessor and never counts.
    /// </summary>
    public int TailFrames { get; }

    /// <summary>Over-budget intervals in chronological order. A pause is not proof of a UI freeze.</summary>
    public IReadOnlyList<MotionPause> Pauses { get; }

    internal MotionReport(
        string name,
        PixelRect region,
        int startFrame,
        int endFrame,
        int? maxStillFrames,
        int? minTailFrames,
        IReadOnlyList<int> changes,
        IReadOnlyList<FrameSample> frames)
    {
        Name = name;
        X = region.X;
        Y = region.Y;
        Width = region.Width;
        Height = region.Height;
        StartFrame = startFrame;
        EndFrame = endFrame;
        MaxStillFrames = maxStillFrames;
        MinTailFrames = minTailFrames;
        ChangedFrames = changes;

        var firstComparison = Math.Max(1, startFrame);
        TailFrames = endFrame - (LastChangedFrame + 1 ?? firstComparison);
        Pauses = maxStillFrames is { } budget ? FindPauses(firstComparison, budget, frames) : [];
    }

    private ReadOnlyCollection<MotionPause> FindPauses(int start, int budget, IReadOnlyList<FrameSample> frames)
    {
        var pauses = new List<MotionPause>();
        foreach (var change in ChangedFrames)
        {
            AddPause(start, change);
            start = change + 1;
        }
        AddPause(start, EndFrame);
        return pauses.AsReadOnly();

        void AddPause(int first, int end)
        {
            if (end - first <= budget)
            {
                return;
            }

            var held = 0;
            var outside = 0;
            for (var i = first; i < end; i++)
            {
                if (frames[i].Held) held++;
                if (frames[i].Changed) outside++;
            }
            pauses.Add(new MotionPause(first, end, held, outside));
        }
    }
}
