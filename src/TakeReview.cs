using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace Reel.Avalonia;

// Review works on the selected output grid. It needs neither Headless framebuffer
// timestamps nor the Desktop experiment's snapshot timings.
internal interface IReviewSource
{
    int Width { get; }
    int Height { get; }
    int Fps { get; }
    int FrameCount { get; }
    TimeSpan Duration { get; }
    IReadOnlyList<FrameSample> Frames { get; }
    IReadOnlyList<MotionReport> Regions { get; }
    IReadOnlyList<ShotMarker> Markers { get; }
    TakeReview Review { get; }
}

/// <summary>Verdict on the script's explicit motion checks, independent of recording speed.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReviewStatus>))]
public enum ReviewStatus
{
    /// <summary>The script only observed the shot.</summary>
    NotChecked,

    /// <summary>All requested checks passed.</summary>
    Passed,

    /// <summary>One or more motion requirements were not met.</summary>
    NeedsReview
}

/// <summary>The particular motion requirement that was not met.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FindingKind>))]
public enum FindingKind
{
    /// <summary>The watched pixels never changed.</summary>
    MissingMotion,

    /// <summary>The last change was too close to the end of the watch.</summary>
    ShortTail,

    /// <summary>Consecutive unchanged comparisons exceeded the watch's budget.</summary>
    LongPause
}

/// <summary>
/// Evidence in [StartFrame, EndFrame). MissingMotion covers the watch (zero changes vs one required);
/// ShortTail starts at the last change and compares trailing still samples with the minimum;
/// LongPause covers the entire still run and compares its length with the maximum.
/// </summary>
public readonly record struct ReviewFinding(
    FindingKind Kind,
    string Region,
    int StartFrame,
    int EndFrame,
    int ObservedFrames,
    int LimitFrames);

/// <summary>
/// A selected zero-based output frame, why it was selected and the optional region of interest.
/// </summary>
public readonly record struct ReviewFrame(int Index, string Caption, string? Region);

/// <summary>
/// The same review is available in memory and in the recording's JSON timeline.
/// A failed check leaves the recording intact for inspection.
/// </summary>
public sealed class TakeReview
{
    /// <summary>Outcome of authored motion checks only.</summary>
    public ReviewStatus Status { get; }

    /// <summary>Unmet requirements in watch order, with pauses in time order within a watch.</summary>
    public IReadOnlyList<ReviewFinding> Findings { get; }

    /// <summary>Up to nine distinct frames in playback order. Findings take priority over ordinary cues.</summary>
    public IReadOnlyList<ReviewFrame> KeyFrames { get; }

    internal TakeReview(ReviewStatus status, ReviewFinding[] findings, ReviewFrame[] keyFrames)
    {
        Status = status;
        Findings = Array.AsReadOnly(findings);
        KeyFrames = Array.AsReadOnly(keyFrames);
    }

    internal TakeReview(IReviewSource take)
    {
        var findings = new List<ReviewFinding>();
        foreach (var region in take.Regions)
        {
            if (region.MinTailFrames is { } required)
            {
                if (region.LastChangedFrame is not { } last)
                {
                    findings.Add(new ReviewFinding(FindingKind.MissingMotion, region.Name, region.StartFrame, region.EndFrame, 0, 1));
                }
                else if (region.TailFrames < required)
                {
                    findings.Add(new ReviewFinding(FindingKind.ShortTail, region.Name, last, region.EndFrame, region.TailFrames, required));
                }
            }
            if (region.MaxStillFrames is not { } allowed) continue;
            findings.AddRange(region.Pauses.Select(pause => new ReviewFinding(
                FindingKind.LongPause, region.Name, pause.StartFrame, pause.EndFrame, pause.FrameCount, allowed)));
        }
        Findings = findings.AsReadOnly();
        var hasChecks = take.Regions.Any(r => r.MinTailFrames != null || r.MaxStillFrames != null);
        Status = findings.Count > 0 ? ReviewStatus.NeedsReview : hasChecks ? ReviewStatus.Passed : ReviewStatus.NotChecked;
        KeyFrames = SelectFrames(take, findings);
    }

    private static ReadOnlyCollection<ReviewFrame> SelectFrames(IReviewSource take, List<ReviewFinding> findings)
    {
        const int capacity = 9;
        var frames = new SortedDictionary<int, ReviewFrame>();
        var last = take.FrameCount - 1;

        // Reserve the last actual image, even when a marker names the exclusive cut.
        var finalIssue = findings.FindIndex(issue => issue.StartFrame == last);
        Add(last, "Final frame", finalIssue >= 0 ? findings[finalIssue].Region : null);
        foreach (var issue in findings)
        {
            Add(issue.StartFrame, issue.Kind switch
            {
                FindingKind.MissingMotion => "No change",
                FindingKind.ShortTail => "Short tail",
                _ => "Pause"
            }, issue.Region);
        }
        foreach (var issue in findings)
        {
            Add(issue.StartFrame - 1, "Before", issue.Region);
            Add(issue.EndFrame - 1, "End of check", issue.Region);
            if (issue.Kind == FindingKind.LongPause)
            {
                Add(issue.EndFrame, "After pause", issue.Region);
            }
        }
        Add(0, "First frame");
        foreach (var marker in take.Markers)
        {
            Add(marker.Frame, marker.Name);
        }
        foreach (var region in take.Regions)
        {
            if (region.LastChangedFrame is { } index)
            {
                Add(index, "Last change", region.Name);
            }
        }
        Add(take.Frames.Last(frame => frame.Changed).Index, "Last change");

        // Fill gaps with real changes rather than equally spaced copies of a held image.
        while (frames.Count < capacity)
        {
            var best = -1;
            var distance = 0;
            var previous = 0;
            foreach (var next in frames.Keys)
            {
                for (var i = previous + 1; i < next; i++)
                {
                    var gap = Math.Min(i - previous, next - i);
                    if (gap <= distance || !take.Frames[i].Changed) continue;
                    best = i;
                    distance = gap;
                }
                previous = next;
            }
            if (best < 0) break;
            Add(best, "In motion");
        }
        return new ReadOnlyCollection<ReviewFrame>([.. frames.Values]);

        void Add(int index, string caption, string? region = null)
        {
            if (index >= 0 && index <= last && frames.Count < capacity)
            {
                frames.TryAdd(index, new ReviewFrame(index, caption, region));
            }
        }
    }
}
