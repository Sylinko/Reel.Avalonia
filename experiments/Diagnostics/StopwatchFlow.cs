using System.Diagnostics;

namespace Reel.Avalonia.Experiments.Diagnostics;

internal enum StopwatchOperation
{
    Timestamp,
    ElapsedToNow,
    ElapsedBetween
}

internal readonly record struct StopwatchObservation(
    int Site, StopwatchOperation Operation, int Frame, long PositionTicks, long Start, long End);

internal sealed record ClockLink(int From, int To, int Via, int Uses, int CrossFrameUses,
    int StartFrame, int EndFrame, double RealMilliseconds, double ShotMilliseconds);

internal sealed record ClockGroup(int[] Sites, int CrossFrameUses, ClockLink[] Links);

internal sealed record StopwatchFlow(ClockGroup[] Groups, int MissingOperands, int AmbiguousOperands)
{
    // Link actual timestamp values, not methods with similar names or nearby execution times.
    // A two-argument subtraction connects its two producers but never reads "now" itself.
    public static StopwatchFlow Analyze(IReadOnlyList<StopwatchObservation> observations)
    {
        var origins = new Dictionary<long, StopwatchObservation?>();
        foreach (var item in observations)
        {
            if (item.Operation == StopwatchOperation.Timestamp && !origins.TryAdd(item.End, item))
            {
                origins[item.End] = null;
            }
        }

        var seen = new HashSet<long>();
        var missing = 0;
        var ambiguous = 0;
        var edges = new Dictionary<(int From, int To, int Via), List<Interval>>();
        foreach (var use in observations)
        {
            if (use.Operation == StopwatchOperation.Timestamp)
            {
                seen.Add(use.End);
                continue;
            }

            var start = Find(use.Start);
            var end = use.Operation == StopwatchOperation.ElapsedToNow ? use : Find(use.End);
            if (start is not { } a || end is not { } b)
            {
                continue;
            }

            var key = (a.Site, b.Site, use.Site);
            if (!edges.TryGetValue(key, out var intervals))
            {
                intervals = [];
                edges.Add(key, intervals);
            }

            intervals.Add(new Interval(a.Frame, b.Frame, Stopwatch.GetElapsedTime(a.End, b.End).TotalMilliseconds,
                TimeSpan.FromTicks(b.PositionTicks - a.PositionTicks).TotalMilliseconds));
        }

        var links = edges.Select(pair =>
        {
            var worst = pair.Value.MaxBy(i => Math.Abs(i.Real - i.Shot));
            var (from, to, via) = pair.Key;
            return new ClockLink(from, to, via, pair.Value.Count, pair.Value.Count(i => i.Start != i.End),
                worst.Start, worst.End, worst.Real, worst.Shot);
        }).ToList();

        // Keep both ends of every observed interval in the same review group.
        var groups = new List<ClockGroup>();
        while (links.Count > 0)
        {
            var members = new HashSet<int> { links[0].From };
            var group = new List<ClockLink>();
            while (links.FirstOrDefault(e => members.Contains(e.From) || members.Contains(e.To)) is { } link)
            {
                members.Add(link.From);
                members.Add(link.To);
                group.Add(link);
                links.Remove(link);
            }

            groups.Add(new ClockGroup([.. members.Order()], group.Sum(l => l.CrossFrameUses), [.. group]));
        }

        return new StopwatchFlow([.. groups.OrderByDescending(g => g.CrossFrameUses)], missing, ambiguous);

        StopwatchObservation? Find(long value)
        {
            if (!seen.Contains(value))
            {
                missing++;
                return null;
            }

            var origin = origins[value];
            if (origin == null)
            {
                ambiguous++;
            }
            return origin;
        }
    }

    private readonly record struct Interval(int Start, int End, double Real, double Shot);
}
