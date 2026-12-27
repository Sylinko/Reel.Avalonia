namespace Reel.Avalonia;

/// <summary>
/// Consecutive output samples whose individual step or writer wait took at least
/// one nominal frame period in real time. EndFrame is exclusive. PeakFrame is
/// the first maximum. These durations do not change the output timeline.
/// </summary>
public readonly record struct TimingInterval(int StartFrame, int EndFrame, int PeakFrame, double PeakMs, double TotalMs)
{
    internal static IReadOnlyList<TimingInterval> Find(IReadOnlyList<FrameSample> frames, int fps, Func<FrameSample, long> duration)
    {
        var budget = (TimeSpan.TicksPerSecond + fps - 1) / fps;
        var intervals = new List<TimingInterval>();
        var i = 0;
        while (i < frames.Count)
        {
            var ticks = duration(frames[i]);
            if (ticks < budget)
            {
                i++;
                continue;
            }

            var start = i;
            var peakFrame = i;
            var peak = ticks;
            var total = ticks;
            i++;
            while (i < frames.Count && (ticks = duration(frames[i])) >= budget)
            {
                if (ticks > peak)
                {
                    peak = ticks;
                    peakFrame = i;
                }
                total += ticks;
                i++;
            }
            intervals.Add(new TimingInterval(
                start, i, peakFrame, TimeSpan.FromTicks(peak).TotalMilliseconds, TimeSpan.FromTicks(total).TotalMilliseconds));
        }
        return intervals.AsReadOnly();
    }
}
