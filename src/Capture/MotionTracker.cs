using Avalonia;

namespace Reel.Avalonia.Capture;

// Owned by a single play callback. Only frame indices survive a comparison.
internal sealed class MotionTracker
{
    private readonly List<Watch> _watches = [];

    public void Start(string name, PixelRect region, int frame, int? maxStillFrames, int? minTailFrames = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(region), "Use a non-empty rectangle with a nonnegative origin.");
        }
        if (maxStillFrames is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxStillFrames));
        }
        if (_watches.Exists(watch => watch.Name == name))
        {
            throw new ArgumentException($"A motion watch named '{name}' already exists in this take.", nameof(name));
        }
        _watches.Add(new Watch(name, region, frame, maxStillFrames, minTailFrames));
    }

    public void Stop(string name, int frame)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var watch = _watches.Find(item => item.Name == name && item.End == null)
            ?? throw new InvalidOperationException($"No active motion watch named '{name}'.");
        if (watch.Start == frame)
        {
            throw new InvalidOperationException($"Watch '{name}' needs at least one output sample.");
        }
        watch.End = frame;
    }

    public void Observe(int frame, PixelSize size, ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, bool changed)
    {
        foreach (var watch in _watches)
        {
            if (watch.End != null)
            {
                continue;
            }

            var region = watch.Region;
            if (frame == watch.Start)
            {
                EnsureFits(watch.Name, region, size);
            }

            if (frame > 0 && changed && HasChanged(region, size, previous, current))
            {
                watch.Changes.Add(frame);
            }
        }
    }

    public IReadOnlyList<MotionReport> Complete(IReadOnlyList<FrameSample> frames)
    {
        if (_watches.Count == 0)
        {
            return [];
        }

        var reports = new List<MotionReport>(_watches.Count);
        foreach (var watch in _watches)
        {
            if (watch.Start >= frames.Count)
            {
                throw new InvalidOperationException($"Watch '{watch.Name}' starts at the cut and has no output sample.");
            }
            reports.Add(new MotionReport(
                watch.Name, watch.Region, watch.Start, watch.End ?? frames.Count,
                watch.Budget, watch.MinTailFrames, watch.Changes.AsReadOnly(), frames));
        }
        return reports.AsReadOnly();
    }

    private static void EnsureFits(string name, PixelRect region, PixelSize size)
    {
        // The physical size is fixed by the first sample. Subtract to avoid overflowing Right and Bottom.
        if (region.X > size.Width - region.Width || region.Y > size.Height - region.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(region), region, $"Watch '{name}' must fit within {size} source pixels.");
        }
    }

    private static bool HasChanged(PixelRect region, PixelSize size, ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current)
    {
        if (region.Size == size)
        {
            return true; // The caller already compared the entire image.
        }

        var rowBytes = region.Width * 4;
        for (var y = region.Y; y < region.Bottom; y++)
        {
            var offset = (y * size.Width + region.X) * 4;
            if (!previous.Slice(offset, rowBytes).SequenceEqual(current.Slice(offset, rowBytes)))
            {
                return true;
            }
        }
        return false;
    }

    private sealed class Watch(string name, PixelRect region, int start, int? budget, int? minTailFrames)
    {
        public string Name { get; } = name;
        public PixelRect Region { get; } = region;
        public int Start { get; } = start;
        public int? Budget { get; } = budget;
        public int? MinTailFrames { get; } = minTailFrames;
        public int? End { get; set; }
        public List<int> Changes { get; } = [];
    }
}
