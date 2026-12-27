namespace Reel.Avalonia.Samples.Desktop.Input;

// Change only the acted section. Time spent reading, choosing and confirming stays at 1x.
internal sealed class PlaybackMap(double rate)
{
    private long _start = long.MaxValue;
    private long _end = long.MaxValue;

    // Invert the rounded boundaries used by Shot.TimeAt, rather than truncating.
    // At 60 Hz, for example, tick 333333 starts bucket 2, not bucket 1.
    public static int BucketAt(long ticks, int frequency) =>
        (int)((ticks * frequency + (frequency - 1) / 2) / TimeSpan.TicksPerSecond);

    public void Begin(long wall) => _start = wall;
    public void End(long wall) => _end = wall;

    // A completed write isn't an observation. Only a new snapshot request past
    // the tail counts, even if the previous image waited on the encoder for seconds.
    public bool ReachedTail(long requested, TimeSpan tail) =>
        _end != long.MaxValue && requested - _end >= tail.Ticks;

    public long Project(long wall)
    {
        if (wall <= _start) return wall;
        var elapsed = Math.Min(wall, _end) - _start;
        return wall - elapsed + (long)Math.Round(elapsed * rate);
    }
}
